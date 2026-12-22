using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    public static class MotherSync
    {
        public static int Sent, Applied, Ignored, CrushSkipped, CrushApplied;
        public static bool Disabled;

        private static byte _offender = NetConst.InvalidPeer;
        [ThreadStatic] private static bool _applying;
        [ThreadStatic] private static byte _grubKiller;
        [ThreadStatic] private static bool _inGrubKill;

        public static void Init()
        {
            Net.On<MotherAngerMsg>(OnAnger);
            if (CommandLine.Has("-ct-no-mothersync")) Disabled = true;
        }

        private static readonly HashSet<uint> _pending = new HashSet<uint>();

        internal static void Clear() { _offender = NetConst.InvalidPeer; _pending.Clear(); }

        internal static void WriteJoin(BitWriter w)
        {
            var angry = new List<uint>();
            if (!Disabled)
                foreach (var m in UnityEngine.Object.FindObjectsByType<DEN_Mother>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                    if (m != null && m.angry && StaticIds.TryGet(m.transform, out var id) && id.IsStatic) angry.Add(id.Value);
            w.WriteVarUInt((uint)angry.Count);
            foreach (var v in angry) w.WriteVarUInt(v);
        }

        internal static void ReadJoin(BitReader r)
        {
            uint n = r.ReadVarUInt();
            if (n > 100000) { r.MarkOverflow(); return; }
            for (uint i = 0; i < n && !r.Overflow; i++) _pending.Add(r.ReadVarUInt());
            if (!r.Overflow) ApplyPending();
        }

        internal static void OnLevelIndexed(ushort level, Transform root) { if (_pending.Count > 0) ApplyPending(); }

        private static void ApplyPending()
        {
            if (Disabled) { _pending.Clear(); return; }
            foreach (var v in new List<uint>(_pending))
            {
                if (!StaticIds.TryResolve(new NetId(v), out var t) || t == null) continue;
                _pending.Remove(v);
                var mother = t.GetComponent<DEN_Mother>();
                if (mother == null || mother.angry) continue;
                Applied++;
                ForceEnrage(mother, false);
                CtLog.Info($"[Entities] mother was enraged before this level was ready here: angry here too = {mother.angry}");
            }
        }

        private static void ForceEnrage(DEN_Mother mother, bool crush)
        {
            _applying = true;
            try
            {
                mother.Enrage(crush);
                if (!mother.angry)
                {
                    mother.EndFocus();
                    bool could = mother.canAnger;
                    mother.canAnger = true;
                    mother.Enrage(crush);
                    mother.canAnger = could || mother.canAnger;
                }
            }
            catch (Exception e) { CtLog.Warn("[Entities] mother anger: " + e.Message); }
            finally { _applying = false; }
        }

        internal static void BeforeGrubKill(DEN_SlugGrub grub, string type, Damageable.DamageInfo info)
        {
            _inGrubKill = true;
            _grubKiller = info != null && info.sourceEntity != null ? AIPlayer.PeerOf(info.sourceEntity) : NetConst.InvalidPeer;
            if (_grubKiller == NetConst.InvalidPeer && (type == "player" || (info != null && info.HasTag("player")))) _grubKiller = Net.LocalPeer;
        }

        internal static void AfterGrubKill() { _inGrubKill = false; _grubKiller = NetConst.InvalidPeer; }

        internal static void OnEnraged(DEN_Mother m, bool crush)
        {
            if (!Net.Active || Disabled || _applying) return;
            byte offender = _inGrubKill && _grubKiller != NetConst.InvalidPeer ? _grubKiller : Net.LocalPeer;
            _offender = crush ? offender : NetConst.InvalidPeer;
            if (!StaticIds.TryGet(m.transform, out var id) || id.IsNone)
            {
                CtLog.Warn("[Entities] mother enraged but has no static id: not shared");
                return;
            }
            Net.Send(new MotherAngerMsg { Id = id, Crush = crush, Offender = offender }, Target.Others, Delivery.Reliable);
            Sent++;
            CtLog.Info($"[Entities] mother enraged here (crush={crush}, offender #{offender}): shared");
        }

        private static void OnAnger(MotherAngerMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || Disabled) return;
            if (!ctx.FromHost && m.Crush && m.Offender != ctx.Sender) m.Offender = ctx.Sender;
            if (!StaticIds.TryResolve(m.Id, out var t) || t == null)
            {
                if (Net.IsClient && m.Id.IsStatic) _pending.Add(m.Id.Value);
                Ignored++;
                return;
            }
            var mother = t.GetComponent<DEN_Mother>();
            if (mother == null || mother.angry) { Ignored++; return; }
            Applied++;
            _offender = m.Crush ? m.Offender : NetConst.InvalidPeer;
            ForceEnrage(mother, m.Crush);
            CtLog.Info($"[Entities] mother enraged by #{m.Offender} on #{ctx.Sender} (crush={m.Crush}): angry here too = {mother.angry}");
        }

        internal static void ReleaseLook(DEN_Mother m)
        {
            if (m == null || m.angerEvent == null) return;
            for (int i = 0; i < m.angerEvent.GetPersistentEventCount(); i++)
                if (m.angerEvent.GetPersistentTarget(i) is GameObject go && go != null && go.GetComponent<UT_ForceCameraLookAt>() != null && go.activeSelf)
                {
                    go.SetActive(false);
                    CtLog.Info("[Entities] mother crush resolved: released the forced look-at " + go.name);
                }
        }

        internal static bool AllowCrush()
        {
            if (!Net.Active || Disabled || _offender == NetConst.InvalidPeer || _offender == Net.LocalPeer)
            {
                CrushApplied++;
                CtLog.Info($"[Entities] mother crush: kills the local player (offender #{_offender})");
                return true;
            }
            CrushSkipped++;
            CtLog.Info($"[Entities] mother crush: offender #{_offender}, the local player is spared");
            return false;
        }

        public static string Describe() =>
            $"mothersync{(Disabled ? " OFF" : "")} sent {Sent} applied {Applied} ignored {Ignored} crush kills {CrushApplied} spared {CrushSkipped} offender #{_offender}";
    }

    [HarmonyPatch]
    internal static class MotherPatches
    {
        [HarmonyPatch(typeof(DEN_Mother), nameof(DEN_Mother.Enrage))]
        [HarmonyPrefix]
        private static void EnragePrefix(DEN_Mother __instance, out bool __state) => __state = __instance != null && __instance.angry;

        [HarmonyPatch(typeof(DEN_Mother), nameof(DEN_Mother.Enrage))]
        [HarmonyPostfix]
        private static void EnragePostfix(DEN_Mother __instance, bool __0, bool __state)
        {
            if (__instance == null || __state || !__instance.angry) return;
            try { MotherSync.OnEnraged(__instance, __0); }
            catch (Exception e) { CtLog.Warn("[Entities] mother enrage: " + e.Message); }
        }

        [HarmonyPatch(typeof(DEN_Mother), nameof(DEN_Mother.Start))]
        [HarmonyPostfix]
        private static void StartPostfix(DEN_Mother __instance)
        {
            if (Net.Active && !MotherSync.Disabled && __instance.angry) __instance.animator.SetBool("Angry", true);
        }

        [HarmonyPatch(typeof(DEN_Mother), nameof(DEN_Mother.SetCanTrade))]
        [HarmonyPrefix]
        private static void SetCanTradePrefix(DEN_Mother __instance, ref bool __0)
        {
            if (Net.Active && !MotherSync.Disabled && __instance.angry) __0 = false;
        }

        [HarmonyPatch(typeof(DEN_Mother), nameof(DEN_Mother.KillPlayer))]
        [HarmonyPrefix]
        private static bool KillPlayerPrefix(DEN_Mother __instance)
        {
            if (Net.Active && !MotherSync.Disabled) MotherSync.ReleaseLook(__instance);
            return MotherSync.AllowCrush();
        }

        [HarmonyPatch(typeof(DEN_SlugGrub), nameof(DEN_SlugGrub.Kill), new[] { typeof(string), typeof(Damageable.DamageInfo) })]
        [HarmonyPrefix]
        private static void GrubKillPrefix(DEN_SlugGrub __instance, string __0, Damageable.DamageInfo __1) => MotherSync.BeforeGrubKill(__instance, __0, __1);

        [HarmonyPatch(typeof(DEN_SlugGrub), nameof(DEN_SlugGrub.Kill), new[] { typeof(string), typeof(Damageable.DamageInfo) })]
        [HarmonyFinalizer]
        private static void GrubKillFinalizer() => MotherSync.AfterGrubKill();
    }
}
