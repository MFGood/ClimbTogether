using System;
using System.Collections.Generic;
using ClimbTogether.Game.World;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.UI.Lobby
{
    internal static class RunSettingRows
    {
        private static readonly Dictionary<string, GamemodeSetting> _assets = new Dictionary<string, GamemodeSetting>();

        private static GamemodeSetting Asset(RunSetting setting)
        {
            if (!_assets.TryGetValue(setting.Id, out var asset) || asset == null)
            {
                asset = ScriptableObject.CreateInstance<GamemodeSetting>();
                asset.name = setting.Id;
                asset.id = setting.Id;
                asset.title = setting.Title;
                asset.description = setting.Description;
                asset.exclusiveSettings = new List<string>();
                asset.nameAppend = "";
                asset.leaderboardAppendID = "";
                asset.allowDownstream = true;
                var unlock = ScriptableObject.CreateInstance<ProgressionUnlock>();
                unlock.unlockRequirements = new List<ProgressionUnlock.UnlockRequirement>();
                unlock.unlockHint = "";
                asset.unlock = unlock;
                UnityEngine.Object.DontDestroyOnLoad(asset);
                UnityEngine.Object.DontDestroyOnLoad(unlock);
                _assets[setting.Id] = asset;
            }
            asset.color = new Color(1f, 0.62f, 0f, 1f);
            return asset;
        }

        internal static void AddAll(UI_GamemodeScreen_Panel panel)
        {
            if (!Net.Active || panel == null || panel.settingRoot == null || panel.gamemodeSettingAsset == null) return;
            var mode = panel.GetGamemode();
            if (mode == null || !mode.useGamemodeSettings) return;
            foreach (var setting in RunSettings.All) Add(panel, mode, setting);
        }

        private static GamemodeSetting.GamemodeSettingSaveData FindOrAdd(StatManager.SaveData save, string gamemode, string id)
        {
            bool found = save.TryGetGamemodeSettingSaveData(gamemode, id, out var saved);
            if (!found) save.TryGetGamemodeSettingSaveData(gamemode, id, out saved);
            return saved;
        }

        private static void Add(UI_GamemodeScreen_Panel panel, M_Gamemode mode, RunSetting setting)
        {
            var save = StatManager.saveData;
            if (!Net.IsClient && save != null)
            {
                var saved = FindOrAdd(save, mode.gamemodeName, setting.Id);
                if (saved != null) saved.state = setting.HostChoice;
            }
            var row = UnityEngine.Object.Instantiate(panel.gamemodeSettingAsset, panel.settingRoot);
            row.name = "CT_RunSetting_" + setting.Id;
            row.Initialize(Asset(setting), panel);
            row.toggle.onValueChanged.AddListener(on => { if (!Net.IsClient) setting.Choose(on); });
        }
    }

    [HarmonyPatch(typeof(UI_GamemodeScreen_Panel), nameof(UI_GamemodeScreen_Panel.FillSettings))]
    internal static class Patch_GamemodePanel_FillSettings_RunSettings
    {
        private static void Postfix(UI_GamemodeScreen_Panel __instance)
        {
            try { RunSettingRows.AddAll(__instance); }
            catch (Exception e) { CtLog.Warn("[Lobby] run setting rows: " + e.Message); }
        }
    }
}
