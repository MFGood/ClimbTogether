using System.Collections.Generic;
using BepInEx.Configuration;
using ClimbTogether.Game.World;
using ClimbTogether.Networking;

namespace ClimbTogether.Game.Economy.CoopPerks
{
    public static class CoopPerkConfig
    {
        public const string SettingId = "ct_coop_perks";
        public const string SettingTitle = "Co-op perks";
        public const string SettingDescription = "Team perks at perk computers and the Entangled Pouch trinket.";

        public static ConfigEntry<bool> Entry;

        public static void Bind()
        {
            if (Entry != null) return;
            Entry = ConfigKeys.Bind(ConfigKeys.Economy, "CoopPerks", true,
                "Multiplayer-only perks and the Entangled Pouch trinket. The host's setting decides for the run; it can also be switched in the run settings before a run starts.");
        }

        public static bool HostChoice => Entry == null || Entry.Value;

        public static bool Enabled
        {
            get
            {
                if (!Net.Active) return false;
                if (Net.IsHost)
                {
                    var cfg = RunLifecycle.HostRunActive ? RunLifecycle.HostConfig : null;
                    return cfg != null ? cfg.HasSetting(SettingId) : HostChoice;
                }
                var c = RunLifecycle.ClientConfig ?? ConfigOverride.MenuOverride;
                return c != null && c.HasSetting(SettingId);
            }
        }

        public static void StampSettings(List<string> settings)
        {
            if (settings == null) return;
            settings.RemoveAll(s => s == SettingId);
            if (HostChoice) settings.Add(SettingId);
        }
    }
}
