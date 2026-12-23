using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal static class LocalCarrier
    {
        private const float AirTime = 1f;
        private const float GroundTime = 0.3f;
        private const string PlatformTag = "Platform", WorldTag = "World";

        private static Transform _last;
        private static float _seenAt;

        public static void Reset() => _last = null;

        public static bool TryGet(ENT_Player p, out NetId id, out Transform carrier)
        {
            id = NetId.None;
            carrier = Find(p);
            if (carrier != null && StaticIds.TryGet(carrier, out id)) return true;
            carrier = null;
            return false;
        }

        private static Transform Find(ENT_Player p)
        {
            if (Spectator.IsOutOfPlay(p)) return _last = null;
            var attached = p.GetSoftParent();
            if (attached != null && attached.IsParented())
            {
                var parent = attached.GetParent();
                return Keep(parent.CompareTag(WorldTag) ? null : parent);
            }
            if (p.IsHanging()) return Keep(HeldPlatform(p));
            float grace = p.IsGrounded(false) || p.IsSwimming() ? GroundTime : AirTime;
            if (Time.time - _seenAt > grace) _last = null;
            return _last;
        }

        private static Transform Keep(Transform carrier)
        {
            _seenAt = Time.time;
            return _last = carrier;
        }

        private static Transform HeldPlatform(ENT_Player p)
        {
            if (p.hands == null) return null;
            foreach (var hand in p.hands)
            {
                if (hand == null || hand.holdTarget == null) continue;
                if (hand.interactState != ENT_Player.InteractType.hanging && hand.interactState != ENT_Player.InteractType.hold) continue;
                for (var t = hand.holdTarget; t != null && !LevelSpace.TryGetId(t, out _); t = t.parent)
                    if (t.CompareTag(PlatformTag)) return t;
            }
            return null;
        }
    }
}
