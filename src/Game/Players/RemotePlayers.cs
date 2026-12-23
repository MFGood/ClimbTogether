using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    public sealed class RemotePlayer
    {
        public byte Peer;
        public string Name = "";
        public readonly SnapshotBuffer<PoseState> Buffer = new SnapshotBuffer<PoseState>(PoseState.Lerp);
        public CorrectionSmoother Correction;
        public NetId RenderFrame;
        public Vector3 LastRawWorld;
        public float LastRawYaw;
        public bool HasLastRaw;
        public RemoteAvatar Avatar;
        public RemotePlayerProxy Proxy;
        public PoseState Current;
        public bool HasState;
        public bool Resolved;
        public Vector3 WorldPos;
        public double LastPoseTime;
        public readonly HeldSlot[] Held = new HeldSlot[HeldItems.Slots];
        public string Character = "";
        public string[] Voices = System.Array.Empty<string>();

        public readonly bool[] EventGrip = new bool[2];
        public readonly ushort[] EventLevel = new ushort[2];
        public readonly Vector3[] EventPos = new Vector3[2];
        public readonly float[] EventUntil = new float[2];

        public bool PoseDead => HasState && Current.Has(PoseFlags.Dead);
    }

    internal static class RemotePlayers
    {
        public static readonly Dictionary<byte, RemotePlayer> All = new Dictionary<byte, RemotePlayer>();
        public const double StaleSeconds = 3.5;

        public static RemotePlayer GetOrAdd(byte peer)
        {
            if (peer == Net.LocalPeer || peer >= NetConst.MaxPlayers * 4) return null;
            if (!All.TryGetValue(peer, out var rp))
            {
                rp = new RemotePlayer { Peer = peer };
                All[peer] = rp;
                var e = PlayerRegistry.GetOrAdd(peer, false);
                e.Alive = true;
                e.Level = LevelSpace.NoLevel;
            }
            var info = Net.GetPeer(peer);
            if (info != null && !string.IsNullOrEmpty(info.Name)) rp.Name = info.Name;
            if (string.IsNullOrEmpty(rp.Name)) rp.Name = "Player " + (peer + 1);
            var entry = PlayerRegistry.Get(peer);
            if (entry != null) entry.Name = rp.Name;
            return rp;
        }

        public static void Remove(byte peer)
        {
            if (All.TryGetValue(peer, out var rp)) DestroyVisuals(rp);
            All.Remove(peer);
            PlayerRegistry.Remove(peer);
        }

        public static void Clear()
        {
            foreach (var rp in All.Values) DestroyVisuals(rp);
            All.Clear();
            PlayerRegistry.ClearRemotes();
        }

        public static void DestroyVisuals(RemotePlayer rp)
        {
            rp.Avatar?.Destroy();
            rp.Avatar = null;
            if (rp.Proxy != null) Object.Destroy(rp.Proxy.gameObject);
            rp.Proxy = null;
            var e = PlayerRegistry.Get(rp.Peer);
            if (e != null) { e.TargetObject = null; e.Entity = null; }
        }

        public static void OnSceneChanged()
        {
            foreach (var rp in All.Values)
            {
                rp.Avatar?.Destroy();
                rp.Avatar = null; rp.Proxy = null; rp.Buffer.Clear(); ResetSmoothing(rp); rp.HasState = false; rp.Resolved = false;
                rp.LastPoseTime = 0;
                var e = PlayerRegistry.Get(rp.Peer);
                if (e != null)
                {
                    if (!e.Alive) CtLog.Info($"[Players] {rp.Name}: new scene, dead state of the previous run dropped");
                    e.TargetObject = null; e.Entity = null; e.Alive = true; e.Level = LevelSpace.NoLevel; e.DeathLevel = LevelSpace.NoLevel;
                }
            }
        }


        public static void OnPose(PoseMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var rp = GetOrAdd(ctx.Sender);
            if (rp == null) return;
            if (rp.Buffer.PushCorrected(ctx.SentTime, in m.State, out var shown, out var corrected))
            {
                if (shown.Level == corrected.Level
                    && Platforms.TryResolveWorld(in shown, out var sw, out float sy, out _)
                    && Platforms.TryResolveWorld(in corrected, out var cw, out float cy, out _))
                    rp.Correction.Add(sw, cw, Quaternion.Euler(0f, sy, 0f), Quaternion.Euler(0f, cy, 0f));
                else rp.Correction.Reset();
            }
            rp.LastPoseTime = ctx.SentTime;
        }

        public static void OnTeleported(TeleportedMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var rp = GetOrAdd(ctx.Sender);
            if (rp == null) return;
            var s = rp.HasState ? rp.Current : default;
            s.Level = m.Level; s.Pos = m.LocalPos; s.Vel = Vector3.zero;
            s.Platform = NetId.None; s.PlatPos = Vector3.zero; s.PlatYaw = 0f;
            rp.Buffer.Clear();
            ResetSmoothing(rp);
            rp.Buffer.Push(ctx.SentTime, in s);
        }

        public static void OnHandEvent(HandEventMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || m.Hand > 1) return;
            var rp = GetOrAdd(ctx.Sender);
            if (rp == null) return;
            rp.EventGrip[m.Hand] = m.Grab;
            rp.EventLevel[m.Hand] = m.Level;
            rp.EventPos[m.Hand] = m.LocalPos;
            rp.EventUntil[m.Hand] = Time.time + 0.3f;
        }

        public static void OnDamageTaken(DamageTakenMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var rp = GetOrAdd(ctx.Sender);
            rp?.Avatar?.Flash();
            CtLog.Debug($"[Players] {rp?.Name} took {m.Amount:0.0} {m.Type} ({m.HealthAfter * 100f:0}%)");
        }


        public static void Tick(float dt)
        {
            var local = ENT_Player.playerObject;
            bool inGame = local != null;
            foreach (var rp in All.Values)
            {
                var entry = PlayerRegistry.GetOrAdd(rp.Peer, false);
                entry.Name = rp.Name;

                if (inGame) EnsureVisuals(rp);

                bool stale = Net.Time - rp.LastPoseTime > StaleSeconds;
                if (stale || !rp.Buffer.SampleNow(out var s))
                {
                    rp.Resolved = false;
                    ResetSmoothing(rp);
                    rp.Avatar?.SetVisible(false);
                    SetProxyActive(rp, false);
                    continue;
                }
                rp.Correction.Decay(dt);
                rp.Resolved = Platforms.TryResolveWorld(in s, out var rawWorld, out float rawYaw, out var frame);
                Vector3 rawLocal = s.Pos;
                Vector3 world = rawWorld;
                if (rp.Resolved)
                {
                    if (rp.HasLastRaw && frame != rp.RenderFrame)
                        rp.Correction.Add(rp.LastRawWorld, rawWorld, Quaternion.Euler(0f, rp.LastRawYaw, 0f), Quaternion.Euler(0f, rawYaw, 0f));
                    rp.RenderFrame = frame; rp.LastRawWorld = rawWorld; rp.LastRawYaw = rawYaw; rp.HasLastRaw = true;
                    rawLocal = LevelSpace.ToLocal(s.Level, rawWorld);
                    world = rawWorld + rp.Correction.Pos;
                    s.Yaw = rawYaw + Mathf.DeltaAngle(0f, rp.Correction.Rot.eulerAngles.y);
                    s.Pos = LevelSpace.ToLocal(s.Level, world);
                }
                else ResetSmoothing(rp);
                rp.Current = s; rp.HasState = true;
                entry.Level = s.Level;
                entry.Ascent = Mathf.Max(entry.Ascent, s.Ascent);

                bool dead = s.Has(PoseFlags.Dead) || !entry.Alive;
                if (rp.Resolved)
                {
                    rp.WorldPos = world;
                    entry.Position = world;
                }

                bool show = inGame && rp.Resolved && !dead && Interact.Areas.SameAsLocal(s.Level);
                if (dead && inGame && rp.Avatar != null && rp.Avatar.Visible) Ragdolls.OnRemoteDying(rp);
                if (rp.Avatar != null)
                {
                    rp.Avatar.SetVisible(show);
                    if (show)
                    {
                        Vector3 h0 = HandWorld(rp, 0, in s, in s.H0, world, rawLocal, out bool g0);
                        Vector3 h1 = HandWorld(rp, 1, in s, in s.H1, world, rawLocal, out bool g1);
                        rp.Avatar.SetCharacter(rp.Character);
                        rp.Avatar.Apply(world, s.Yaw, s.Pitch, s.Has(PoseFlags.Crouch), h0, g0, h1, g1, dt, rp.Held, s.Flags, s.Move);
                    }
                }

                if (rp.Proxy != null)
                {
                    rp.Proxy.SetDead(dead);
                    SetProxyActive(rp, show);
                    if (show)
                    {
                        rp.Proxy.transform.SetPositionAndRotation(world, Quaternion.Euler(0f, s.Yaw, 0f));
                        rp.Proxy.CurrentLevel = s.Level;
                        rp.Proxy.ReplicatedVisibility = s.Visibility;
                        rp.Proxy.health = Mathf.Max(0.01f, s.Health) * rp.Proxy.maxHealth;
                    }
                    entry.TargetObject = rp.Proxy.gameObject;
                    entry.Entity = rp.Proxy;
                }
            }
        }

        private static void ResetSmoothing(RemotePlayer rp)
        {
            rp.Correction.Reset();
            rp.HasLastRaw = false;
            rp.RenderFrame = NetId.None;
        }

        public static void LateTick()
        {
            foreach (var rp in All.Values) rp.Avatar?.LateApply();
        }

        private static Vector3 HandWorld(RemotePlayer rp, int i, in PoseState s, in HandPose h, Vector3 bodyWorld, Vector3 rawBodyLocal, out bool gripping)
        {
            if (Time.time < rp.EventUntil[i])
            {
                gripping = rp.EventGrip[i];
                if (gripping && !s.OnPlatform && LevelSpace.TryToWorld(rp.EventLevel[i], rp.EventPos[i], out var ew)) return ew;
                if (!gripping) return rp.Avatar.ViewHand(i, bodyWorld, in s, in h);
            }
            gripping = h.IsGripping;
            if (gripping && LevelSpace.TryToWorld(s.Level, rawBodyLocal + h.RelPos, out var hw)) return hw;
            gripping = false;
            return rp.Avatar.ViewHand(i, bodyWorld, in s, in h);
        }

        private static void EnsureVisuals(RemotePlayer rp)
        {
            if (rp.Avatar == null || rp.Avatar.Root == null) rp.Avatar = new RemoteAvatar(rp.Peer, rp.Name);
            if (rp.Proxy == null)
            {
                try { rp.Proxy = RemotePlayerProxy.Create(rp.Peer, rp.Name); }
                catch (System.Exception e) { CtLog.Error("[Players] creating proxy for " + rp.Name, e); }
            }
        }

        private static void SetProxyActive(RemotePlayer rp, bool active)
        {
            if (rp.Proxy == null) return;
            if (rp.Proxy.gameObject.activeSelf != active) rp.Proxy.gameObject.SetActive(active);
        }

        public static void CollectSpectatable(List<RemotePlayer> into)
        {
            into.Clear();
            foreach (var rp in All.Values)
            {
                var e = PlayerRegistry.Get(rp.Peer);
                if (e != null && e.Alive && rp.HasState && !rp.PoseDead && Interact.Areas.SameAsLocal(rp.Current.Level)) into.Add(rp);
            }
            into.Sort((a, b) => a.Peer.CompareTo(b.Peer));
        }
    }
}
