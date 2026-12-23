using System;
using System.Collections;
using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal static class ViewCapture
    {
        public const float WatchSeconds = 3f;
        private const int FrameBytes = 1050, HeaderBytes = 32, PartBytes = 36, PropBytes = 11;

        private static readonly Dictionary<byte, float> _watchers = new Dictionary<byte, float>();
        private static readonly List<byte> _expired = new List<byte>();
        private static readonly List<Renderer> _renderers = new List<Renderer>();
        private static readonly List<ViewPart> _parts = new List<ViewPart>();
        private static readonly List<ViewProp> _allProps = new List<ViewProp>();
        private static readonly ViewProp[] _props = new ViewProp[ViewFrame.MaxProps];
        private static readonly Dictionary<Renderer, ushort> _paths = new Dictionary<Renderer, ushort>();
        private static MaterialPropertyBlock _block;
        private static Coroutine _loop;
        private static float _nextSend;
        private static int _cursor;
        private static bool _warned;

        public static void OnWatch(ViewWatchMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            if (!m.On) { _watchers.Remove(ctx.Sender); return; }
            _watchers[ctx.Sender] = Time.unscaledTime + WatchSeconds;
            if (_loop == null && Plugin.Instance != null) _loop = Plugin.Instance.StartCoroutine(Loop());
        }

        public static void Reset()
        {
            _watchers.Clear();
            _paths.Clear();
        }

        private static IEnumerator Loop()
        {
            var wait = new WaitForEndOfFrame();
            while (_watchers.Count > 0)
            {
                yield return wait;
                try { Tick(); }
                catch (Exception e)
                {
                    if (!_warned) CtLog.Error("[Players] view capture", e);
                    _warned = true;
                }
            }
            _loop = null;
        }

        private static void Tick()
        {
            float now = Time.unscaledTime;
            _expired.Clear();
            foreach (var w in _watchers) if (now > w.Value) _expired.Add(w.Key);
            foreach (byte peer in _expired) _watchers.Remove(peer);
            var p = ENT_Player.playerObject;
            if (_watchers.Count == 0 || !Net.Active || p == null || p.cam == null || Spectator.IsOutOfPlay(p) || now < _nextSend) return;
            _nextSend = Mathf.Max(_nextSend + LocalPlayerSync.SendInterval, now - LocalPlayerSync.SendInterval);

            var msg = new ViewFrameMsg { Frame = Capture(p), Props = _props };
            int room = (FrameBytes - HeaderBytes - _parts.Count * PartBytes) / PropBytes;
            msg.PropCount = Mathf.Clamp(room, 0, Mathf.Min(_allProps.Count, ViewFrame.MaxProps));
            for (int i = 0; i < msg.PropCount; i++) _props[i] = _allProps[(_cursor + i) % _allProps.Count];
            _cursor = _allProps.Count > 0 ? (_cursor + msg.PropCount) % _allProps.Count : 0;
            foreach (byte peer in _watchers.Keys) Net.Send(in msg, Target.ToPeer(peer), Delivery.Unreliable);
        }

        private static ViewFrame Capture(ENT_Player p)
        {
            _parts.Clear();
            _allProps.Clear();
            if (_paths.Count > 512) _paths.Clear();
            for (int i = 0; p.hands != null && i < p.hands.Length && i < 2; i++)
            {
                var hand = p.hands[i];
                if (hand == null) continue;
                var item = hand.GetHandItem();
                var itemRoot = item != null ? item.transform : null;
                Collect(p, i, false, hand.handModel, itemRoot);
                Collect(p, i, true, itemRoot, null);
            }
            var cam = p.cam.transform;
            ushort level = LevelSpace.Locate(p.transform.position);
            return new ViewFrame
            {
                Level = level,
                Pos = LevelSpace.ToLocal(level, cam.position),
                Rot = cam.rotation,
                Fov = p.cam.fieldOfView,
                OverlayFov = p.overlayCam != null ? p.overlayCam.fieldOfView : p.cam.fieldOfView,
                Parts = _parts.ToArray(),
            };
        }

        private static void Collect(ENT_Player p, int hand, bool item, Transform root, Transform except)
        {
            if (root == null) return;
            root.GetComponentsInChildren(false, _renderers);
            foreach (var r in _renderers)
            {
                if (_parts.Count >= ViewFrame.MaxParts) return;
                if (r == null || !r.enabled || r.forceRenderingOff || except != null && r.transform.IsChildOf(except)) continue;
                var sr = r as SpriteRenderer;
                if (sr == null && !(r is MeshRenderer) && !(r is SkinnedMeshRenderer)) continue;
                if (sr != null && (sr.sprite == null || sr.color.a <= 0.002f)) continue;
                bool overlay = Overlay(p, r.gameObject.layer);
                var cam = overlay ? p.overlayCam.transform : p.cam.transform;
                if (!Decompose(cam, r.transform, out var pos, out var rot, out var scale)) continue;
                if (!_paths.TryGetValue(r, out ushort path)) _paths[r] = path = ViewIdentity.PathOf(r.transform, root);
                var part = new ViewPart
                {
                    Hand = (byte)hand, Item = item, Path = path, Layer = (byte)r.gameObject.layer, Overlay = overlay,
                    Pos = pos, Rot = rot, Scale = scale,
                };
                if (sr != null)
                {
                    part.Sprite = ViewIdentity.SpriteKey(sr.sprite);
                    part.Order = sr.sortingOrder;
                    part.FlipX = sr.flipX;
                    part.FlipY = sr.flipY;
                    part.Color = sr.color;
                }
                CollectProps(r, (byte)_parts.Count);
                _parts.Add(part);
            }
        }

        private static bool Overlay(ENT_Player p, int layer)
        {
            var over = p.overlayCam;
            return over != null && over.isActiveAndEnabled && (over.cullingMask & 1 << layer) != 0 && (p.cam.cullingMask & 1 << layer) == 0;
        }

        private static bool Decompose(Transform cam, Transform t, out Vector3 pos, out Quaternion rot, out Vector3 scale)
        {
            var world = t.localToWorldMatrix;
            var inv = Quaternion.Inverse(cam.rotation);
            pos = inv * (t.position - cam.position);
            Vector3 x = inv * (Vector3)world.GetColumn(0), y = inv * (Vector3)world.GetColumn(1), z = inv * (Vector3)world.GetColumn(2);
            scale = new Vector3(x.magnitude, y.magnitude, z.magnitude);
            rot = Quaternion.identity;
            if (scale.x < 1e-5f || scale.y < 1e-5f) return false;
            if (scale.z < 1e-5f) z = Vector3.Cross(x, y);
            rot = Quaternion.LookRotation(z, y);
            if (Vector3.Dot(rot * Vector3.right, x) < 0f) scale.x = -scale.x;
            return true;
        }

        private static void CollectProps(Renderer r, byte part)
        {
            var mat = r.sharedMaterial;
            if (mat == null) return;
            bool own = mat.name.EndsWith("(Instance)", StringComparison.Ordinal);
            bool block = r.HasPropertyBlock();
            if (!own && !block) return;
            if (_block == null) _block = new MaterialPropertyBlock();
            if (block) r.GetPropertyBlock(_block);
            foreach (var prop in ViewIdentity.Properties(mat.shader))
            {
                bool inBlock = block && (prop.IsColor ? _block.HasColor(prop.Id) : _block.HasFloat(prop.Id));
                if (!inBlock && !own) continue;
                var v = new ViewProp { Part = part, Name = prop.Name, IsColor = prop.IsColor };
                if (prop.IsColor) v.Value = inBlock ? _block.GetColor(prop.Id) : mat.GetColor(prop.Id);
                else v.Value.x = inBlock ? _block.GetFloat(prop.Id) : mat.GetFloat(prop.Id);
                _allProps.Add(v);
            }
        }
    }
}
