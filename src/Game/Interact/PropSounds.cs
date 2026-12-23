using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    [NetMessage(MsgIds.InteractBase + 9, RateLimit = 120)]
    public struct PropHitMsg : INetMessage
    {
        public NetId Id;
        public byte Set;
        public byte Clip;
        public byte Volume;

        public void Write(BitWriter w) { Id.Write(w); w.WriteByte(Set); w.WriteByte(Clip); w.WriteByte(Volume); }
        public void Read(BitReader r) { Id = NetId.Read(r); Set = r.ReadByte(); Clip = r.ReadByte(); Volume = r.ReadByte(); }
    }

    public struct PropDrag
    {
        public bool On;
        public float Volume;
        public float Pitch;
        public const float MaxPitch = 3f;
    }

    public sealed class PropSoundsModule : CtModule
    {
        public override string Name => "PropSounds";
        public override int Order => 33;
        public override void Init() => PropSounds.Init();
        public override void OnSessionEnded(string reason) => PropSounds.Reset();
        public override void OnSceneLoaded(string sceneName) => PropSounds.Reset();
    }

    internal static class PropSounds
    {
        private const float HitInterval = 0.06f;
        private const float DragFade = 4f;

        internal static readonly AccessTools.FieldRef<CL_Prop, AudioSource> HitAud = AccessTools.FieldRefAccess<CL_Prop, AudioSource>("hitAud");
        internal static readonly AccessTools.FieldRef<CL_Prop, AudioSource> DragAud = AccessTools.FieldRefAccess<CL_Prop, AudioSource>("dragAud");
        internal static readonly AccessTools.FieldRef<CL_Prop, bool> DragPlaying = AccessTools.FieldRefAccess<CL_Prop, bool>("isDragAudPlaying");

        internal static readonly HashSet<CL_Prop> Driven = new HashSet<CL_Prop>();
        private static readonly Dictionary<CL_Prop, float> _lastHit = new Dictionary<CL_Prop, float>();
        public static int HitsOut, HitsIn, HitsMissed;

        internal static void Init()
        {
            Net.On<PropHitMsg>(OnHit);
            Diagnostics.Register("Prop sounds", Describe);
        }

        internal static void Reset()
        {
            Driven.RemoveWhere(p => p == null);
            _lastHit.Clear();
        }

        internal static void AfterCollision(CL_Prop p)
        {
            if (!Net.Active || p == null) return;
            if (Time.timeSinceLevelLoad < 1f || p.loadInTime >= 0f || p.hitSounds == null || p.hitSounds.Count == 0) return;
            var aud = HitAud(p);
            if (aud == null || aud.clip == null || aud.volume < 0.01f) return;
            var nb = p.GetComponent<NetBody>();
            if (nb == null || !nb.IsRegistered || !nb.HasAuthority) return;
            float now = Time.unscaledTime;
            if (_lastHit.TryGetValue(p, out float last) && now - last < HitInterval) return;
            if (!IndexOf(p, aud.clip, out int set, out int clip)) return;
            _lastHit[p] = now;
            HitsOut++;
            Net.Send(new PropHitMsg { Id = nb.Id, Set = (byte)set, Clip = (byte)clip, Volume = (byte)Mathf.RoundToInt(Mathf.Clamp01(aud.volume) * 255f) },
                Target.Others, Delivery.Unreliable);
        }

        private static bool IndexOf(CL_Prop p, AudioClip c, out int set, out int clip)
        {
            for (set = 0; set < p.hitSounds.Count && set < 256; set++)
            {
                var s = p.hitSounds[set];
                if (s == null || s.clip == null) continue;
                clip = s.clip.IndexOf(c);
                if (clip >= 0 && clip < 256) return true;
            }
            set = clip = -1;
            return false;
        }

        private static void OnHit(PropHitMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || !Replicator.TryGet(m.Id, out var o) || !(o is NetBody nb) || nb.HasAuthority) return;
            var p = nb.Prop;
            var aud = p != null ? HitAud(p) : null;
            if (aud == null || p.hitSounds == null || m.Set >= p.hitSounds.Count) { HitsMissed++; return; }
            var s = p.hitSounds[m.Set];
            if (s == null || s.clip == null || m.Clip >= s.clip.Count || s.clip[m.Clip] == null) { HitsMissed++; return; }
            HitsIn++;
            aud.clip = s.clip[m.Clip];
            aud.volume = m.Volume / 255f;
            aud.Play();
        }

        internal static PropDrag Sample(CL_Prop p)
        {
            var aud = p != null ? DragAud(p) : null;
            if (aud == null || !aud.isPlaying || aud.volume < 0.005f) return default;
            return new PropDrag { On = true, Volume = Mathf.Clamp01(aud.volume), Pitch = Mathf.Clamp(aud.pitch, 0f, PropDrag.MaxPitch) };
        }

        internal static void ApplyDrag(CL_Prop p, PropDrag d, float dt)
        {
            var aud = p != null ? DragAud(p) : null;
            if (aud == null) return;
            if (d.On)
            {
                aud.volume = Mathf.MoveTowards(aud.volume, d.Volume, dt * DragFade);
                aud.pitch = d.Pitch;
                if (!aud.isPlaying) aud.Play();
                return;
            }
            if (!aud.isPlaying) return;
            aud.volume = Mathf.MoveTowards(aud.volume, 0f, dt * DragFade);
            if (aud.volume <= 0.001f) aud.Pause();
        }

        public static string Describe() => $"prop sounds: hits out {HitsOut}, in {HitsIn}, missed {HitsMissed}; {Driven.Count} props driven by others";
    }

    [HarmonyPatch(typeof(CL_Prop), "OnCollisionEnter")]
    internal static class Patch_CL_Prop_OnCollisionEnter_Sound
    {
        private static void Postfix(CL_Prop __instance)
        {
            try { PropSounds.AfterCollision(__instance); }
            catch (Exception e) { CtLog.Debug("[PropSounds] hit: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(CL_Prop), "FixedUpdate")]
    internal static class Patch_CL_Prop_FixedUpdate_Drag
    {
        private static void Prefix(CL_Prop __instance, out AudioSource __state)
        {
            __state = null;
            if (!Net.Active || __instance == null || !PropSounds.Driven.Contains(__instance)) return;
            __state = PropSounds.DragAud(__instance);
            if (__state == null) return;
            PropSounds.DragAud(__instance) = null;
            PropSounds.DragPlaying(__instance) = false;
        }

        private static Exception Finalizer(Exception __exception, CL_Prop __instance, AudioSource __state)
        {
            if (__state != null && __instance != null) PropSounds.DragAud(__instance) = __state;
            return __exception;
        }
    }
}
