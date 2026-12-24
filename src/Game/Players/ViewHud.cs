using System.Collections.Generic;
using ClimbTogether.Networking;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ClimbTogether.Game.Players
{
    internal static class ViewHudCapture
    {
        private const int MaxTracked = 160;

        private static readonly List<KeyValuePair<string, Transform>> _roots = new List<KeyValuePair<string, Transform>>();
        private static readonly List<Graphic> _graphics = new List<Graphic>();
        private static readonly Dictionary<uint, HudElement> _sent = new Dictionary<uint, HudElement>();
        private static readonly Dictionary<Graphic, uint> _keys = new Dictionary<Graphic, uint>();
        private static readonly HashSet<uint> _seen = new HashSet<uint>();
        private static readonly List<HudElement> _changed = new List<HudElement>();
        private static readonly List<uint> _removed = new List<uint>();
        private static readonly Vector3[] _corners = new Vector3[4];
        private static float _aspect;
        private static bool _restart = true;

        public static void Restart() { _restart = true; _keys.Clear(); }

        public static void Tick(ENT_Player p)
        {
            _seen.Clear();
            _changed.Clear();
            _removed.Clear();
            if (_restart) _sent.Clear();
            if (_keys.Count > 1000) _keys.Clear();
            ViewRoots.Hud(p, _roots);
            for (int r = 0; r < _roots.Count; r++)
            {
                var root = _roots[r];
                root.Value.GetComponentsInChildren(true, _graphics);
                for (int i = 0; i < _graphics.Count; i++)
                {
                    var g = _graphics[i];
                    if (!g.isActiveAndEnabled) continue;
                    if (_seen.Count >= MaxTracked) break;
                    if (!_keys.TryGetValue(g, out uint key)) _keys[g] = key = ViewIdentity.PathHash(g.transform, root.Value, root.Key);
                    if (_seen.Contains(key) || !Read(g, key, out var e)) continue;
                    e.Order = (ushort)(Mathf.Min(r, 63) << 10 | Mathf.Min(i, 1023));
                    _seen.Add(key);
                    if (_sent.TryGetValue(key, out var old) && old.Same(in e)) continue;
                    _sent[key] = e;
                    _changed.Add(e);
                }
            }
            foreach (uint key in _sent.Keys) if (!_seen.Contains(key)) _removed.Add(key);
            foreach (uint key in _removed) _sent.Remove(key);
            if (!_restart && _changed.Count == 0 && _removed.Count == 0) return;
            if (_aspect < 0.1f) return;
            for (int i = 0; i == 0 || i < _changed.Count; i += ViewHudMsg.MaxElements)
            {
                var msg = new ViewHudMsg
                {
                    Reset = _restart, Aspect = _aspect, Removed = i == 0 ? _removed.ToArray() : null,
                    Elements = _changed.GetRange(i, Mathf.Min(ViewHudMsg.MaxElements, _changed.Count - i)).ToArray(),
                };
                _restart = false;
                ViewCapture.Send(in msg, Delivery.Reliable);
            }
        }

        private static bool Read(Graphic g, uint key, out HudElement e)
        {
            e = new HudElement { Key = key };
            if (g == null || !g.enabled || g.canvas == null) return false;
            var color = g.color;
            color.a *= g.canvasRenderer.GetAlpha() * g.canvasRenderer.GetInheritedAlpha();
            if (color.a <= 0.004f) return false;
            e.Color = color;
            var canvas = g.canvas.rootCanvas.transform as RectTransform;
            if (canvas == null || canvas.rect.height < 1f) return false;
            float height = canvas.rect.height;
            _aspect = canvas.rect.width / height;
            g.rectTransform.GetWorldCorners(_corners);
            for (int i = 0; i < 4; i++) _corners[i] = (canvas.InverseTransformPoint(_corners[i]) - (Vector3)canvas.rect.center) / height;
            Vector2 right = _corners[3] - _corners[0], up = _corners[1] - _corners[0];
            e.Pos = (_corners[0] + _corners[2]) * 0.5f;
            e.Angle = Mathf.Atan2(right.y, right.x) * Mathf.Rad2Deg;
            e.Size = new Vector2(right.magnitude, right.x * up.y - right.y * up.x < 0f ? -up.magnitude : up.magnitude);
            if (g is Image image)
            {
                e.Kind = HudKind.Image;
                e.Sprite = ViewIdentity.SpriteKey(image.overrideSprite);
                e.Fill = image.type == Image.Type.Filled ? image.fillAmount : 1f;
                return true;
            }
            if (g is TMP_Text text)
            {
                if (string.IsNullOrEmpty(text.text)) return false;
                float raw = Mathf.Abs(text.rectTransform.rect.height);
                e.Kind = HudKind.Text;
                e.Text = text.text;
                e.FontSize = raw > 0.01f ? text.fontSize * Mathf.Abs(e.Size.y) / raw : text.fontSize * Mathf.Abs(text.rectTransform.lossyScale.y / canvas.lossyScale.y) / height;
                return true;
            }
            e.Kind = HudKind.Raw;
            return g is RawImage;
        }
    }

    internal static class ViewHudGhost
    {
        private const float HideInterval = 0.25f;
        private const float RefHeight = 1000f;

        private sealed class Ghost
        {
            public HudElement Want;
            public Graphic Graphic;
            public HudKind Kind;
            public uint Sprite;
            public bool Fresh = true, Dirty = true;
        }

        private static readonly Dictionary<uint, Ghost> _ghosts = new Dictionary<uint, Ghost>();
        private static readonly Dictionary<uint, Graphic> _sources = new Dictionary<uint, Graphic>();
        private static readonly List<KeyValuePair<string, Transform>> _roots = new List<KeyValuePair<string, Transform>>();
        private static readonly List<Graphic> _own = new List<Graphic>();
        private static readonly List<Ghost> _sorted = new List<Ghost>();
        private static RectTransform _canvas;
        private static float _aspect = 1.7778f, _nextHide;
        private static bool _received, _hiding, _resort;

        public static void OnHud(ViewHudMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || ctx.Sender != ViewGhost.Source) return;
            if (m.Reset) Drop();
            _received = true;
            _aspect = m.Aspect;
            foreach (uint key in m.Removed) if (_ghosts.TryGetValue(key, out var gone)) { Destroy(gone); _ghosts.Remove(key); }
            foreach (var e in m.Elements)
            {
                if (!_ghosts.TryGetValue(e.Key, out var g)) { _ghosts[e.Key] = g = new Ghost(); _resort = true; }
                if (g.Want.Order != e.Order) _resort = true;
                g.Want = e;
                g.Dirty = true;
            }
        }

        private static void Destroy(Ghost g) { if (g.Graphic != null) Object.Destroy(g.Graphic.gameObject); }

        private static void Drop()
        {
            foreach (var g in _ghosts.Values) Destroy(g);
            _ghosts.Clear();
        }

        public static void Clear()
        {
            Hide();
            Drop();
            _received = false;
            _sources.Clear();
            if (_canvas != null) Object.Destroy(_canvas.gameObject);
            _canvas = null;
        }

        public static void Hide()
        {
            if (_canvas != null) _canvas.gameObject.SetActive(false);
            if (!_hiding) return;
            _hiding = false;
            foreach (var g in _own) if (g != null) { g.canvasRenderer.cull = false; g.SetVerticesDirty(); }
            _own.Clear();
        }

        public static void Apply(ENT_Player p)
        {
            if (!_received) return;
            if (_canvas == null) Build();
            if (!_canvas.gameObject.activeSelf) _canvas.gameObject.SetActive(true);
            if (!_hiding || Time.unscaledTime >= _nextHide) Scan(p);
            foreach (var g in _own) if (g != null && !g.canvasRenderer.cull) g.canvasRenderer.cull = true;

            float k = 1f - Mathf.Exp(-Time.unscaledDeltaTime * 25f);
            foreach (var g in _ghosts.Values) Place(g, k);
            if (_resort) Sort();
        }

        private static void Build()
        {
            var go = new GameObject("CT_View_Hud", typeof(RectTransform));
            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = -1;
            var ui = CL_UIManager.instance;
            var game = ui != null ? ui.GetComponentInChildren<Canvas>(true) : null;
            if (game != null)
            {
                game = game.rootCanvas;
                canvas.renderMode = game.renderMode;
                canvas.worldCamera = game.worldCamera;
                canvas.planeDistance = game.planeDistance;
                canvas.sortingLayerID = game.sortingLayerID;
                canvas.sortingOrder = game.sortingOrder - 1;
                go.layer = game.gameObject.layer;
            }
            var scaler = go.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(RefHeight * 16f / 9f, RefHeight);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 1f;
            _canvas = (RectTransform)go.transform;
        }

        private static void Scan(ENT_Player p)
        {
            _hiding = true;
            _nextHide = Time.unscaledTime + HideInterval;
            _own.Clear();
            ViewRoots.Hud(p, _roots);
            foreach (var root in _roots)
                foreach (var g in root.Value.GetComponentsInChildren<Graphic>(true))
                {
                    _own.Add(g);
                    _sources[ViewIdentity.PathHash(g.transform, root.Value, root.Key)] = g;
                }
        }

        private static void Place(Ghost g, float k)
        {
            var e = g.Want;
            if (g.Graphic == null || g.Kind != e.Kind)
            {
                Destroy(g);
                g.Graphic = Create(in e);
                g.Kind = e.Kind;
                g.Fresh = g.Dirty = true;
                g.Sprite = 0;
                _resort = true;
                if (g.Graphic == null) return;
            }
            float height = _canvas.rect.height, aspect = _canvas.rect.width / Mathf.Max(1f, height);
            var pos = e.Pos;
            var size = new Vector2(e.Size.x, Mathf.Abs(e.Size.y));
            float extra = (aspect - _aspect) * 0.5f;
            if (size.x >= _aspect * 0.95f) size.x *= aspect / _aspect;
            else if (pos.x < -_aspect / 6f) pos.x -= extra;
            else if (pos.x > _aspect / 6f) pos.x += extra;
            var t = g.Graphic.rectTransform;
            var target = pos * height;
            t.anchoredPosition = g.Fresh ? target : Vector2.Lerp(t.anchoredPosition, target, k);
            t.sizeDelta = size * height;
            g.Fresh = false;
            if (!g.Dirty) return;
            g.Dirty = false;
            t.localRotation = Quaternion.Euler(0f, 0f, e.Angle);
            t.localScale = new Vector3(1f, e.Size.y < 0f ? -1f : 1f, 1f);
            g.Graphic.color = e.Color;
            if (g.Graphic is Image image)
            {
                if (g.Sprite != e.Sprite || e.Sprite == 0)
                {
                    var sprite = ViewGhost.FindSprite(e.Sprite);
                    image.enabled = sprite != null || e.Sprite == 0;
                    image.sprite = sprite;
                    g.Sprite = e.Sprite;
                }
                image.fillAmount = e.Fill;
            }
            else if (g.Graphic is TMP_Text text)
            {
                text.fontSize = e.FontSize * height;
                text.text = e.Text;
            }
        }

        private static Graphic Create(in HudElement e)
        {
            _sources.TryGetValue(e.Key, out var source);
            var go = new GameObject("CT_View_" + e.Kind, typeof(RectTransform), typeof(CanvasRenderer));
            go.transform.SetParent(_canvas, false);
            go.layer = _canvas.gameObject.layer;
            Graphic made = null;
            if (e.Kind == HudKind.Image)
            {
                var image = go.AddComponent<Image>();
                if (source is Image from)
                {
                    image.type = from.type;
                    image.fillMethod = from.fillMethod;
                    image.fillOrigin = from.fillOrigin;
                    image.fillClockwise = from.fillClockwise;
                    image.fillCenter = from.fillCenter;
                    image.preserveAspect = from.preserveAspect;
                    image.pixelsPerUnitMultiplier = from.pixelsPerUnitMultiplier;
                    image.material = from.material;
                }
                made = image;
            }
            else if (e.Kind == HudKind.Text)
            {
                var from = source as TMP_Text;
                if (from == null) foreach (var g in _sources.Values) if (g is TMP_Text any) { from = any; break; }
                if (from != null)
                {
                    var text = go.AddComponent<TextMeshProUGUI>();
                    ViewGhost.CopyText(from, text);
                    made = text;
                }
            }
            else if (source is RawImage raw)
            {
                var image = go.AddComponent<RawImage>();
                image.texture = raw.texture;
                image.uvRect = raw.uvRect;
                image.material = raw.material;
                made = image;
            }
            if (made == null) { Object.Destroy(go); return null; }
            made.raycastTarget = false;
            return made;
        }

        private static void Sort()
        {
            _resort = false;
            _sorted.Clear();
            _sorted.AddRange(_ghosts.Values);
            _sorted.Sort((a, b) => a.Want.Order.CompareTo(b.Want.Order));
            foreach (var g in _sorted) if (g.Graphic != null) g.Graphic.transform.SetAsLastSibling();
        }
    }
}
