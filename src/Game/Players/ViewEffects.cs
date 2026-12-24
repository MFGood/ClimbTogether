using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal static class ViewEffectCapture
    {
        private const float KeepSeconds = 1f;

        private sealed class State
        {
            public ParticleSystem System;
            public byte Source, Plays;
            public ushort Path, Emitted;
            public bool Emitting;
            public int Count;
            public float Time, ActiveUntil;
        }

        private static readonly Dictionary<ParticleSystem, State> _states = new Dictionary<ParticleSystem, State>();
        private static readonly List<ParticleSystem> _scan = new List<ParticleSystem>(), _gone = new List<ParticleSystem>();
        private static readonly List<ViewEffect> _out = new List<ViewEffect>();
        private static readonly byte[] Sources = { 0, 1, ViewRoots.Item, ViewRoots.Item + 1, ViewRoots.Effects };

        public static void Reset() => _states.Clear();

        public static void Sample(ENT_Player p)
        {
            _gone.Clear();
            foreach (var key in _states.Keys) if (key == null) _gone.Add(key);
            foreach (var key in _gone) _states.Remove(key);
            foreach (var s in _states.Values) if (!s.System.gameObject.activeInHierarchy) { s.Emitting = false; s.Count = 0; }
            foreach (byte source in Sources)
            {
                var root = ViewRoots.Live(p, source);
                if (root == null) continue;
                var except = ViewRoots.Except(p, source);
                root.GetComponentsInChildren(false, _scan);
                foreach (var ps in _scan) if (except == null || !ps.transform.IsChildOf(except)) Step(ps, source, root);
            }
        }

        private static void Step(ParticleSystem ps, byte source, Transform root)
        {
            if (!_states.TryGetValue(ps, out var s))
                _states[ps] = s = new State { System = ps, Source = source, Path = ViewIdentity.PathOf(ps.transform, root) };
            bool emitting = ps.isEmitting;
            int count = ps.particleCount;
            float time = ps.time;
            bool restarted = emitting && (!s.Emitting || !ps.main.loop && time < s.Time - 1e-4f);
            if (restarted) s.Plays++;
            else if (!emitting && !s.Emitting && count > s.Count) s.Emitted = (ushort)(s.Emitted + Mathf.Min(count - s.Count, 200));
            s.Emitting = emitting;
            s.Count = count;
            s.Time = time;
            if (emitting || count > 0) s.ActiveUntil = Time.unscaledTime + KeepSeconds;
        }

        public static void Send()
        {
            var p = ENT_Player.playerObject;
            if (p == null) return;
            _out.Clear();
            foreach (var s in _states.Values)
            {
                if (_out.Count >= ViewEffectsMsg.Max) break;
                if (s.System == null || Time.unscaledTime > s.ActiveUntil) continue;
                byte cam = ViewRoots.CamFor(p, s.System.gameObject.layer);
                if (!ViewRoots.Decompose(ViewRoots.Cam(p, cam).transform, s.System.transform, out var pos, out var rot, out var scale)) continue;
                _out.Add(new ViewEffect
                {
                    Source = s.Source, Cam = cam, Layer = (byte)s.System.gameObject.layer, Path = s.Path, Plays = s.Plays, Emitted = s.Emitted,
                    Emitting = s.Emitting && s.System.gameObject.activeInHierarchy, Pos = pos, Rot = rot, Scale = scale,
                });
            }
            if (_out.Count > 0) ViewCapture.Send(new ViewEffectsMsg { Effects = _out.ToArray() }, Delivery.Unreliable);
        }
    }

    internal static class ViewEffectGhost
    {
        private const float StopAfter = 0.5f, DropAfter = 12f;

        private sealed class Ghost
        {
            public ParticleSystem System;
            public byte Plays;
            public ushort Emitted;
            public bool Emitting;
            public float SeenAt;
        }

        private static readonly SnapshotBuffer<ViewEffectsMsg> _buffer = new SnapshotBuffer<ViewEffectsMsg>((in ViewEffectsMsg a, in ViewEffectsMsg b, float t) => t < 1f ? a : b);
        private static readonly Dictionary<int, Ghost> _ghosts = new Dictionary<int, Ghost>();
        private static readonly List<int> _drop = new List<int>();
        private static double _last;

        public static void OnEffects(ViewEffectsMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || ctx.Sender != ViewGhost.Source) return;
            if (ctx.SentTime - _last > 0.5) _buffer.Clear();
            if (ctx.SentTime > _last) _last = ctx.SentTime;
            _buffer.Push(ctx.SentTime, in m);
        }

        public static void Clear()
        {
            _buffer.Clear();
            _last = 0;
            foreach (var g in _ghosts.Values) if (g.System != null) Object.Destroy(g.System.gameObject);
            _ghosts.Clear();
        }

        public static void SetVisible(bool on)
        {
            foreach (var g in _ghosts.Values) if (g.System != null) g.System.gameObject.SetActive(on);
        }

        public static void Apply(ENT_Player p)
        {
            float now = Time.unscaledTime;
            if (Net.Time - _last < 1.0 && _buffer.SampleNow(out var frame) && frame.Effects != null)
                foreach (var e in frame.Effects) Step(p, in e, now);
            _drop.Clear();
            foreach (var kv in _ghosts)
            {
                var g = kv.Value;
                if (g.System == null || now - g.SeenAt > DropAfter) { _drop.Add(kv.Key); continue; }
                if (g.Emitting && now - g.SeenAt > StopAfter) { g.Emitting = false; g.System.Stop(false, ParticleSystemStopBehavior.StopEmitting); }
            }
            foreach (int key in _drop)
            {
                if (_ghosts[key].System != null) Object.Destroy(_ghosts[key].System.gameObject);
                _ghosts.Remove(key);
            }
        }

        private static void Step(ENT_Player p, in ViewEffect e, float now)
        {
            if (!_ghosts.TryGetValue(e.Key, out var g) || g.System == null)
            {
                var system = Create(p, in e);
                if (system == null) return;
                _ghosts[e.Key] = g = new Ghost { System = system, Plays = (byte)(e.Emitting ? e.Plays - 1 : e.Plays), Emitted = e.Emitted };
            }
            g.SeenAt = now;
            var t = g.System.transform;
            t.SetParent(ViewGhost.RootFor(p, e.Cam), false);
            g.System.gameObject.layer = e.Layer;
            t.localPosition = e.Pos;
            t.localRotation = e.Rot;
            t.localScale = e.Scale;
            if (e.Plays != g.Plays)
            {
                g.Plays = e.Plays;
                g.System.Stop(false, ParticleSystemStopBehavior.StopEmitting);
                g.System.time = 0f;
                g.System.Play(false);
                g.Emitting = true;
            }
            if (g.Emitting && !e.Emitting)
            {
                g.Emitting = false;
                if (g.System.main.loop) g.System.Stop(false, ParticleSystemStopBehavior.StopEmitting);
            }
            int burst = (ushort)(e.Emitted - g.Emitted);
            g.Emitted = e.Emitted;
            if (burst > 0 && burst < 1000) g.System.Emit(burst);
        }

        private static ParticleSystem Create(ENT_Player p, in ViewEffect e)
        {
            var source = ViewGhost.FindEffect(p, e.Source, e.Path);
            if (source == null) return null;
            var holder = new GameObject("CT_View_Holder");
            holder.SetActive(false);
            var go = Object.Instantiate(source.gameObject, holder.transform, false);
            go.name = "CT_View_FX_" + source.name;
            for (int i = go.transform.childCount - 1; i >= 0; i--) Object.DestroyImmediate(go.transform.GetChild(i).gameObject);
            for (int pass = 0; pass < 3; pass++)
                foreach (var c in go.GetComponents<Component>())
                    if (c != null && !(c is Transform) && !(c is ParticleSystem) && !(c is ParticleSystemRenderer)) Object.DestroyImmediate(c);
            var system = go.GetComponent<ParticleSystem>();
            if (system != null)
            {
                var main = system.main;
                main.playOnAwake = false;
                main.stopAction = ParticleSystemStopAction.None;
                main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
                if (main.simulationSpace == ParticleSystemSimulationSpace.Custom) main.simulationSpace = ParticleSystemSimulationSpace.World;
                if (go.TryGetComponent<ParticleSystemRenderer>(out var renderer)) renderer.forceRenderingOff = false;
                go.transform.SetParent(ViewGhost.RootFor(p, e.Cam), false);
                go.SetActive(true);
            }
            Object.Destroy(holder);
            return system;
        }
    }
}
