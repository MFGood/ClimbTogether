using System.Collections.Generic;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.World
{
    public static class WorldPause
    {
        public static bool MenuOpen { get; internal set; }
        internal static int LastUnpauseFrame = -1;
    }

    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.Pause))]
    internal static class Patch_CL_GameManager_Pause
    {
        private static bool Prefix(CL_GameManager __instance)
        {
            if (!Net.Active) return true;
            if (Time.frameCount == WorldPause.LastUnpauseFrame) return false;
            if (WorldPause.MenuOpen) { __instance.UnPause(); return false; }
            Cursor.lockState = CursorLockMode.None;
            WorldAccess.SetShowCursor(true);
            if (__instance.pauseMenu != null) __instance.pauseMenu.SetActive(true);
            WorldPause.MenuOpen = true;
            SessionPause.SetLocal(true);
            return false;
        }
    }

    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.UnPause))]
    internal static class Patch_CL_GameManager_UnPause
    {
        private static bool Prefix(CL_GameManager __instance)
        {
            if (!Net.Active) return true;
            if (!CL_GameManager.isDead())
            {
                Cursor.lockState = CursorLockMode.Locked;
                WorldAccess.SetShowCursor(false);
            }
            if (__instance.pauseMenu != null) __instance.pauseMenu.SetActive(false);
            CommandConsole.HideConsole();
            WorldPause.MenuOpen = false;
            SessionPause.SetLocal(false);
            WorldPause.LastUnpauseFrame = Time.frameCount;
            return false;
        }
    }

    [HarmonyPatch]
    internal static class Patch_PausedPlayerInput
    {
        internal static int Scopes;

        private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(ENT_Player), "Update");
            yield return AccessTools.Method(typeof(ENT_Player), "LateUpdate");
            yield return AccessTools.Method(typeof(InputManager), nameof(InputManager.UpdateInputs));
            yield return AccessTools.Method(typeof(Inventory), "Update");
        }

        private static void Prefix(out bool __state)
        {
            __state = false;
            var gm = CL_GameManager.gMan;
            if (!Net.Active || !WorldPause.MenuOpen || gm == null || gm.isPaused) return;
            gm.isPaused = true;
            __state = true;
            Scopes++;
        }

        private static System.Exception Finalizer(System.Exception __exception, bool __state)
        {
            if (__state && CL_GameManager.gMan != null) CL_GameManager.gMan.isPaused = false;
            return __exception;
        }
    }

    [HarmonyPatch(typeof(CL_GameManager), "Update")]
    internal static class Patch_CL_GameManager_Update_PauseFlag
    {
        private static void Prefix(CL_GameManager __instance, out bool __state)
        {
            __state = false;
            if (!SessionPause.HoldingFlag || __instance == null || !__instance.isPaused) return;
            __instance.isPaused = false;
            __state = true;
        }

        private static System.Exception Finalizer(System.Exception __exception, CL_GameManager __instance, bool __state)
        {
            if (__state && __instance != null && SessionPause.HoldingFlag) __instance.isPaused = true;
            return __exception;
        }
    }

    [HarmonyPatch(typeof(DEN_Remains_Active), "Update")]
    internal static class Patch_DEN_Remains_Active_Update
    {
        private static bool Prefix() => !SessionPause.Active;
    }

    [HarmonyPatch]
    internal static class Patch_RunEnding
    {
        private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            foreach (string n in new[] { "RestartScene", "LoadMainMenu", "LoadScene", "LoadGamemode", "KillPlayer", "UnsafeExit", "Win" })
            {
                var m = AccessTools.Method(typeof(UT_GameStateController), n);
                if (m != null) yield return m;
            }
            yield return AccessTools.Method(typeof(CL_GameManager), nameof(CL_GameManager.Die));
            yield return AccessTools.Method(typeof(CL_GameManager), nameof(CL_GameManager.RestartScene));
            yield return AccessTools.Method(typeof(CL_GameManager), nameof(CL_GameManager.LoadScene), new[] { typeof(string), typeof(bool) });
        }

        private static void Prefix() => SessionPause.EndingAt = Time.unscaledTime;
    }

    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.RefreshTimescale))]
    internal static class Patch_CL_GameManager_RefreshTimescale
    {
        private static bool Prefix()
        {
            if (!Net.Active || CL_GameManager.runHasEnded) return true;
            float ts;
            if (StartGate.Holding || SessionPause.Active) ts = 0f;
            else if (Net.IsHost) ts = 1f;
            else ts = Mathf.Clamp01(WorldAccess.TempTimeScaleMult);
            Time.timeScale = ts;
            WorldAccess.SetPlayerPerceivedTimeScale(1f);
            return false;
        }
    }

    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.FreezeForTime))]
    internal static class Patch_CL_GameManager_FreezeForTime
    {
        private static bool Prefix() => !Net.IsHost;
    }

    public static class SessionPause
    {
        public const float HeartbeatSeconds = 2f;
        public const float StaleSeconds = 7f;

        private static uint _hostRaw;
        private static readonly float[] _lastReport = new float[32];
        private static float _nextHostTick, _nextHeartbeat, _nextReport, _lastStateAt;
        private static bool _audioPausedByUs, _wasDead, _lastActive;
        private static readonly List<(string key, string name)> _await = new List<(string, string)>();
        private static string _sentWaiting = "";

        public static uint Mask { get; private set; }
        public static double ResumeAt { get; private set; }
        public static bool CountingDown => ResumeAt > 0 && Net.Time < ResumeAt;
        public static int CountdownSecondsLeft => CountingDown ? Mathf.Max(1, Mathf.CeilToInt((float)(ResumeAt - Net.Time))) : 0;
        public static int CountdownSeconds = 3;
        private static double _hostResumeAt;
        private static bool _hostWasPaused;
        private static int _lastBeep;
        public static string Waiting { get; private set; } = "";
        public static int WaitingCount { get; private set; }
        private static bool WaitingApplies => WaitingCount > 0 && (Net.IsHost || Rejoin.Settled);
        public static bool Active => Net.Active && (Mask != 0 || WaitingApplies || CountingDown) && !CL_GameManager.runHasEnded && CL_GameManager.gMan != null && !NetScene.InMenu;
        public static bool WaitingShown => Net.Active && WaitingApplies;
        public static int Broadcasts, Dropped, Healed;
        internal static float DevMuteUntil;
        internal static float EndingAt = -100f;
        private static int _settleFrame = -1;
        private static bool _flagByUs;
        private static CL_GameManager _flagGm;
        internal static bool HoldingFlag => _flagByUs && _flagGm == CL_GameManager.gMan;

        internal static void Init()
        {
            var cfg = ConfigKeys.Bind(ConfigKeys.Rules, "ResumeCountdownSeconds", CountdownSeconds, new BepInEx.Configuration.ConfigDescription(
                "Host only. When every player has closed the pause menu, the run stays frozen this many seconds while a countdown beeps, " +
                "so everyone can get ready. 0 = resume at once.", new BepInEx.Configuration.AcceptableValueRange<int>(0, 10)));
            if (cfg != null) CountdownSeconds = Mathf.Clamp(cfg.Value, 0, 10);
            ResumeBeeps.Bind();
            Net.On<PauseRequestMsg>(OnRequest);
            Net.On<PauseStateMsg>(OnState);
        }

        internal static void SetLocal(bool open)
        {
            if (!Net.Active) return;
            _nextReport = Time.unscaledTime + HeartbeatSeconds;
            if (open && LocalOutOfPlay())
            {
                if (!_deadPauseLogged) CtLog.Info("[World] pause: the local player is dead or spectating; the menu does not pause the others");
                _deadPauseLogged = true;
                open = false;
            }
            else if (!open) _deadPauseLogged = false;
            if (Net.IsHost) HostReport(Net.LocalPeer, open);
            else Net.Send(new PauseRequestMsg { Open = open }, Target.Host);
        }

        private static bool _deadPauseLogged;

        private static bool LocalOutOfPlay()
        {
            var p = ENT_Player.playerObject;
            return p != null && (p.dead || Spectator.Active);
        }

        private static string NoCountdownReason()
        {
            if (CL_GameManager.runHasEnded || CL_GameManager.gMan == null || NetScene.InMenu) return "the run has ended";
            if (Time.unscaledTime - EndingAt < 1.5f) return "the run is ending or restarting";
            int alive = PlayerRegistry.AliveCount;
            if (alive <= 1) return alive == 1 ? "only one player is alive" : "nobody is alive";
            return null;
        }

        private static void HostReport(byte peer, bool open)
        {
            if (peer >= 32) return;
            _lastReport[peer] = Time.unscaledTime;
            uint bit = 1u << peer;
            uint m = open ? (_hostRaw | bit) : (_hostRaw & ~bit);
            if (m != _hostRaw) CtLog.Info($"[World] pause: peer {peer} {(open ? "paused" : "resumed")}");
            _hostRaw = m;
            HostRecompute(false);
        }

        private static bool Eligible(byte peer, float now)
        {
            var info = Net.GetPeer(peer);
            if (info == null) return false;
            if (peer == Net.LocalPeer) return WorldPause.MenuOpen && CL_GameManager.gMan != null && !LocalOutOfPlay();
            return info.InGame && now - _lastReport[peer] <= StaleSeconds;
        }

        private static void HostRecompute(bool heartbeat)
        {
            if (!Net.IsHost) return;
            float now = Time.unscaledTime;
            uint eff = 0;
            for (int i = 0; i < 32; i++)
            {
                uint bit = 1u << i;
                if ((_hostRaw & bit) == 0) continue;
                if (Eligible((byte)i, now)) { eff |= bit; continue; }
                _hostRaw &= ~bit;
                Dropped++;
                CtLog.Info($"[World] pause: peer {i} no longer counts (left / not in the run / no report for {StaleSeconds:0} s): dropped");
            }
            string waiting = WaitingText();
            bool pausedNow = eff != 0 || _await.Count > 0;
            double resumeAt = _hostResumeAt;
            if (pausedNow) { resumeAt = 0; _settleFrame = -1; }
            else if (_hostWasPaused && CountdownSeconds > 0 && !CL_GameManager.runHasEnded && CL_GameManager.gMan != null)
            {
                if (_settleFrame < 0) _settleFrame = Time.frameCount;
                if (Time.frameCount < _settleFrame + 2) { _nextHostTick = 0f; return; }
                _settleFrame = -1;
                string why = NoCountdownReason();
                if (why == null)
                {
                    resumeAt = Net.Time + CountdownSeconds;
                    CtLog.Info($"[World] pause: everyone resumed; the run continues in {CountdownSeconds} s");
                }
                else CtLog.Info($"[World] pause: everyone resumed; no countdown because {why}");
            }
            else _settleFrame = -1;
            if (resumeAt > 0 && Net.Time >= resumeAt) resumeAt = 0;
            if (resumeAt == 0 && _hostResumeAt > 0 && pausedNow) CtLog.Info("[World] pause: countdown cancelled, paused again");
            _hostWasPaused = pausedNow;
            bool changed = eff != Mask || waiting != _sentWaiting || resumeAt != _hostResumeAt;
            _hostResumeAt = resumeAt;
            if (eff != Mask) CtLog.Info($"[World] pause: set {Mask:X} -> {eff:X}");
            if ((changed || (heartbeat && (pausedNow || resumeAt > 0))) && Time.unscaledTime >= DevMuteUntil)
            {
                Broadcasts++;
                _sentWaiting = waiting;
                Net.Send(new PauseStateMsg { Mask = eff, Waiting = waiting, WaitingCount = (byte)_await.Count, ResumeAt = resumeAt }, Target.Others);
            }
            Apply(eff, waiting, _await.Count, resumeAt);
        }

        private static string WaitingText()
        {
            if (_await.Count == 0) return "";
            var names = new List<string>();
            foreach (var w in _await) names.Add(string.IsNullOrEmpty(w.name) ? "?" : w.name);
            string s = string.Join(", ", names);
            return s.Length > 180 ? s.Substring(0, 180) : s;
        }

        internal static void HostAwait(string key, string name)
        {
            if (!Net.IsHost || string.IsNullOrEmpty(key)) return;
            foreach (var w in _await) if (w.key == key) return;
            _await.Add((key, name ?? ""));
            CtLog.Info($"[World] pause: {name} [{key}] disconnected; the run waits for a reconnect (host: P continues)");
            HostRecompute(false);
        }

        internal static void HostReconnected(string key)
        {
            if (!Net.IsHost) return;
            int n = _await.RemoveAll(w => w.key == key);
            if (n == 0) return;
            CtLog.Info($"[World] pause: [{key}] is back; {(_await.Count == 0 ? "resuming" : _await.Count + " still awaited")}");
            HostRecompute(false);
        }

        private static void HostContinue()
        {
            var gone = new List<(string key, string name)>(_await);
            _await.Clear();
            CtLog.Info($"[World] pause: the host continues without {gone.Count} disconnected player(s)");
            foreach (var w in gone)
            {
                try { Rejoin.MarkLeftDead(w.key, w.name); }
                catch (System.Exception e) { CtLog.Warn("[World] pause: marking a disconnected player dead: " + e.Message); }
            }
            HostRecompute(false);
        }

        private static void OnRequest(PauseRequestMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            HostReport(ctx.Sender, m.Open);
        }

        private static void OnState(PauseStateMsg m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost) return;
            _lastStateAt = Time.unscaledTime;
            Apply(m.Mask, m.Waiting ?? "", m.WaitingCount, m.ResumeAt);
        }

        private static void Apply(uint mask, string waiting, int count, double resumeAt)
        {
            Mask = mask;
            ResumeAt = mask == 0 && count == 0 && resumeAt > 0 && !double.IsNaN(resumeAt) && !double.IsInfinity(resumeAt)
                ? System.Math.Min(resumeAt, Net.Time + 10.5) : 0;
            Waiting = count > 0 ? waiting ?? "" : "";
            WaitingCount = count;
            Refresh();
        }

        private static void Refresh()
        {
            Beep();
            bool active = Active;
            SyncFlag(active);
            if (active != _lastActive)
            {
                _lastActive = active;
                if (CL_GameManager.gMan != null) CL_GameManager.RefreshTimescale();
            }
            SyncAudio();
        }

        private static void Beep()
        {
            int left = CountdownSecondsLeft;
            if (left == _lastBeep) return;
            bool resumed = _lastBeep > 0 && left == 0 && Mask == 0 && WaitingCount == 0;
            _lastBeep = left;
            if (left > 0) ResumeBeeps.Tick();
            else if (resumed) ResumeBeeps.Go();
        }

        private static void SyncFlag(bool active)
        {
            var gm = CL_GameManager.gMan;
            if (_flagByUs && _flagGm != gm) { _flagByUs = false; _flagGm = null; }
            if (gm == null) return;
            if (active)
            {
                if (!gm.isPaused) { gm.isPaused = true; _flagByUs = true; _flagGm = gm; }
            }
            else if (_flagByUs)
            {
                _flagByUs = false;
                _flagGm = null;
                if (!CL_GameManager.runHasEnded) gm.isPaused = false;
            }
        }

        private static void SyncAudio()
        {
            bool want = Active;
            if (want && !AudioListener.pause) { AudioListener.pause = true; _audioPausedByUs = true; }
            else if (!want && _audioPausedByUs) { AudioListener.pause = false; _audioPausedByUs = false; }
        }

        internal static void Tick()
        {
            if (!Net.Active) return;
            float now = Time.unscaledTime;
            var gm = CL_GameManager.gMan;
            if (WorldPause.MenuOpen)
            {
                var menu = gm != null ? gm.pauseMenu : null;
                if (gm == null || menu == null || !menu.activeInHierarchy || CL_GameManager.runHasEnded)
                {
                    CtLog.Info($"[World] pause: local pause menu {(gm == null || menu == null ? "is gone" : CL_GameManager.runHasEnded ? "outlived the run" : "was hidden")} without UnPause: resuming");
                    Healed++;
                    WorldPause.MenuOpen = false;
                    SetLocal(false);
                }
            }
            var me = ENT_Player.playerObject;
            bool dead = me != null && me.dead;
            if (dead && !_wasDead && WorldPause.MenuOpen && gm != null)
            {
                CtLog.Info("[World] pause: the local player died with the pause menu open: closing it");
                Healed++;
                gm.UnPause();
            }
            _wasDead = dead;
            if (now >= _nextReport)
            {
                if (WorldPause.MenuOpen || Net.IsHost) SetLocal(WorldPause.MenuOpen);
                else _nextReport = now + HeartbeatSeconds;
            }
            if (Net.IsHost && _await.Count > 0 && !WorldPause.MenuOpen && Notices.HotkeyDown(KeyCode.P)) HostContinue();
            if (Net.IsHost)
            {
                if (_hostResumeAt > 0 && Net.Time >= _hostResumeAt) _nextHostTick = 0f;
                if (now >= _nextHostTick)
                {
                    _nextHostTick = now + 0.25f;
                    bool beat = now >= _nextHeartbeat;
                    if (beat) _nextHeartbeat = now + HeartbeatSeconds;
                    HostRecompute(beat);
                }
            }
            else if ((Mask != 0 || WaitingCount > 0) && now - _lastStateAt > StaleSeconds)
            {
                CtLog.Warn($"[World] pause: no word from the host for {StaleSeconds:0} s while paused: resuming here");
                Healed++;
                Apply(0, "", 0, 0);
            }
            Refresh();
        }

        internal static void OnSceneLoaded()
        {
            WorldPause.MenuOpen = false;
            _wasDead = false;
            if (!Net.Active) { Reset(); return; }
            SetLocal(false);
            SyncAudio();
        }

        internal static void HostRunStarted()
        {
            if (!Net.IsHost) return;
            _hostRaw = WorldPause.MenuOpen && Net.LocalPeer < 32 ? 1u << Net.LocalPeer : 0u;
            _await.Clear();
            _hostWasPaused = false;
            _hostResumeAt = 0;
            HostRecompute(true);
        }

        internal static void PeerLeft(byte peer)
        {
            if (!Net.IsHost || peer >= 32) return;
            _hostRaw &= ~(1u << peer);
            HostRecompute(false);
        }

        internal static void PeerJoined(byte peer)
        {
            if (Net.IsHost && (Mask != 0 || _await.Count > 0 || _hostResumeAt > 0)) Net.Send(new PauseStateMsg { Mask = Mask, Waiting = WaitingText(), WaitingCount = (byte)_await.Count, ResumeAt = _hostResumeAt }, Target.ToPeer(peer));
        }

        internal static void Reset()
        {
            bool was = _lastActive || Mask != 0 || WaitingCount > 0;
            _hostRaw = 0; Mask = 0; _wasDead = false; _lastActive = false;
            ResumeAt = 0; _hostResumeAt = 0; _hostWasPaused = false; _lastBeep = 0; _settleFrame = -1;
            if (_flagByUs) { var gm = CL_GameManager.gMan; if (gm != null && gm == _flagGm && !CL_GameManager.runHasEnded) gm.isPaused = false; }
            _flagByUs = false; _flagGm = null;
            _await.Clear(); _sentWaiting = ""; Waiting = ""; WaitingCount = 0;
            if (_audioPausedByUs) { AudioListener.pause = false; _audioPausedByUs = false; }
            if (was) RestoreTimeScale();
        }

        internal static void RestoreTimeScale()
        {
            if (CL_GameManager.gMan == null) { if (Time.timeScale == 0f) Time.timeScale = 1f; return; }
            try { CL_GameManager.RefreshTimescale(); }
            catch (System.Exception e) { CtLog.Debug("[World] pause: refresh time scale: " + e.Message); Time.timeScale = 1f; }
        }

        public static string Describe() => $"pause mask={Mask:X} raw={_hostRaw:X} resumeIn={(CountingDown ? ResumeAt - Net.Time : 0):0.0} waiting={WaitingCount}({Waiting}) menu={WorldPause.MenuOpen} active={Active} flag={_flagByUs} ts={Time.timeScale:0.##} audioPaused={AudioListener.pause} broadcasts={Broadcasts} dropped={Dropped} healed={Healed}";
    }


    [NetMessage(MsgIds.WorldBase + 16, RateLimit = 10)]
    public struct PauseRequestMsg : INetMessage
    {
        public bool Open;
        public void Write(BitWriter w) => w.WriteBool(Open);
        public void Read(BitReader r) => Open = r.ReadBool();
    }

    [NetMessage(MsgIds.WorldBase + 17, HostOnly = true)]
    public struct PauseStateMsg : INetMessage
    {
        public uint Mask;
        public byte WaitingCount;
        public string Waiting;
        public double ResumeAt;
        public void Write(BitWriter w) { w.WriteUInt(Mask); w.WriteByte(WaitingCount); w.WriteString(Waiting ?? "", 200); w.WriteULong((ulong)System.BitConverter.DoubleToInt64Bits(ResumeAt)); }
        public void Read(BitReader r) { Mask = r.ReadUInt(); WaitingCount = r.ReadByte(); Waiting = r.ReadString(200); ResumeAt = System.BitConverter.Int64BitsToDouble((long)r.ReadULong()); }
    }
}
