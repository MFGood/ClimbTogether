using System;

namespace ClimbTogether.Networking
{
    public static class ReplConfig
    {
        private const int OldDefaultBudget = 12 * 1024;
        public static int BudgetBytesPerSec = 32 * 1024;
        public static float BurstSeconds = 0.25f;
        public static int NetTickRate = NetConst.TickRate;
        public static float LodFullFraction = 0.4f;
        public static float LodMinFactor = 0.25f;
        public static int MaxPendingStates = 4096;
        public static double PendingStateTtl = 10.0;
        public static int MaxQueuedSpawns = 1024;
        public static double SpawnQueueTtl = 300.0;

        internal static void Bind()
        {
            var budget = ConfigKeys.Bind(ConfigKeys.Network, "ReplicationBudgetBytesPerSec", BudgetBytesPerSec,
                "Max bytes/second of object-state snapshots sent to each peer.");
            var tick = ConfigKeys.Bind(ConfigKeys.Network, "ReplicationTickRate", NetTickRate,
                "Snapshot tick rate in Hz (5..60).");
            var smooth = ConfigKeys.Bind(ConfigKeys.Network, "CorrectionSmoothingSeconds", CorrectionSmoother.TimeConstant,
                "How long remote players, props and creatures take to ease out a jump when late data corrects where they were extrapolated (time constant, seconds). 0 snaps instead.");
            if (smooth != null) CorrectionSmoother.TimeConstant = Math.Max(0f, Math.Min(1f, smooth.Value));
            if (budget != null && budget.Value == OldDefaultBudget)
            {
                CtLog.Info($"[Config] ReplicationBudgetBytesPerSec was the earlier default, updated to {BudgetBytesPerSec}");
                budget.Value = BudgetBytesPerSec;
            }
            if (budget != null) BudgetBytesPerSec = Math.Max(2048, budget.Value);
            if (tick != null) NetTickRate = Math.Max(5, Math.Min(60, tick.Value));
        }
    }
}
