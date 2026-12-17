using System;
using System.Collections.Generic;
using ClimbTogether.Game.Economy.CoopPerks;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.UI.Lobby
{
    internal static class CoopPerksSettingRow
    {
        private static GamemodeSetting _setting;

        private static GamemodeSetting Setting(M_Gamemode mode)
        {
            if (_setting == null)
            {
                _setting = ScriptableObject.CreateInstance<GamemodeSetting>();
                _setting.name = CoopPerkConfig.SettingId;
                _setting.id = CoopPerkConfig.SettingId;
                _setting.title = CoopPerkConfig.SettingTitle;
                _setting.description = CoopPerkConfig.SettingDescription;
                _setting.exclusiveSettings = new List<string>();
                _setting.nameAppend = "";
                _setting.leaderboardAppendID = "";
                _setting.allowDownstream = true;
                var unlock = ScriptableObject.CreateInstance<ProgressionUnlock>();
                unlock.unlockRequirements = new List<ProgressionUnlock.UnlockRequirement>();
                unlock.unlockHint = "";
                _setting.unlock = unlock;
                UnityEngine.Object.DontDestroyOnLoad(_setting);
                UnityEngine.Object.DontDestroyOnLoad(unlock);
            }
            _setting.color = new Color(1f, 0.62f, 0f, 1f);
            return _setting;
        }

        internal static void Add(UI_GamemodeScreen_Panel panel)
        {
            if (!Net.Active || panel == null || panel.settingRoot == null || panel.gamemodeSettingAsset == null) return;
            var mode = panel.GetGamemode();
            if (mode == null || !mode.useGamemodeSettings) return;
            var setting = Setting(mode);
            var save = StatManager.saveData;
            if (!Net.IsClient && save != null)
            {
                save.IsSettingActive(mode.gamemodeName, setting.id);
                save.SetSetting(mode.gamemodeName, setting.id, CoopPerkConfig.HostChoice);
            }
            var row = UnityEngine.Object.Instantiate(panel.gamemodeSettingAsset, panel.settingRoot);
            row.name = "CT_CoopPerksSetting";
            row.Initialize(setting, panel);
            row.toggle.onValueChanged.AddListener(on =>
            {
                if (Net.IsClient || CoopPerkConfig.Entry == null) return;
                CoopPerkConfig.Entry.Value = on;
                CtLog.Info("[CoopPerks] co-op perks " + (on ? "on" : "off") + " for the next run");
            });
        }
    }

    [HarmonyPatch(typeof(UI_GamemodeScreen_Panel), nameof(UI_GamemodeScreen_Panel.FillSettings))]
    internal static class Patch_GamemodePanel_FillSettings_CoopPerks
    {
        private static void Postfix(UI_GamemodeScreen_Panel __instance)
        {
            try { CoopPerksSettingRow.Add(__instance); }
            catch (Exception e) { CtLog.Warn("[CoopPerks] settings row: " + e.Message); }
        }
    }
}
