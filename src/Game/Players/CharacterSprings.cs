using System.Collections.Generic;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal sealed class CharacterSprings
    {
        private const int MaxChain = 32;
        private const float MaxStep = 0.1f;
        private const float SubStep = 1f / 60f;
        private const int MaxSubSteps = 6;
        private const float TeleportDistance = 2f;

        private sealed class Chain
        {
            public Transform[] Bones;
            public Quaternion[] Rest;
            public Transform Follow;
            public Quaternion FollowRest;
            public Vector3[] Pos, Prev, Anim, LastAnim;
            public float Stiffness, Drag, Gravity, Radius, AngleLimit;
            public bool Live;
        }

        private sealed class Collider
        {
            public Transform A, B;
            public float Radius;
        }

        private readonly Transform _root;
        private readonly List<Chain> _chains = new List<Chain>();
        private readonly List<Collider> _colliders = new List<Collider>();
        private Vector3 _lastRoot;
        private bool _hasRoot;

        public int ChainCount => _chains.Count;
        public int ColliderCount => _colliders.Count;

        private CharacterSprings(Transform root) { _root = root; }

        public static CharacterSprings Build(string id, CharacterManifest m, Dictionary<string, Transform> byName, Transform root)
        {
            if (m?.springs == null || m.springs.Length == 0) return null;
            var s = new CharacterSprings(root);
            foreach (var cfg in m.springs)
            {
                if (cfg?.bones == null) continue;
                foreach (var name in cfg.bones)
                {
                    if (string.IsNullOrEmpty(name) || !byName.TryGetValue(name, out var start)) { CtLog.Warn($"[Characters] {id}: spring bone {name} not found"); continue; }
                    var bones = new List<Transform>();
                    for (var t = start; t != null && bones.Count < MaxChain; t = t.childCount > 0 ? t.GetChild(0) : null) bones.Add(t);
                    while (bones.Count > 2)
                    {
                        float total = 0f;
                        for (int i = 1; i < bones.Count - 1; i++) total += (bones[i].position - bones[i - 1].position).magnitude;
                        float last = (bones[bones.Count - 1].position - bones[bones.Count - 2].position).magnitude;
                        if (last >= 0.25f * total / (bones.Count - 2)) break;
                        bones.RemoveAt(bones.Count - 1);
                    }
                    if (bones.Count < 2) continue;
                    int n = bones.Count;
                    var chain = new Chain
                    {
                        Bones = bones.ToArray(),
                        Rest = new Quaternion[n],
                        Pos = new Vector3[n],
                        Prev = new Vector3[n],
                        Anim = new Vector3[n],
                        LastAnim = new Vector3[n],
                        Stiffness = Mathf.Clamp01(cfg.stiffness),
                        Drag = Mathf.Clamp01(cfg.drag),
                        Gravity = cfg.gravity,
                        Radius = Mathf.Max(0f, cfg.radius),
                        AngleLimit = Mathf.Clamp(cfg.angleLimit, 0f, 180f),
                    };
                    for (int i = 0; i < n; i++) chain.Rest[i] = chain.Bones[i].localRotation;
                    if (!string.IsNullOrEmpty(cfg.follow))
                    {
                        if (string.Equals(cfg.follow, "root", System.StringComparison.OrdinalIgnoreCase))
                        {
                            chain.Follow = root;
                            chain.FollowRest = Quaternion.Inverse(root.rotation) * chain.Bones[0].rotation;
                        }
                        else if (byName.TryGetValue(cfg.follow, out var follow))
                        {
                            chain.Follow = follow;
                            chain.FollowRest = Quaternion.Inverse(follow.rotation) * chain.Bones[0].rotation;
                        }
                        else CtLog.Warn($"[Characters] {id}: spring follow bone {cfg.follow} not found");
                    }
                    s._chains.Add(chain);
                }
            }
            if (m.springColliders != null)
                foreach (var c in m.springColliders)
                {
                    if (c == null || string.IsNullOrEmpty(c.bone) || !byName.TryGetValue(c.bone, out var a)) { CtLog.Warn($"[Characters] {id}: spring collider {c?.bone} not found"); continue; }
                    Transform b = null;
                    if (!string.IsNullOrEmpty(c.tail) && !byName.TryGetValue(c.tail, out b)) CtLog.Warn($"[Characters] {id}: spring collider tail {c.tail} not found");
                    s._colliders.Add(new Collider { A = a, B = b, Radius = Mathf.Max(0f, c.radius) });
                }
            return s._chains.Count > 0 ? s : null;
        }

        public void Reset()
        {
            foreach (var c in _chains) c.Live = false;
            _hasRoot = false;
        }

        public void Tick(float dt)
        {
            if (_root == null) return;
            dt = Mathf.Clamp(dt, 1e-4f, MaxStep);
            float scale = Mathf.Abs(_root.lossyScale.x);
            Vector3 rootPos = _root.position;
            if (_hasRoot && (rootPos - _lastRoot).sqrMagnitude > TeleportDistance * TeleportDistance) Reset();
            _lastRoot = rootPos;
            _hasRoot = true;
            int steps = Mathf.Clamp(Mathf.CeilToInt(dt / SubStep - 0.01f), 1, MaxSubSteps);
            float h = dt / steps;
            float frames = h * 60f;
            foreach (var c in _chains)
            {
                int n = c.Bones.Length;
                for (int i = 0; i < n; i++) c.Bones[i].localRotation = c.Rest[i];
                if (c.Follow != null) c.Bones[0].rotation = c.Follow.rotation * c.FollowRest;
                for (int i = 0; i < n; i++) c.Anim[i] = c.Bones[i].position;
                if (!c.Live)
                {
                    for (int i = 0; i < n; i++) c.Pos[i] = c.Prev[i] = c.LastAnim[i] = c.Anim[i];
                    c.Live = true;
                    continue;
                }
                float keep = Mathf.Pow(1f - c.Drag, frames);
                float pull = 1f - Mathf.Pow(1f - c.Stiffness, frames);
                Vector3 fall = Vector3.down * (9.81f * c.Gravity * h * h);
                float radius = c.Radius * scale;
                float floor = rootPos.y + radius;
                for (int step = 1; step <= steps; step++)
                {
                    float f = (float)step / steps;
                    c.Pos[0] = c.Prev[0] = Vector3.Lerp(c.LastAnim[0], c.Anim[0], f);
                    Vector3 restPrev = Vector3.zero;
                    for (int i = 1; i < n; i++)
                    {
                        Vector3 anchor = Vector3.Lerp(c.LastAnim[i], c.Anim[i], f);
                        Vector3 rest = anchor - Vector3.Lerp(c.LastAnim[i - 1], c.Anim[i - 1], f);
                        Vector3 carry = (c.Anim[i] - c.LastAnim[i]) / steps;
                        Vector3 v = c.Pos[i] - c.Prev[i];
                        v = carry + (v - carry) * keep;
                        c.Prev[i] = c.Pos[i];
                        Vector3 p = c.Pos[i] + v + fall;
                        p += (anchor - p) * pull;
                        float len = rest.magnitude;
                        p = Keep(c.Pos[i - 1], p, len, rest);
                        if (c.AngleLimit > 0f)
                        {
                            Vector3 expected = i == 1 ? rest : Quaternion.FromToRotation(restPrev, c.Pos[i - 1] - c.Pos[i - 2]) * rest;
                            Vector3 d = p - c.Pos[i - 1];
                            if (Vector3.Angle(expected, d) > c.AngleLimit)
                                p = c.Pos[i - 1] + Vector3.RotateTowards(expected, d, c.AngleLimit * Mathf.Deg2Rad, 0f).normalized * len;
                        }
                        foreach (var col in _colliders) p = PushOut(col, p, radius, scale);
                        if (p.y < floor) p.y = floor;
                        c.Pos[i] = Keep(c.Pos[i - 1], p, len, rest);
                        restPrev = rest;
                    }
                }
                for (int i = 0; i < n; i++) c.LastAnim[i] = c.Anim[i];
                for (int i = 0; i < n - 1; i++)
                {
                    Vector3 from = c.Bones[i + 1].position - c.Bones[i].position;
                    Vector3 to = c.Pos[i + 1] - c.Bones[i].position;
                    if (from.sqrMagnitude < 1e-10f || to.sqrMagnitude < 1e-10f) continue;
                    c.Bones[i].rotation = Quaternion.FromToRotation(from, to) * c.Bones[i].rotation;
                }
            }
        }

        private static Vector3 Keep(Vector3 parent, Vector3 p, float len, Vector3 fallback)
        {
            Vector3 d = p - parent;
            if (d.sqrMagnitude < 1e-12f) d = fallback;
            return d.sqrMagnitude < 1e-12f ? p : parent + d.normalized * len;
        }

        private static Vector3 PushOut(Collider col, Vector3 p, float radius, float scale)
        {
            if (col.A == null) return p;
            Vector3 a = col.A.position;
            Vector3 center = a;
            if (col.B != null)
            {
                Vector3 ab = col.B.position - a;
                float t = ab.sqrMagnitude > 1e-10f ? Mathf.Clamp01(Vector3.Dot(p - a, ab) / ab.sqrMagnitude) : 0f;
                center = a + ab * t;
            }
            float r = col.Radius * scale + radius;
            Vector3 d = p - center;
            float dist = d.magnitude;
            return dist >= r || dist < 1e-6f ? p : center + d / dist * r;
        }
    }
}
