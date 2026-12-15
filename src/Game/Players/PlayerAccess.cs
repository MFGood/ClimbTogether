using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal static class PlayerAccess
    {
        private static readonly AccessTools.FieldRef<ENT_Player, float> _camY = GameReflection.Ref<ENT_Player, float>("camY");
        private static readonly AccessTools.FieldRef<ENT_Player, Vector3> _vel = GameReflection.Ref<ENT_Player, Vector3>("vel");
        private static readonly AccessTools.FieldRef<ENT_Player, Vector3> _moveAxis = GameReflection.Ref<ENT_Player, Vector3>("moveAxis");

        public static bool EntityGrappled(GameEntity e) => GameFields.EntityGrappled != null && e != null && GameFields.EntityGrappled(e);

        private static readonly FieldInfo _gmDead = AccessTools.Field(typeof(CL_GameManager), "dead");
        private static readonly MethodInfo _endGameSequence = AccessTools.Method(typeof(CL_GameManager), "EndGameSequence", new[] { typeof(bool) });

        private static bool _warned;

        public static float CamY(ENT_Player p) => _camY != null && p != null ? _camY(p) : 0f;
        public static void SetCamY(ENT_Player p, float v) { if (_camY != null && p != null) _camY(p) = v; }

        public static Vector3 Velocity(ENT_Player p)
        {
            if (p == null) return Vector3.zero;
            if (_vel != null) return _vel(p);
            return p.cCon != null ? p.cCon.velocity : Vector3.zero;
        }

        public static Vector2 LocalMove(ENT_Player p)
        {
            if (p == null || _moveAxis == null) return Vector2.zero;
            Vector3 l = p.transform.InverseTransformDirection(_moveAxis(p));
            return Vector2.ClampMagnitude(new Vector2(l.x, l.z), 1f);
        }

        public static bool GameManagerDead
        {
            get { try { return _gmDead != null && (bool)_gmDead.GetValue(null); } catch { return false; } }
            set { try { _gmDead?.SetValue(null, value); } catch (Exception e) { WarnOnce("CL_GameManager.dead", e); } }
        }

        public static bool StartEndGameSequence(CL_GameManager gm, bool win)
        {
            if (gm == null || _endGameSequence == null) return false;
            try
            {
                var routine = _endGameSequence.Invoke(gm, new object[] { win }) as IEnumerator;
                if (routine == null) return false;
                gm.StartCoroutine(routine);
                return true;
            }
            catch (Exception e) { WarnOnce("EndGameSequence", e); return false; }
        }

        private static void WarnOnce(string what, Exception e)
        {
            if (_warned) return;
            _warned = true;
            CtLog.Warn($"[Players] game access '{what}' failed: {e.Message}");
        }
    }
}
