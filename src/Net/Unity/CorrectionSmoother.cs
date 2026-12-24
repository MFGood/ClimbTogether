using UnityEngine;

namespace ClimbTogether.Networking
{
    public struct CorrectionSmoother
    {
        public static float TimeConstant = 0.1f;
        public static float MaxOffset = 2f;
        public const float MaxAngle = 90f;

        private Vector3 _pos;
        private Quaternion _rot;
        private bool _active;

        public Vector3 Pos => _active ? _pos : Vector3.zero;
        public Quaternion Rot => _active ? _rot : Quaternion.identity;
        public bool Active => _active;

        public void Reset() { _active = false; _pos = Vector3.zero; _rot = Quaternion.identity; }

        public void Add(Vector3 shownPos, Vector3 correctedPos) => Add(shownPos, correctedPos, Quaternion.identity, Quaternion.identity);

        public void Add(Vector3 shownPos, Vector3 correctedPos, Quaternion shownRot, Quaternion correctedRot)
        {
            if (TimeConstant <= 0f) { Reset(); return; }
            Vector3 dp = Pos + (shownPos - correctedPos);
            Quaternion dr = Rot * (shownRot * Quaternion.Inverse(correctedRot));
            if (!Finite(dp) || !Finite(dr) || dp.sqrMagnitude > MaxOffset * MaxOffset || Quaternion.Angle(Quaternion.identity, dr) > MaxAngle)
            {
                Reset();
                return;
            }
            _pos = dp; _rot = Normalize(dr); _active = true;
        }

        public void Decay(float dt)
        {
            if (!_active) return;
            if (TimeConstant <= 0f) { Reset(); return; }
            float k = Mathf.Exp(-Mathf.Max(0f, dt) / TimeConstant);
            _pos *= k;
            _rot = Quaternion.Slerp(Quaternion.identity, _rot, k);
            if (_pos.sqrMagnitude < 1e-6f && Quaternion.Angle(Quaternion.identity, _rot) < 0.05f) Reset();
        }

        private static bool Finite(Vector3 v) => !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z)
            || float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));

        private static bool Finite(Quaternion q) => !(float.IsNaN(q.x) || float.IsNaN(q.y) || float.IsNaN(q.z) || float.IsNaN(q.w));

        private static Quaternion Normalize(Quaternion q)
        {
            float m = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            return m > 1e-6f ? new Quaternion(q.x / m, q.y / m, q.z / m, q.w / m) : Quaternion.identity;
        }
    }
}
