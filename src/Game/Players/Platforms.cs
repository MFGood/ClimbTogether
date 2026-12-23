using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal static class Platforms
    {
        public static int Resolved, Unresolved;

        public static bool TryGetId(Transform t, out NetId id)
        {
            id = NetId.None;
            if (t == null) return false;
            var no = t.GetComponent<NetObject>();
            if (no != null && no.IsRegistered && !no.Id.IsNone) { id = no.Id; return true; }
            return StaticIds.TryGet(t, out id) && !id.IsNone;
        }

        public static bool TryResolve(NetId id, out Transform t)
        {
            t = null;
            if (id.IsNone) return false;
            if (Replicator.TryGet(id, out var o) && o != null) t = o.transform;
            else if (StaticIds.TryResolve(id, out var st)) t = st;
            return t != null;
        }

        public static bool TrySample(ENT_Player p, out Transform parent, out Vector3 carriedWorld)
        {
            parent = null; carriedWorld = default;
            SoftParent sp;
            try { sp = p.GetSoftParent(); } catch { return false; }
            if (sp == null || !sp.IsParented()) return false;
            parent = sp.GetParent();
            if (parent == null) return false;
            carriedWorld = sp.GetUpdatedPosition();
            return Finite.Ok(carriedWorld);
        }

        public static bool TryResolveWorld(in PoseState s, out Vector3 world, out float yaw, out NetId frame)
        {
            yaw = s.Yaw;
            frame = NetId.None;
            if (s.OnPlatform)
            {
                if (TryResolve(s.Platform, out var t))
                {
                    world = t.TransformPoint(s.PlatPos);
                    yaw = t.eulerAngles.y + s.PlatYaw;
                    frame = s.Platform;
                    Resolved++;
                    return true;
                }
                Unresolved++;
            }
            return LevelSpace.TryToWorld(s.Level, s.Pos, out world);
        }
    }
}
