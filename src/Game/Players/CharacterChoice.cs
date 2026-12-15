using BepInEx.Configuration;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    [NetMessage(MsgIds.PlayersBase + 55, RateLimit = 4)]
    public struct CharacterMsg : INetMessage
    {
        public string Id;
        public void Write(BitWriter w) => w.WriteString(Id ?? "", CharacterLibrary.MaxIdLength);
        public void Read(BitReader r) => Id = r.ReadString(CharacterLibrary.MaxIdLength);
    }

    internal static class CharacterChoice
    {
        private const float Refresh = 10f;

        public static ConfigEntry<string> Local;

        private static string _sent;
        private static string _logged;
        private static float _nextRefresh;

        public static string LocalId
        {
            get
            {
                string id = Local != null ? (Local.Value ?? "").Trim() : "";
                return CharacterLibrary.IsValidId(id) && !string.Equals(id, CharacterLibrary.DefaultId, System.StringComparison.OrdinalIgnoreCase) ? id : "";
            }
        }

        public static void Bind()
        {
            if (Local != null) return;
            Local = ConfigKeys.Bind(ConfigKeys.Players, "Character", "",
                "Character model other players see you as: the id of a folder in BepInEx/plugins/ClimbTogether/characters. " +
                "Empty: the default avatar. Players who do not have the character installed see the default avatar.");
        }

        public static void ForceResend() => _sent = null;

        public static void TickSend()
        {
            string id = LocalId;
            float now = Time.unscaledTime;
            if (_sent == id && now < _nextRefresh) return;
            if (_logged != id) CtLog.Info("[Characters] my character: " + (id.Length > 0 ? id : "(default)"));
            _logged = id;
            _sent = id;
            _nextRefresh = now + Refresh;
            Net.Send(new CharacterMsg { Id = id }, Target.Others, Delivery.Reliable);
        }

        public static void OnCharacter(CharacterMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var rp = RemotePlayers.GetOrAdd(ctx.Sender);
            if (rp == null) return;
            string id = CharacterLibrary.IsValidId(m.Id) ? m.Id : "";
            if (rp.Character == id) return;
            rp.Character = id;
            CtLog.Info($"[Characters] {rp.Name} picked {(id.Length > 0 ? id : "(default)")}{(id.Length > 0 && !CharacterLibrary.Has(id) ? " (not installed here)" : "")}");
        }
    }
}
