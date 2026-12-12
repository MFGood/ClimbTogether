using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    internal static class HostOnlyTriggers
    {
        private static readonly (string level, string path)[] Rules =
        {
            ("M1_Intro_01", "Prop_ComputerConsole_Basic"),
            ("M1_Intro_01", "Scripting/Prop_Button_04"),
            ("Campaign_Interlude_Silo_To_Pipeworks_01", "ChuteEntrance/Prop_Button_04"),
            ("M3_Habitation_Shaft_Intro", "Prop_Door_Habitation_01/Prop_Prison_Door_Root"),
            ("Campaign_Interlude_Habitation_To_Abyss_01", "Prop_Lever_01"),
        };

        private const string Refusal = "Only the host can open shortcuts. Stay with your team!";

        private static readonly Dictionary<int, bool> _cache = new Dictionary<int, bool>();
        private static readonly HashSet<int> _opened = new HashSet<int>();
        private static float _nextToast;
        public static int Blocked, HostDenied;

        public static void Reset() { _cache.Clear(); _opened.Clear(); }

        public static bool Is(Component c)
        {
            if (c == null) return false;
            int key = c.GetInstanceID();
            if (_cache.TryGetValue(key, out var v)) return v;
            v = Match(c.transform);
            _cache[key] = v;
            if (v) CtLog.Info($"[Shortcuts] '{c.name}' ({c.GetType().Name}) is a host-only shortcut trigger");
            return v;
        }

        private static bool Match(Transform t)
        {
            var lvl = t.GetComponentInParent<M_Level>(true);
            if (lvl == null) return false;
            string level = PrefabName.Of(lvl.name);
            string path = "/";
            for (var x = t; x != null && x != lvl.transform; x = x.parent) path = "/" + x.name + path;
            foreach (var (rl, rp) in Rules)
                if (level == rl && path.IndexOf("/" + rp + "/", StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        public static bool BlocksLocal(Component c) =>
            Net.Active && Net.IsClient && !Net.Suppressed && !InteractScope.Mirroring && !InteractScope.LocalEffectsBlocked && Is(c);

        public static void Refuse(Component c)
        {
            Blocked++;
            if (Time.unscaledTime < _nextToast) return;
            _nextToast = Time.unscaledTime + 3f;
            CtLog.Info($"[Shortcuts] refused the local use of '{(c != null ? c.name : "?")}': only the host opens shortcuts");
            Notices.Toast(Refusal, NoticeKind.Alert);
        }

        public static void OpenForHost(Component c)
        {
            if (!Net.IsClient || c == null || !Is(c) || !_opened.Add(c.GetInstanceID())) return;
            bool changed = false;
            if (c is CL_HoldLever lv && lv.locked) { lv.SetLocked(false); changed = true; }
            else if (c is CL_Button b && !b.active) { b.SetInteractable(true); changed = true; }
            if (changed) CtLog.Info($"[Shortcuts] host uses '{c.name}': unlocked it here so the shortcut opens for this player too");
        }

        public static bool HostDenies(Component c)
        {
            if (!Net.IsHost || !Is(c)) return false;
            HostDenied++;
            CtLog.Info($"[Shortcuts] denied a client's use of host-only shortcut trigger '{c.name}'");
            return true;
        }

        internal static bool BeforePlayerInteract(Interaction interaction, ref bool interacting, ref Sprite interactSprite)
        {
            if (!Net.Active || !Net.IsClient || interaction == null || interaction.clickable == null) return true;
            Component target = interaction.clickable as Component;
            if (interaction.hitCollider != null && interaction.hitCollider.TryGetComponent<CL_ClickableRetargeter>(out var re) && re.targetComponent != null)
                target = re.targetComponent;
            if (target == null || !Is(target)) return true;
            interacting = false;
            interactSprite = null;
            bool pressed = false;
            try { pressed = !string.IsNullOrEmpty(interaction.fireButton) && InputManager.GetButton(interaction.fireButton).Down; } catch { }
            if (pressed) Refuse(target);
            return false;
        }

        public static string Describe() => $"shortcuts blocked={Blocked} hostDenied={HostDenied} known={_cache.Count}";
    }

    [HarmonyPatch(typeof(ENT_Player), nameof(ENT_Player.Interact))]
    internal static class Patch_ENT_Player_Interact_HostOnly
    {
        private static bool Prefix(Interaction interaction, ref bool interacting, ref Sprite interactSprite)
        {
            try { return HostOnlyTriggers.BeforePlayerInteract(interaction, ref interacting, ref interactSprite); }
            catch (Exception e) { CtLog.Error("[Shortcuts] interact gate", e); return true; }
        }
    }

    public sealed class HostOnlyTriggersModule : CtModule
    {
        public override string Name => "HostOnlyTriggers";
        public override int Order => 7;
        public override void OnSceneLoaded(string sceneName) => HostOnlyTriggers.Reset();
        public override void OnSessionEnded(string reason) => HostOnlyTriggers.Reset();
    }
}
