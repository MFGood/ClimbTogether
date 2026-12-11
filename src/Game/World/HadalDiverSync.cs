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
        private static int _exitScope;

        public static bool InExit => _exitScope > 0;

        public static void Reset()
        {
            _localRadius.Clear();
            _exitScope = 0;
        }

        private static uint RunId => RunLifecycle.CurrentRunId;

        public static void OnDiverStart(DEN_HadalDiver d)
        {
            if (!Net.Active || d == null) return;
            var g = GeneratorOf(d);
            if (g != null && g.unparentAndDestroyAfterSwitch && g.transform.parent != null) g.transform.parent = null;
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
