using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal static class ViewGhost
    {
        private const float WatchInterval = 1f, HideInterval = 0.5f, SpriteRetry = 15f;
        private const double StaleSeconds = 1.0;

        private sealed class Part
        {
            public GameObject Root;
            public Renderer Renderer;
            public SpriteRenderer Sprite;
            public uint SpriteKey;
            public bool Used, Dirty = true;
            public readonly Dictionary<ushort, ViewProp> Props = new Dictionary<ushort, ViewProp>();
        }

        private static readonly SnapshotBuffer<ViewFrame> _buffer = new SnapshotBuffer<ViewFrame>(ViewFrame.Lerp);
        private static readonly Dictionary<int, Part> _parts = new Dictionary<int, Part>();
        private static readonly Dictionary<ushort, Renderer>[] _handSources = { new Dictionary<ushort, Renderer>(), new Dictionary<ushort, Renderer>() };
        private static readonly Dictionary<ushort, Renderer>[] _itemSources = { new Dictionary<ushort, Renderer>(), new Dictionary<ushort, Renderer>() };
        private static readonly string[] _itemPrefab = { "", "" };
        private static readonly Dictionary<uint, Sprite> _sprites = new Dictionary<uint, Sprite>();
        private static readonly Dictionary<uint, float> _missing = new Dictionary<uint, float>();
        private static readonly List<Renderer> _hidden = new List<Renderer>();
        private static MaterialPropertyBlock _block;

        private static byte _peer = NetConst.InvalidPeer;
        private static double _lastFrame;
        private static float _nextWatch, _nextHide;
        private static bool _showing, _overlayWas;
        private static float _fov, _overlayFov;
        private static ENT_Player _player;
        private static Transform _mainRoot, _overlayRoot;

        public static bool Showing => _showing;

        public static void SetSource(byte peer)
        {
            if (peer != _peer)
            {
                if (_peer != NetConst.InvalidPeer && Net.GetPeer(_peer) != null) Net.Send(new ViewWatchMsg { On = false }, Target.ToPeer(_peer));
                Hide();
                Clear();
                _peer = peer;
                _nextWatch = 0f;
            }
            if (_peer == NetConst.InvalidPeer || Time.unscaledTime < _nextWatch) return;
            _nextWatch = Time.unscaledTime + WatchInterval;
            Net.Send(new ViewWatchMsg { On = true }, Target.ToPeer(_peer));
        }

        private static void Clear()
        {
            _buffer.Clear();
            _lastFrame = 0;
            foreach (var part in _parts.Values) if (part.Root != null) Object.Destroy(part.Root);
            _parts.Clear();
            for (int i = 0; i < 2; i++) { _handSources[i].Clear(); _itemSources[i].Clear(); _itemPrefab[i] = ""; }
            _missing.Clear();
            if (_mainRoot != null) Object.Destroy(_mainRoot.gameObject);
            if (_overlayRoot != null) Object.Destroy(_overlayRoot.gameObject);
            _mainRoot = _overlayRoot = null;
        }

        public static void OnSceneChanged()
        {
            SetSource(NetConst.InvalidPeer);
            _sprites.Clear();
            ViewIdentity.Forget();
            ViewCapture.Reset();
        }

        public static void OnFrame(ViewFrameMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || ctx.Sender != _peer) return;
            _buffer.Push(ctx.SentTime, in m.Frame);
            if (ctx.SentTime > _lastFrame) _lastFrame = ctx.SentTime;
            for (int i = 0; i < m.PropCount; i++)
            {
                var prop = m.Props[i];
                if (prop.Part >= m.Frame.Parts.Length) continue;
                int key = m.Frame.Parts[prop.Part].Key;
                if (!_parts.TryGetValue(key, out var part)) continue;
                if (part.Props.TryGetValue(prop.Name, out var old) && old.IsColor == prop.IsColor && old.Value == prop.Value) continue;
                part.Props[prop.Name] = prop;
                part.Dirty = true;
            }
        }

        public static bool Apply(ENT_Player p, Transform cam, RemotePlayer target)
        {
            if (p == null || p.cam == null || cam == null || target == null || target.Peer != _peer
                || Net.Time - _lastFrame > StaleSeconds || !_buffer.SampleNow(out var frame)
                || !LevelSpace.TryToWorld(frame.Level, frame.Pos, out var eye)) { Hide(); return false; }

            if (!_showing) Show(p);
            cam.SetPositionAndRotation(eye, frame.Rot);
            p.cam.fieldOfView = Mathf.Clamp(frame.Fov, 10f, 170f);
            var over = p.overlayCam;
            if (over != null)
            {
                over.enabled = true;
                over.fieldOfView = Mathf.Clamp(frame.OverlayFov, 10f, 170f);
            }
            if (Time.unscaledTime >= _nextHide) { _nextHide = Time.unscaledTime + HideInterval; HideOwn(p); }

            _mainRoot = Root(_mainRoot, "CT_View_Main", cam);
            _overlayRoot = Root(_overlayRoot, "CT_View_Overlay", over != null ? over.transform : cam);
            for (int i = 0; i < 2; i++) SyncItemSource(i, target.Held[i].Prefab ?? "");

            foreach (var part in _parts.Values) part.Used = false;
            foreach (var part in frame.Parts) Place(p, in part);
            foreach (var part in _parts.Values)
                if (part.Root != null && part.Root.activeSelf != part.Used) part.Root.SetActive(part.Used);
            return true;
        }

        private static void Show(ENT_Player p)
        {
            _showing = true;
            _player = p;
            _fov = p.cam.fieldOfView;
            if (p.overlayCam != null) { _overlayWas = p.overlayCam.enabled; _overlayFov = p.overlayCam.fieldOfView; }
            _nextHide = 0f;
            for (int i = 0; p.hands != null && i < p.hands.Length && i < 2; i++)
            {
                var hand = p.hands[i];
                if (hand != null && _handSources[i].Count == 0) AddSources(_handSources[i], hand.handModel);
            }
            CtLog.Info($"[Players] first person view: hand sources {_handSources[0].Count}/{_handSources[1].Count}");
        }

        private static void Hide()
        {
            if (!_showing) return;
            _showing = false;
            foreach (var r in _hidden) if (r != null) r.forceRenderingOff = false;
            _hidden.Clear();
            if (_player != null)
            {
                if (_player.cam != null) _player.cam.fieldOfView = _fov;
                if (_player.overlayCam != null) { _player.overlayCam.enabled = _overlayWas; _player.overlayCam.fieldOfView = _overlayFov; }
            }
            _player = null;
            foreach (var part in _parts.Values) if (part.Root != null) part.Root.SetActive(false);
        }

        private static void HideOwn(ENT_Player p)
        {
            for (int i = 0; p.hands != null && i < p.hands.Length; i++)
            {
                var model = p.hands[i]?.handModel;
                if (model != null) foreach (var r in model.GetComponentsInChildren<Renderer>(true)) HideOwn(r);
            }
            if (p.overlayCam == null) return;
            int overlayOnly = p.overlayCam.cullingMask & ~p.cam.cullingMask;
            foreach (var r in p.GetComponentsInChildren<Renderer>(true))
                if ((overlayOnly & 1 << r.gameObject.layer) != 0) HideOwn(r);
        }

        private static void HideOwn(Renderer r)
        {
            if (r.forceRenderingOff) return;
            r.forceRenderingOff = true;
            _hidden.Add(r);
        }

        private static Transform Root(Transform root, string name, Transform cam)
        {
            if (root == null) root = new GameObject(name).transform;
            root.SetPositionAndRotation(cam.position, cam.rotation);
            return root;
        }

        private static void AddSources(Dictionary<ushort, Renderer> into, Transform root)
        {
            into.Clear();
            if (root == null) return;
            foreach (var r in root.GetComponentsInChildren<Renderer>(true)) into[ViewIdentity.PathOf(r.transform, root)] = r;
        }

        private static void SyncItemSource(int hand, string prefab)
        {
            if (_itemPrefab[hand] == prefab) return;
            _itemPrefab[hand] = prefab;
            Transform root = null;
            if (prefab.Length > 0)
            {
                try
                {
                    var asset = CL_AssetManager.GetItemObjectPrefab(prefab)?.itemData?.handItemAsset;
                    if (asset != null) root = asset.transform;
                }
                catch (System.Exception e) { CtLog.Debug("[Players] first person item " + prefab + ": " + e.Message); }
            }
            AddSources(_itemSources[hand], root);
            var gone = new List<int>();
            foreach (var kv in _parts) if ((kv.Key >> 16 & 1) == hand && (kv.Key >> 17 & 1) == 1) gone.Add(kv.Key);
            foreach (int key in gone)
            {
                if (_parts[key].Root != null) Object.Destroy(_parts[key].Root);
                _parts.Remove(key);
            }
        }

        private static void Place(ENT_Player p, in ViewPart s)
        {
            if (!_parts.TryGetValue(s.Key, out var part) || part.Root == null)
            {
                part = Create(in s);
                if (part == null) return;
                _parts[s.Key] = part;
            }
            if (part.Sprite != null)
            {
                if (part.SpriteKey != s.Sprite)
                {
                    var sprite = FindSprite(s.Sprite);
                    if (sprite != null) { part.Sprite.sprite = sprite; part.SpriteKey = s.Sprite; }
                }
                part.Sprite.color = s.Color;
                part.Sprite.flipX = s.FlipX;
                part.Sprite.flipY = s.FlipY;
                part.Sprite.sortingOrder = s.Order;
            }
            part.Used = true;
            var t = part.Root.transform;
            var parent = s.Overlay && p.overlayCam != null ? _overlayRoot : _mainRoot;
            if (t.parent != parent) t.SetParent(parent, false);
            part.Root.layer = s.Layer;
            t.localPosition = s.Pos;
            t.localRotation = s.Rot;
            t.localScale = s.Scale;
            if (part.Dirty) Paint(part);
        }

        private static Part Create(in ViewPart s)
        {
            (s.Item ? _itemSources : _handSources)[s.Hand].TryGetValue(s.Path, out var source);
            if (source == null && s.Sprite != 0)
                foreach (var r in _handSources[s.Hand].Values) if (r is SpriteRenderer) { source = r; break; }
            if (source == null) return null;
            var go = new GameObject("CT_View_" + source.name);
            go.transform.SetParent(_mainRoot, false);
            var part = new Part { Root = go };
            if (s.Sprite != 0)
            {
                part.Sprite = go.AddComponent<SpriteRenderer>();
                part.Renderer = part.Sprite;
                if (source is SpriteRenderer from)
                {
                    part.Sprite.sprite = from.sprite;
                    part.Sprite.maskInteraction = from.maskInteraction;
                    part.Sprite.drawMode = from.drawMode;
                    if (from.drawMode != SpriteDrawMode.Simple) part.Sprite.size = from.size;
                }
            }
            else
            {
                Mesh mesh = null;
                if (source is SkinnedMeshRenderer skinned) mesh = skinned.sharedMesh;
                else if (source.TryGetComponent<MeshFilter>(out var filter)) mesh = filter.sharedMesh;
                if (mesh == null) { Object.Destroy(go); return null; }
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                part.Renderer = go.AddComponent<MeshRenderer>();
                part.Renderer.sortingOrder = source.sortingOrder;
            }
            part.Renderer.sharedMaterials = source.sharedMaterials;
            part.Renderer.sortingLayerID = source.sortingLayerID;
            part.Renderer.shadowCastingMode = source.shadowCastingMode;
            part.Renderer.receiveShadows = source.receiveShadows;
            return part;
        }

        private static void Paint(Part part)
        {
            part.Dirty = false;
            var mat = part.Renderer.sharedMaterial;
            if (mat == null || part.Props.Count == 0) return;
            if (_block == null) _block = new MaterialPropertyBlock();
            part.Renderer.GetPropertyBlock(_block);
            foreach (var prop in ViewIdentity.Properties(mat.shader))
            {
                if (!part.Props.TryGetValue(prop.Name, out var v) || v.IsColor != prop.IsColor) continue;
                if (prop.IsColor) _block.SetColor(prop.Id, v.Value);
                else _block.SetFloat(prop.Id, v.Value.x);
            }
            part.Renderer.SetPropertyBlock(_block);
        }

        private static Sprite FindSprite(uint key)
        {
            if (_sprites.TryGetValue(key, out var sprite) && sprite != null) return sprite;
            if (_missing.TryGetValue(key, out float retry) && Time.unscaledTime < retry) return null;
            _sprites.Clear();
            foreach (var s in Resources.FindObjectsOfTypeAll<Sprite>()) if (s != null) _sprites[ViewIdentity.SpriteKey(s)] = s;
            if (_sprites.TryGetValue(key, out sprite)) return sprite;
            _missing[key] = Time.unscaledTime + SpriteRetry;
            CtLog.Debug($"[Players] first person view: sprite {key:X8} is not loaded here");
            return null;
        }
    }
}
