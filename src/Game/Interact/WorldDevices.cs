using System;
using System.Collections.Generic;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    public static class WorldDevices
    {
        internal static readonly AccessTools.FieldRef<ENV_WarpFissure, ENV_WarpFissure.FissureState> FissureStateOf =
            AccessTools.FieldRefAccess<ENV_WarpFissure, ENV_WarpFissure.FissureState>("fissureState");
        internal static readonly AccessTools.FieldRef<App_Unlocker, bool> UnlockerUnlocked = AccessTools.FieldRefAccess<App_Unlocker, bool>("unlocked");
        internal static readonly AccessTools.FieldRef<App_Unlocker, OS_Window> UnlockerWindow = AccessTools.FieldRefAccess<App_Unlocker, OS_Window>("window");
        internal static readonly AccessTools.FieldRef<App_FrequencyUnlocker, OS_Window> FrequencyWindow = AccessTools.FieldRefAccess<App_FrequencyUnlocker, OS_Window>("window");
        internal static readonly AccessTools.FieldRef<OS_Window, OS_Manager> WindowOs = AccessTools.FieldRefAccess<OS_Window, OS_Manager>("os");

        private static readonly HashSet<string> AllowedComputerEvents = new HashSet<string> { "unlock" };
        private static readonly Dictionary<int, bool> _freqKnown = new Dictionary<int, bool>();

        public static int FissureReports, FissureUses, ComputerEvents, Prints, JumpPadSkips;

        public static void Init()
        {
            Net.On<FissureEvent>(OnFissure);
            Net.On<ComputerEvent>(OnComputer);
            Net.On<PrinterPrint>(OnPrint);
        }

        public static void Reset() { _freqKnown.Clear(); EndPrint(); }


        private static int Level(ENV_WarpFissure.FissureState s)
            => s == ENV_WarpFissure.FissureState.none ? 0 : s == ENV_WarpFissure.FissureState.peeked ? 1 : 2;

        internal static void AfterFissureChange(ENV_WarpFissure f, int before, FissureEventKind kind)
        {
            if (!Net.Active || f == null) return;
            int now = Level(FissureStateOf(f));
            if (now <= before) return;
            if (Net.IsHost) { WorldStates.Record(f, WorldStateKind.Fissure, now); return; }
            if (Net.Suppressed || !StaticIds.TryGet(f.transform, out var id)) return;
            FissureReports++;
            Net.Send(new FissureEvent { Id = id, Kind = kind, Peer = Net.LocalPeer }, Target.Host);
        }

        internal static int FissureLevel(ENV_WarpFissure f) => f == null ? 0 : Level(FissureStateOf(f));

        internal static bool ApplyFissure(ENV_WarpFissure f, int value)
        {
            if (f == null) return false;
            int cur = Level(FissureStateOf(f));
            if (value <= cur) return false;
            if (value >= 1 && cur == 0) f.PeekFissure();
            if (value >= 2) f.OpenFissure();
            return Level(FissureStateOf(f)) != cur;
        }

        internal static void AfterBlinkTeleport(ENV_WarpFissure f)
        {
            if (!Net.Active || Net.Suppressed || f == null || f.fissureOpen <= 0.1f || !StaticIds.TryGet(f.transform, out var id)) return;
            FissureUses++;
            Net.Send(new FissureEvent { Id = id, Kind = FissureEventKind.Used, Peer = Net.LocalPeer }, Net.IsHost ? Target.Others : Target.Host);
        }

        private static void OnFissure(FissureEvent m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var f = InteractScope.Resolve<ENV_WarpFissure>(m.Id);
            if (f == null) return;
            if (Net.IsHost)
            {
                if (!InteractScope.InRange(ctx.Sender, f.transform.position, 80f)) return;
                if (m.Kind == FissureEventKind.Used)
                {
                    FissureUsed(f, ctx.Sender);
                    Net.Send(new FissureEvent { Id = m.Id, Kind = FissureEventKind.Used, Peer = ctx.Sender }, Target.AllExcept(ctx.Sender));
                    return;
                }
                using (InteractScope.Apply())
                {
                    try { if (m.Kind == FissureEventKind.Peek) f.PeekFissure(); else f.OpenFissure(); }
                    catch (Exception e) { CtLog.Warn("[Fissure] apply: " + e.Message); }
                }
                return;
            }
            if (ctx.FromHost && m.Kind == FissureEventKind.Used) FissureUsed(f, m.Peer);
        }

        private static void FissureUsed(ENV_WarpFissure f, byte peer)
        {
            FissureUses++;
            CtLog.Info($"[Fissure] peer {peer} used warp fissure {f.name}");
            try { f.clipHandler?.PlaySound("fissure:use"); } catch { }
        }


        private static OS_Computer_Interface ComputerOf(OS_Window w)
        {
            if (w == null) return null;
            var os = WindowOs(w);
            return os != null ? os.worldInterface : null;
        }

        internal static void AfterUnlock(App_Unlocker app, bool wasUnlocked)
        {
            if (!Net.Active || Net.Suppressed || wasUnlocked || app == null || !UnlockerUnlocked(app)) return;
            SendComputerEvent(ComputerOf(UnlockerWindow(app)), "unlock");
        }

        internal static void FrequencyStarted(App_FrequencyUnlocker app)
        {
            if (app == null) return;
            _freqKnown[app.GetInstanceID()] = !string.IsNullOrEmpty(app.unlockTargetFlag) && CL_GameManager.HasActiveFlag(app.unlockTargetFlag);
        }

        internal static void FrequencyTick(App_FrequencyUnlocker app)
        {
            if (!Net.Active || app == null || string.IsNullOrEmpty(app.unlockTargetFlag)) return;
            int key = app.GetInstanceID();
            if (!_freqKnown.TryGetValue(key, out var known)) { FrequencyStarted(app); return; }
            if (known || !CL_GameManager.HasActiveFlag(app.unlockTargetFlag)) return;
            _freqKnown[key] = true;
            SendComputerEvent(ComputerOf(FrequencyWindow(app)), "unlock");
        }

        private static void SendComputerEvent(OS_Computer_Interface pc, string ev)
        {
            if (pc == null || !InteractScope.TryGetId(pc, out var id)) return;
            ComputerEvents++;
            Net.Send(new ComputerEvent { Id = id, EventName = ev }, Net.IsHost ? Target.Others : Target.Host);
        }

        private static void OnComputer(ComputerEvent m, MessageContext ctx)
        {
            if (ctx.IsLocal || m.EventName == null || !AllowedComputerEvents.Contains(m.EventName)) return;
            if (!Net.IsHost && !ctx.FromHost) return;
            var pc = InteractScope.Resolve<OS_Computer_Interface>(m.Id);
            if (pc == null) return;
            if (Net.IsHost && !InteractScope.InRange(ctx.Sender, pc.transform.position, 20f)) return;
            using (InteractScope.Apply())
            {
                try { pc.GetEventController()?.PlayEvent(m.EventName); }
                catch (Exception e) { CtLog.Warn("[Computer] event: " + e.Message); }
            }
            ComputerEvents++;
            if (Net.IsHost) Net.Send(m, Target.AllExcept(ctx.Sender));
        }


        private static ENV_ItemPrinter _printing;
        private static ItemPrinterRecipe _printingRecipe;
        private static bool _printSent;

        internal static void BeginPrint(App_ItemPrinter app, App_ItemPrinter_Card card)
        {
            if (!Net.IsClient || app == null || card == null) return;
            _printing = app.GetItemPrinter();
            _printingRecipe = card.GetRecipe();
            _printSent = false;
        }

        internal static void EndPrint() { _printing = null; _printingRecipe = null; _printSent = false; }

        internal static bool BeforePrinterCreate(ENV_ItemPrinter p, GameObject itemObject)
        {
            if (!Net.IsClient) return true;
            if (InteractScope.ClientWorldEffectsBlocked || p == null || p != _printing || _printSent) return false;
            _printSent = true;
            int r = p.itemPrinterRecipes != null ? p.itemPrinterRecipes.IndexOf(_printingRecipe) : -1;
            if (r < 0 || !InteractScope.TryGetId(p, out var id)) return false;
            Prints++;
            Net.Send(new PrinterPrint { Id = id, Recipe = r }, Target.Host);
            CtLog.Info($"[Printer] asked the host to print {_printingRecipe.name} at {id}");
            return false;
        }

        internal static void AfterPrinterCreate(ENV_ItemPrinter p)
        {
            if (Net.IsHost && p != null) WorldStates.Record(p, WorldStateKind.PrinterCrafts, WorldStates.PrinterCrafts(p));
        }

        private static void OnPrint(PrinterPrint m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            var p = InteractScope.Resolve<ENV_ItemPrinter>(m.Id);
            if (p == null || p.itemPrinterRecipes == null || m.Recipe < 0 || m.Recipe >= p.itemPrinterRecipes.Count) return;
            var rec = p.itemPrinterRecipes[m.Recipe];
            if (rec == null || rec.items == null || rec.unavailable) return;
            if (!InteractScope.InRange(ctx.Sender, p.transform.position, 20f)) return;
            if (WorldStates.PrinterCrafts(p) < 1 && p.maxCrafts > 0) { CtLog.Warn($"[Printer] peer {ctx.Sender}: no crafts left"); return; }
            WorldStates.PrinterCrafts(p)--;
            Prints++;
            CtLog.Info($"[Printer] printing {rec.name} for #{ctx.Sender} ({WorldStates.PrinterCrafts(p)}/{p.maxCrafts} left)");
            foreach (var item in rec.items)
            {
                if (item == null) continue;
                try { p.CreateItem(item.gameObject); }
                catch (Exception e) { CtLog.Warn("[Printer] create: " + e.Message); }
            }
        }


        internal static bool BeforeJump(ENV_JumpPad pad, Transform t)
        {
            if (!Net.Active || t == null || t.GetComponentInParent<RemotePlayerProxy>() == null) return true;
            JumpPadSkips++;
            try { if (pad.jumpSound != null) AudioManager.PlaySound(pad.jumpSound, pad.transform.position, pad.jumpVolume); } catch { }
            return false;
        }

        public static string Describe() => $"fissure reports={FissureReports} uses={FissureUses}; computer events={ComputerEvents}; prints={Prints}; jumppad proxy skips={JumpPadSkips}";
    }
}
