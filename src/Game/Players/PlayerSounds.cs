using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    [NetMessage(MsgIds.PlayersBase + 63, RateLimit = 40)]
    public struct PlayerSoundMsg : INetMessage
    {
        public bool Footstep;
        public float Volume;
        public string Group;
        public string Set;

        public void Write(BitWriter w)
        {
            w.WriteBool(Footstep); w.WriteRanged(Mathf.Clamp(Volume, 0f, 2f), 0f, 2f, 7);
            w.WriteString(Group ?? "", 32); w.WriteString(Set ?? "", 48);
        }

        public void Read(BitReader r)
        {
            Footstep = r.ReadBool(); Volume = r.ReadRanged(0f, 2f, 7);
            Group = r.ReadString(32); Set = r.ReadString(48);
        }
    }

    [NetMessage(MsgIds.PlayersBase + 64, RateLimit = 4)]
    public struct VoiceCosmeticsMsg : INetMessage
    {
        public const int Max = 8;
        public string[] Ids;

        public void Write(BitWriter w)
        {
            int n = Ids == null ? 0 : Mathf.Min(Ids.Length, Max);
            w.WriteBits((uint)n, 4);
            for (int i = 0; i < n; i++) w.WriteString(Ids[i] ?? "", 64);
        }

        public void Read(BitReader r)
        {
            int n = Mathf.Min((int)r.ReadBits(4), Max);
            Ids = new string[n];
            for (int i = 0; i < n; i++) Ids[i] = r.ReadString(64);
        }
    }

    internal static class PlayerSounds
    {
        private const float Refresh = 10f;
        private const string FootstepGroup = "footstep";

        private static readonly AccessTools.FieldRef<UT_AudioClipHandler.AudioSet, UT_AudioClipHandler> SetHandler =
            AccessTools.FieldRefAccess<UT_AudioClipHandler.AudioSet, UT_AudioClipHandler>("handler");
        private static readonly AccessTools.FieldRef<UT_AudioClipHandler.AudioSet, UT_AudioClipHandler.AudioGroup> SetGroup =
            AccessTools.FieldRefAccess<UT_AudioClipHandler.AudioSet, UT_AudioClipHandler.AudioGroup>("parentGroup");
        private static readonly AccessTools.FieldRef<ENT_Player, float> FootstepTime = AccessTools.FieldRefAccess<ENT_Player, float>("footstepTime");
        private static readonly AccessTools.FieldRef<ENT_Player, ENT_Player.Footsteps> CurFootstep = AccessTools.FieldRefAccess<ENT_Player, ENT_Player.Footsteps>("curFootstep");

        private static readonly Dictionary<string, UT_AudioClipHandler.AudioSet> _sets = new Dictionary<string, UT_AudioClipHandler.AudioSet>();
        private static readonly Dictionary<string, Cosmetic_Voice> _voices = new Dictionary<string, Cosmetic_Voice>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _missingVoices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static UT_AudioClipHandler _setsOf;
        private static string _sentVoices;
        private static float _nextVoices;
        private static int _depth;

        public static int Sent, Played, Unresolved, Voiced;

        public static void ForceResend() => _sentVoices = null;

        private static readonly Dictionary<string, Cosmetic_Voice> _received = new Dictionary<string, Cosmetic_Voice>(StringComparer.OrdinalIgnoreCase);

        public static bool HasVoice(string id) => FindVoice(id) != null;

        public static void AddVoice(string id, Cosmetic_Voice voice)
        {
            if (string.IsNullOrEmpty(id) || voice == null) return;
            _received[id] = voice;
            _voices[id] = voice;
            _missingVoices.Remove(id);
        }

        public static void ClearReceived()
        {
            foreach (var id in _received.Keys) _voices.Remove(id);
            _received.Clear();
        }

        public static void Reset()
        {
            _sentVoices = null;
            _sets.Clear();
            _setsOf = null;
            _voices.Clear();
            _missingVoices.Clear();
        }

        internal static void Enter() => _depth++;

        internal static void Exit(UT_AudioClipHandler.AudioSet set, float volume)
        {
            if (--_depth > 0) return;
            if (_depth < 0) _depth = 0;
            if (set == null || set.loop || !Net.Active || Net.Suppressed) return;
            var p = ENT_Player.GetPlayer();
            if (p == null || p.clipHandler == null || SetHandler(set) != p.clipHandler) return;
            var group = SetGroup(set);
            if (group == null || string.IsNullOrEmpty(group.name) || string.IsNullOrEmpty(set.name)) return;
            Send(new PlayerSoundMsg { Volume = volume, Group = group.name, Set = set.name });
        }

        internal static float BeforeFootstep(ENT_Player p) => p != null ? FootstepTime(p) : 0f;

        internal static void AfterFootstep(ENT_Player p, float before)
        {
            if (p == null || p != ENT_Player.GetPlayer() || FootstepTime(p) <= before || !Net.Active || Net.Suppressed) return;
            var step = CurFootstep(p);
            if (step == null) return;
            Send(new PlayerSoundMsg { Footstep = true, Volume = 1f, Group = FootstepGroup, Set = step.material.ToString() });
        }

        private static void Send(PlayerSoundMsg m)
        {
            Net.Send(m, Target.Others, Delivery.Unreliable);
            Sent++;
        }

        public static void TickSend()
        {
            float now = Time.unscaledTime;
            string ids = LocalVoices();
            if (_sentVoices == ids && now < _nextVoices) return;
            if (_sentVoices != ids) CtLog.Info("[Players] my voice cosmetics: " + (ids.Length > 0 ? ids : "(default)"));
            _sentVoices = ids;
            _nextVoices = now + Refresh;
            Net.Send(new VoiceCosmeticsMsg { Ids = ids.Length > 0 ? ids.Split(',') : Array.Empty<string>() }, Target.Others, Delivery.Reliable);
        }

        private static string LocalVoices()
        {
            try
            {
                var list = CL_CosmeticManager.GetActiveVoiceCosmetics();
                if (list == null || list.Count == 0) return "";
                var ids = new List<string>();
                foreach (var v in list)
                {
                    string id = v?.cosmeticInfo?.id;
                    if (!string.IsNullOrEmpty(id) && id.IndexOf(',') < 0 && ids.Count < VoiceCosmeticsMsg.Max) ids.Add(id);
                }
                return string.Join(",", ids);
            }
            catch (Exception e) { CtLog.Debug("[Players] voice cosmetics: " + e.Message); return ""; }
        }

        public static void OnVoices(VoiceCosmeticsMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var rp = RemotePlayers.GetOrAdd(ctx.Sender);
            if (rp == null) return;
            var ids = m.Ids ?? Array.Empty<string>();
            string joined = string.Join(",", ids);
            if (string.Join(",", rp.Voices) == joined) return;
            rp.Voices = ids;
            var missing = new List<string>();
            foreach (string id in ids) if (FindVoice(id) == null) missing.Add(id);
            CtLog.Info($"[Players] {rp.Name} voice cosmetics: {(joined.Length > 0 ? joined : "(default)")}{(missing.Count > 0 ? " (not installed here: " + string.Join(", ", missing) + ")" : "")}");
        }

        public static void OnSound(PlayerSoundMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            try
            {
                if (!RemotePlayers.All.TryGetValue(ctx.Sender, out var rp) || !SourcePos(rp, m.Footstep, out var pos)) return;
                var local = ENT_Player.GetPlayer();
                if (local == null) return;
                AudioClip clip = VoiceClip(rp, m.Group, m.Set);
                if (clip != null) Voiced++;
                if (m.Footstep)
                {
                    var step = FindFootstep(local, m.Set);
                    if (step == null) { Unresolved++; return; }
                    if (clip == null && step.audio != null && step.audio.Count > 0) clip = step.audio[UnityEngine.Random.Range(0, step.audio.Count)];
                    if (clip == null) return;
                    AudioManager.PlaySound(clip, pos, step.volume * m.Volume, UnityEngine.Random.Range(step.minPitch, step.maxPitch), 1f, false, 1f, null);
                    Played++;
                    return;
                }
                var set = FindSet(local.clipHandler, m.Group, m.Set);
                if (set == null) { Unresolved++; return; }
                if (set.loop) return;
                if (clip == null && set.clips != null && set.clips.Count > 0) clip = set.clips[UnityEngine.Random.Range(0, set.clips.Count)];
                if (clip == null) return;
                float vol = UnityEngine.Random.Range(set.minVolume, set.maxVolume) * local.clipHandler.globalVolume * m.Volume;
                AudioManager.PlaySound(clip, pos, vol, UnityEngine.Random.Range(set.minPitch, set.maxPitch), 1f, false, set.reverbZoneMix,
                    set.useCustomMixerGroup ? set.customMixerGroup : null);
                Played++;
            }
            catch (Exception e) { CtLog.Debug("[Players] player sound: " + e.Message); }
        }

        private static bool SourcePos(RemotePlayer rp, bool feet, out Vector3 pos)
        {
            pos = default;
            var av = rp.Avatar;
            if (av != null && av.Visible && av.Root != null) { pos = feet ? av.Root.transform.position : av.HeadPosition; return true; }
            if (!rp.Resolved) return false;
            pos = rp.WorldPos;
            return true;
        }

        private static ENT_Player.Footsteps FindFootstep(ENT_Player p, string material)
        {
            if (p.footsteps == null || string.IsNullOrEmpty(material)) return null;
            foreach (var f in p.footsteps) if (f != null && f.material.ToString() == material) return f;
            return null;
        }

        private static UT_AudioClipHandler.AudioSet FindSet(UT_AudioClipHandler handler, string group, string name)
        {
            if (handler == null || string.IsNullOrEmpty(group) || string.IsNullOrEmpty(name)) return null;
            if (_setsOf != handler) { _sets.Clear(); _setsOf = handler; }
            string key = group + ":" + name;
            if (_sets.TryGetValue(key, out var hit)) return hit;
            UT_AudioClipHandler.AudioSet found = null;
            if (handler.groups != null)
                foreach (var g in handler.groups)
                {
                    if (g?.audioSets == null || g.name != group) continue;
                    foreach (var s in g.audioSets) if (s != null && s.name == name) { found = s; break; }
                    if (found != null) break;
                }
            return _sets[key] = found;
        }

        private static AudioClip VoiceClip(RemotePlayer rp, string group, string name)
        {
            if (rp.Voices == null || rp.Voices.Length == 0) return null;
            foreach (string id in rp.Voices)
            {
                var sets = FindVoice(id)?.cosmeticData?.clipHandlerOverride?.setOverrides;
                if (sets == null) continue;
                foreach (var o in sets)
                    if (o != null && o.groupName == group && o.setName == name && o.clips != null && o.clips.Count > 0)
                    {
                        var clip = o.GetClip();
                        if (clip != null) return clip;
                    }
            }
            return null;
        }

        private static Cosmetic_Voice FindVoice(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            if (_received.TryGetValue(id, out var v) && v != null) return v;
            if (_voices.TryGetValue(id, out v) && v != null) return v;
            if (_missingVoices.Contains(id)) return null;
            try
            {
                var all = CL_CosmeticManager.GetAllLoadedCosmetics();
                if (all != null)
                    foreach (var c in all)
                        if (c is Cosmetic_Voice voice && voice.cosmeticInfo != null && !string.IsNullOrEmpty(voice.cosmeticInfo.id))
                            _voices[voice.cosmeticInfo.id] = voice;
            }
            catch (Exception e) { CtLog.Debug("[Players] voice lookup: " + e.Message); }
            if (_voices.TryGetValue(id, out v) && v != null) return v;
            _missingVoices.Add(id);
            return null;
        }

        public static string Describe() => $"player sounds sent {Sent}, played {Played} ({Voiced} with a voice cosmetic), unresolved {Unresolved}";
    }

    [HarmonyPatch]
    internal static class PlayerSoundPatches
    {
        [HarmonyPatch(typeof(UT_AudioClipHandler.AudioSet), nameof(UT_AudioClipHandler.AudioSet.Play), new[] { typeof(float), typeof(AudioSource) })]
        [HarmonyPrefix]
        private static void PlayPrefix() => PlayerSounds.Enter();

        [HarmonyPatch(typeof(UT_AudioClipHandler.AudioSet), nameof(UT_AudioClipHandler.AudioSet.Play), new[] { typeof(float), typeof(AudioSource) })]
        [HarmonyFinalizer]
        private static void PlayFinalizer(UT_AudioClipHandler.AudioSet __instance, float __0)
        {
            try { PlayerSounds.Exit(__instance, __0); } catch (Exception e) { CtLog.Debug("[Players] player sound send: " + e.Message); }
        }

        [HarmonyPatch(typeof(UT_AudioClipHandler.AudioSet), nameof(UT_AudioClipHandler.AudioSet.Play), new[] { typeof(float), typeof(Vector3) })]
        [HarmonyPrefix]
        private static void PlayAtPrefix() => PlayerSounds.Enter();

        [HarmonyPatch(typeof(UT_AudioClipHandler.AudioSet), nameof(UT_AudioClipHandler.AudioSet.Play), new[] { typeof(float), typeof(Vector3) })]
        [HarmonyFinalizer]
        private static void PlayAtFinalizer(UT_AudioClipHandler.AudioSet __instance, float __0)
        {
            try { PlayerSounds.Exit(__instance, __0); } catch (Exception e) { CtLog.Debug("[Players] player sound send: " + e.Message); }
        }

        [HarmonyPatch(typeof(ENT_Player), "FootstepAudio")]
        [HarmonyPrefix]
        private static void FootstepPrefix(ENT_Player __instance, out float __state) => __state = PlayerSounds.BeforeFootstep(__instance);

        [HarmonyPatch(typeof(ENT_Player), "FootstepAudio")]
        [HarmonyPostfix]
        private static void FootstepPostfix(ENT_Player __instance, float __state)
        {
            try { PlayerSounds.AfterFootstep(__instance, __state); } catch (Exception e) { CtLog.Debug("[Players] footstep send: " + e.Message); }
        }
    }
}
