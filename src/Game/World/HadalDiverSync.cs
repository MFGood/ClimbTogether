using System.Collections;
using System.Collections.Generic;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.World
{
    internal static class HadalDiverSync
    {
        private static readonly AccessTools.FieldRef<UT_PlayerTriggerRadius, bool> R_inside = AccessTools.FieldRefAccess<UT_PlayerTriggerRadius, bool>("isInside");

        private static readonly Dictionary<int, bool> _localRadius = new Dictionary<int, bool>();
        private static readonly Dictionary<int, bool> _localZone = new Dictionary<int, bool>();
        public static int ProxyZoneSkips, KillFloorsIgnored, TailPlacements;
        private const float PullGraceSeconds = 45f;
        private static float _pullAt = -1f;
        private static int _exitScope;

        public static bool InExit => _exitScope > 0;

        public static void Reset()
        {
            _localRadius.Clear();
            _localZone.Clear();
            _exitScope = 0;
            _pullAt = -1f;
        }

        private static uint RunId => RunLifecycle.CurrentRunId;

        public static void OnDiverStart(DEN_HadalDiver d)
        {
            if (!Net.Active || d == null) return;
            var g = GeneratorOf(d);
            if (g != null && g.unparentAndDestroyAfterSwitch && g.transform.parent != null) g.transform.parent = null;
            int safe = 0;
            foreach (var m in d.GetComponentsInChildren<UT_PlayerForceMover>(true))
                if (m != null && !m.resetFallingDistance && m.activePlayerGravity <= 0f && m.playerPullForce > 0f) { m.resetFallingDistance = true; safe++; }
            if (safe > 0) CtLog.Info($"[Diver] {safe} pull mover(s) now reset the fall height while they pull: no fall death on the way to the diver");
            CtLog.Info($"[Diver] hadal diver {(StaticIds.TryGet(d.transform, out var a) ? a.ToString() : "(no id)")} started here ({d.segments?.Count ?? 0} segments, generator {(g != null ? g.name : "none")})");
        }

        public static bool TrySeed(DEN_HadalDiver d, out int seed)
        {
            seed = 0;
            if (!Net.Active || d == null || !StaticIds.TryGet(d.transform, out var id)) return false;
            seed = (int)(id.Value * 2654435761u ^ RunId * 40503u);
            return true;
        }

        public static bool ExitPrefix(DEN_HadalDiver d)
        {
            var g = GeneratorOf(d);
            if (g != null && g.unparentAndDestroyAfterSwitch && g.transform.parent != null) g.transform.parent = null;
            var loader = d.GetComponent<UT_ChamberLoader>();
            if (loader != null && GameFields.ChamberLoaderSpawned != null && GameFields.ChamberLoaderSpawned(loader) != null) return true;
            CtLog.Info("[Diver] exit without the domain chamber here: generating directly");
            if (g != null) g.Generate();
            d.DestroyDiver();
            return false;
        }

        public static void EnterExit() => _exitScope++;
        public static void LeaveExit() { if (_exitScope > 0) _exitScope--; }

        public static bool IsLocalOnlyRadius(UT_PlayerTriggerRadius pr)
        {
            if (pr == null) return false;
            int key = pr.GetInstanceID();
            if (!_localRadius.TryGetValue(key, out var v))
                _localRadius[key] = v = pr.GetComponentInParent<DEN_HadalDiver>(true) != null;
            return v;
        }

        public static void OnPullToTail()
        {
            if (!Net.Active) return;
            _pullAt = Time.time;
            CtLog.Info("[Diver] the local player is pulled to the tail: falling kill floors spare them until they ride the diver");
            Plugin.StartRoutine(DeliverToTail(_pullAt));
        }

        private static IEnumerator DeliverToTail(float pullAt)
        {
            int placed = 0, riding = 0;
            while (_pullAt == pullAt && Time.time - pullAt < 120f)
            {
                yield return new WaitForSeconds(0.2f);
                var d = DEN_HadalDiver.instance;
                var me = ENT_Player.GetPlayer();
                var wl = WorldLoader.instance;
                if (d == null || !d.gameObject.activeInHierarchy || me == null || me.dead || DeathFlow.LocalDead) yield break;
                if (wl != null && !wl.gameObject.activeInHierarchy) yield break;
                var loader = d.GetComponent<UT_ChamberLoader>();
                if (loader != null && GameFields.ChamberLoaderSpawned != null && GameFields.ChamberLoaderSpawned(loader) != null)
                {
                    Plugin.StartRoutine(DeliverToExit(d));
                    yield break;
                }
                var tail = TailRadius(d);
                if (tail == null) continue;
                float dist = Vector3.Distance(me.transform.position, tail.transform.position);
                bool reached = GameFields.TriggerRadiusHasRun(tail);
                if (reached && dist <= 25f)
                {
                    if (++riding >= 10)
                    {
                        CtLog.Info($"[Diver] the local player rides the diver ({dist:0} m from the tail)");
                        Plugin.StartRoutine(DeliverToExit(d));
                        yield break;
                    }
                    continue;
                }
                riding = 0;
                if (placed >= 3 || dist > 60f || dist <= 25f) continue;
                placed++;
                TailPlacements++;
                var at = tail.transform.position + Vector3.up;
                me.Teleport(at);
                me.ResetFallingHeight();
                CtLog.Info($"[Diver] placed the local player on the diver's tail ({dist:0} m away, radius {(reached ? "already reached" : "not reached yet")}, placement {placed})");
            }
        }

        private static IEnumerator DeliverToExit(DEN_HadalDiver d)
        {
            var loader = d != null ? d.GetComponent<UT_ChamberLoader>() : null;
            float t0 = Time.time, domainAt = -1f;
            while (d != null && Time.time - t0 < 180f)
            {
                yield return new WaitForSeconds(0.2f);
                var me = ENT_Player.GetPlayer();
                if (d == null || me == null || me.dead || DeathFlow.LocalDead) yield break;
                bool inDomain = loader != null && GameFields.ChamberLoaderSpawned != null && GameFields.ChamberLoaderSpawned(loader) != null;
                if (!inDomain) continue;
                me.ResetFallingHeight();
                if (domainAt < 0f) { domainAt = Time.time; CtLog.Info("[Diver] the local player entered the diver domain: no fall death until the exit"); }
                FindExit(d, out var zone, out var radius);
                if (radius == null || GameFields.TriggerRadiusHasRun(radius)) continue;
                bool dive = zone != null && zone.gameObject.activeInHierarchy;
                if (!dive && Time.time - domainAt < 8f) continue;
                if (radius.gameObject.activeInHierarchy && Vector3.Distance(me.transform.position, radius.transform.position) < radius.playerVicinity * 0.8f) continue;
                if (zone != null && !GameFields.TriggerZoneHasRun(zone))
                {
                    GameFields.TriggerZoneHasRun(zone) = true;
                    zone.onEnter.Invoke(me.transform);
                }
                if (!radius.gameObject.activeInHierarchy) continue;
                TailPlacements++;
                me.Teleport(radius.transform.position + Vector3.up * 0.5f);
                me.ResetFallingHeight();
                CtLog.Info($"[Diver] placed the local player at the diver's exit ({(dive ? "dive started" : "dive not started after 8 s")})");
            }
        }

        private static void FindExit(DEN_HadalDiver d, out UT_TriggerZone zone, out UT_PlayerTriggerRadius radius)
        {
            zone = null; radius = null;
            foreach (var r in d.GetComponentsInChildren<UT_PlayerTriggerRadius>(true))
            {
                if (r == null || r.enterEvent == null) continue;
                for (int i = 0; i < r.enterEvent.GetPersistentEventCount(); i++)
                    if (r.enterEvent.GetPersistentMethodName(i) == nameof(UT_HadalDiverController.ExitDiver)) radius = r;
            }
            foreach (var z in d.GetComponentsInChildren<UT_TriggerZone>(true))
            {
                if (z == null || z.onEnter == null) continue;
                for (int i = 0; i < z.onEnter.GetPersistentEventCount(); i++)
                    if (radius != null && ReferenceEquals(z.onEnter.GetPersistentTarget(i), radius.gameObject)) { zone = z; break; }
                if (zone != null) break;
            }
        }

        private static UT_PlayerTriggerRadius TailRadius(DEN_HadalDiver d)
        {
            foreach (var r in d.GetComponentsInChildren<UT_PlayerTriggerRadius>(true))
            {
                if (r == null || r.enterEvent == null) continue;
                for (int i = 0; i < r.enterEvent.GetPersistentEventCount(); i++)
                    if (r.enterEvent.GetPersistentMethodName(i) == nameof(UT_HadalDiverController.ToggleSoftParentZones)) return r;
            }
            return null;
        }

        public static bool SparesFromKillFloor(UT_InstantDeath kill, Collider other)
        {
            if (!Net.Active || _pullAt < 0f || kill == null || other == null || kill.type != "falling") return false;
            var d = DEN_HadalDiver.instance;
            if (d == null || !d.gameObject.activeInHierarchy || Time.time - _pullAt > PullGraceSeconds) { _pullAt = -1f; return false; }
            var p = other.GetComponentInParent<ENT_Player>();
            if (p == null || p != ENT_Player.GetPlayer()) return false;
            KillFloorsIgnored++;
            CtLog.Info($"[Diver] '{kill.name}' ignored: the local player is on the way to the diver");
            return true;
        }

        public static bool IgnoresCollider(UT_TriggerZone tz, Collider other)
        {
            if (!Net.Active || tz == null || other == null || !IsLocalOnlyZone(tz)) return false;
            var p = other.GetComponentInParent<ENT_Player>();
            if (p != null && p == ENT_Player.GetPlayer()) return false;
            ProxyZoneSkips++;
            return true;
        }

        private static bool IsLocalOnlyZone(UT_TriggerZone tz)
        {
            int key = tz.GetInstanceID();
            if (_localZone.TryGetValue(key, out var v)) return v;
            v = tz.GetComponentInParent<DEN_HadalDiver>(true) != null || TargetsDiver(tz.onEnter) || TargetsDiver(tz.onExit);
            _localZone[key] = v;
            if (v) CtLog.Info($"[Diver] zone '{tz.name}' reacts to the local player only");
            return v;
        }

        private static bool TargetsDiver(UnityEngine.Events.UnityEventBase ev)
        {
            if (ev == null) return false;
            for (int i = 0; i < ev.GetPersistentEventCount(); i++)
            {
                var t = ev.GetPersistentTarget(i);
                if (t is DEN_HadalDiver || t is UT_HadalDiverController) return true;
                if (t is Component c && c != null && c.GetComponent<DEN_HadalDiver>() != null) return true;
            }
            return false;
        }

        public static void LocalRadiusTick(UT_PlayerTriggerRadius pr)
        {
            if (pr.runOnce && GameFields.TriggerRadiusHasRun(pr)) return;
            var me = ENT_Player.GetPlayer();
            if (CL_GameManager.gMan == null || me == null) return;
            bool alive = !me.dead && !DeathFlow.LocalDead;
            float d = alive ? Vector3.Distance(me.transform.position, pr.transform.position) : float.PositiveInfinity;
            if (d > pr.playerVicinity)
            {
                if (R_inside(pr)) { R_inside(pr) = false; pr.exitEvent.Invoke(); }
            }
            else if (!R_inside(pr))
            {
                R_inside(pr) = true;
                GameFields.TriggerRadiusHasRun(pr) = true;
                pr.enterEvent.Invoke();
            }
        }

        internal static UT_BranchGenerator GeneratorOf(DEN_HadalDiver d)
        {
            if (d == null) return null;
            var ev = d.exitEvent;
            if (ev != null)
                for (int i = 0; i < ev.GetPersistentEventCount(); i++)
                    if (ev.GetPersistentTarget(i) is UT_BranchGenerator g) return g;
            return d.GetComponentInChildren<UT_BranchGenerator>(true);
        }
    }

    public sealed class HadalDiverModule : CtModule
    {
        public override string Name => "HadalDiver";
        public override int Order => 6;
        public override void OnSceneLoaded(string sceneName) => HadalDiverSync.Reset();
        public override void OnSessionEnded(string reason) => HadalDiverSync.Reset();
    }
}
