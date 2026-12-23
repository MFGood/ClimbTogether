using System.Collections.Generic;
using ClimbTogether.Networking;
using TMPro;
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
            public TMP_Text Text;
            public uint SpriteKey;
            public bool Used, Dirty = true, LookPending;
            public float LookRetry;
            public readonly Dictionary<ushort, ViewProp> Props = new Dictionary<ushort, ViewProp>();
            public readonly Dictionary<int, Texture> Textures = new Dictionary<int, Texture>();
        }

        private static readonly SnapshotBuffer<ViewFrame>[] _pages = NewPages();
        private static readonly double[] _pageTimes = new double[ViewFrame.MaxPages];
        private static readonly Dictionary<int, Part> _parts = new Dictionary<int, Part>();
        private static readonly Dictionary<int, Dictionary<ushort, Renderer>> _sources = new Dictionary<int, Dictionary<ushort, Renderer>>();
        private static readonly string[] _prefabs = new string[1 << ViewRoots.SourceBits];
        private static readonly Dictionary<int, ViewTextMsg> _texts = new Dictionary<int, ViewTextMsg>();
        private static readonly Dictionary<int, ViewLookMsg> _looks = new Dictionary<int, ViewLookMsg>();
        private static int _looksIn, _looksMissing, _lookLogs;
        private static readonly List<int> _stale = new List<int>();
        private static readonly Dictionary<uint, Sprite> _sprites = new Dictionary<uint, Sprite>();
        private static readonly Dictionary<uint, float> _missing = new Dictionary<uint, float>();
        private static readonly List<Renderer> _hidden = new List<Renderer>();
        private static MaterialPropertyBlock _block;

        private static byte _peer = NetConst.InvalidPeer;
        private static float _nextWatch, _nextHide;
        private static bool _showing, _overlayWas, _bagWas, _bagActiveWas, _bagShown, _invWas, _invActiveWas;
        private static float _fov, _overlayFov, _bagFov;
        private static bool _logParts;
        private const float StatsInterval = 5f;
        private static string _why = "";
        private static float _nextStats, _whyMuteUntil;
        private static int _flips, _mutedFlips;
        private static int _framesIn, _bagFramesIn, _applied, _placed, _unbuilt;
        private static readonly HashSet<int> _failed = new HashSet<int>();
        private static ENT_Player _player;
        private static readonly Transform[] _roots = new Transform[3];

        public static bool Showing => _showing;
        public static byte Source => _peer;

        private static SnapshotBuffer<ViewFrame>[] NewPages()
        {
            var pages = new SnapshotBuffer<ViewFrame>[ViewFrame.MaxPages];
            for (int i = 0; i < pages.Length; i++) pages[i] = new SnapshotBuffer<ViewFrame>(ViewFrame.Lerp);
            return pages;
        }

        public static void SetSource(byte peer)
        {
            if (peer != _peer)
            {
                if (_peer != NetConst.InvalidPeer && Net.GetPeer(_peer) != null) Net.Send(new ViewWatchMsg { On = false }, Target.ToPeer(_peer));
                if (_peer != NetConst.InvalidPeer) LogStats("stopped watching");
                Hide();
                Clear();
                _peer = peer;
                _nextWatch = 0f;
                _why = "";
                _framesIn = _bagFramesIn = _applied = _placed = _unbuilt = _lookLogs = 0;
                _failed.Clear();
                _built = 0;
                _nextStats = Time.unscaledTime + StatsInterval;
                if (_peer != NetConst.InvalidPeer) CtLog.Info($"[Players] first person view: watching peer {_peer}");
            }
            if (_peer == NetConst.InvalidPeer || Time.unscaledTime < _nextWatch) return;
            _nextWatch = Time.unscaledTime + WatchInterval;
            Net.Send(new ViewWatchMsg { On = true }, Target.ToPeer(_peer));
        }

        private static void Clear()
        {
            for (int i = 0; i < _pages.Length; i++) { _pages[i].Clear(); _pageTimes[i] = 0; }
            foreach (var part in _parts.Values) if (part.Root != null) Object.Destroy(part.Root);
            _parts.Clear();
            _sources.Clear();
            _texts.Clear();
            _looks.Clear();
            _missing.Clear();
            System.Array.Clear(_prefabs, 0, _prefabs.Length);
            ViewEffectGhost.Clear();
            ViewHudGhost.Clear();
            for (int i = 0; i < _roots.Length; i++)
            {
                if (_roots[i] != null) Object.Destroy(_roots[i].gameObject);
                _roots[i] = null;
            }
        }

        public static void OnSceneChanged()
        {
            SetSource(NetConst.InvalidPeer);
            _sprites.Clear();
            ViewIdentity.Forget();
            LookAssets.Forget();
            ViewCapture.Reset();
        }

        public static void OnFrame(ViewFrameMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || ctx.Sender != _peer) return;
            int page = m.Frame.Page;
            if (page == 0) _framesIn++; else _bagFramesIn++;
            if (ctx.SentTime - _pageTimes[page] > 0.5) _pages[page].Clear();
            if (ctx.SentTime > _pageTimes[page]) _pageTimes[page] = ctx.SentTime;
            _pages[page].Push(ctx.SentTime, in m.Frame);
            for (int i = 0; i < m.PropCount; i++)
            {
                var prop = m.Props[i];
                if (prop.Part >= m.Frame.Parts.Length) continue;
                int key = m.Frame.Parts[prop.Part].Key;
                if (!_parts.TryGetValue(key, out var part)) continue;
                if (part.Props.TryGetValue(prop.Name, out var old) && old.Kind == prop.Kind && old.Value == prop.Value) continue;
                part.Props[prop.Name] = prop;
                part.Dirty = true;
            }
        }

        public static void OnItems(ViewItemsMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || ctx.Sender != _peer) return;
            for (int i = 0; i < ViewRoots.MaxBagItems; i++) SetPrefab(ViewRoots.BagItem + i, i < m.Prefabs.Length ? m.Prefabs[i] : "");
        }

        public static void OnLook(ViewLookMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || ctx.Sender != _peer || _looks.Count > 2048) return;
            _looksIn++;
            _looks[m.Key] = m;
            if (_parts.TryGetValue(m.Key, out var part) && part.Root != null) ApplyLook(part, in m);
        }

        private static void ApplyLook(Part part, in ViewLookMsg m)
        {
            if (part.Renderer == null || part.Text != null) return;
            bool missing = false;
            if (!string.IsNullOrEmpty(m.Mesh) && part.Root.TryGetComponent<MeshFilter>(out var filter) && (filter.sharedMesh == null || filter.sharedMesh.name != m.Mesh))
            {
                var mesh = LookAssets.Find<Mesh>(m.Mesh);
                if (mesh != null) filter.sharedMesh = mesh; else missing = true;
            }
            if (m.Materials != null && m.Materials.Length > 0)
            {
                var current = part.Renderer.sharedMaterials;
                var next = new Material[part.Sprite != null ? 1 : m.Materials.Length];
                bool changed = current.Length != next.Length;
                for (int i = 0; i < next.Length; i++)
                {
                    var cur = i < current.Length ? current[i] : null;
                    string want = m.Materials[i];
                    if (string.IsNullOrEmpty(want) || cur != null && ViewCapture.PlainName(cur.name) == want) { next[i] = cur; continue; }
                    var found = LookAssets.FindMaterial(want);
                    if (found == null) missing = true;
                    next[i] = found != null ? found : cur;
                    changed |= next[i] != cur;
                }
                for (int i = 0; i < next.Length; i++) if (next[i] == null) next[i] = current.Length > 0 ? current[0] : null;
                if (changed) part.Renderer.sharedMaterials = next;
            }
            part.Textures.Clear();
            for (int i = 0; m.Textures != null && i < m.Textures.Length && i < m.TextureProps.Length; i++)
            {
                if (string.IsNullOrEmpty(m.TextureProps[i])) continue;
                var tex = LookAssets.Find<Texture>(m.Textures[i]);
                if (tex != null) part.Textures[Shader.PropertyToID(m.TextureProps[i])] = tex; else missing = true;
            }
            if (missing && !part.LookPending) _looksMissing++;
            if (m.Source < ViewRoots.Bag && _lookLogs < 60)
            {
                _lookLogs++;
                var mats = part.Renderer.sharedMaterials;
                var names = new System.Text.StringBuilder();
                foreach (var mm in mats) names.Append(names.Length > 0 ? ", " : "").Append(mm != null ? $"'{mm.name}' ({(mm.shader != null ? mm.shader.name : "-")})" : "null");
                var tex = new System.Text.StringBuilder();
                for (int i = 0; m.Textures != null && i < m.Textures.Length; i++)
                    tex.Append(i > 0 ? ", " : "").Append(m.TextureProps[i]).Append('=').Append(m.Textures[i]).Append(part.Textures.ContainsKey(Shader.PropertyToID(m.TextureProps[i])) ? " ok" : " MISSING");
                var sp = part.Sprite != null ? part.Sprite.sprite : null;
                CtLog.Info($"[Players] first person view: look of {m.Source}:{m.Path} wants materials {string.Join(", ", m.Materials ?? new string[0])}; has {names}; textures {(tex.Length > 0 ? tex.ToString() : "none")}; sprite {(sp != null ? $"'{sp.name}' owner {CosmeticAssets.KeyOf(sp) ?? "none"}" : "-")}");
            }
            part.LookPending = missing;
            part.LookRetry = Time.unscaledTime + 2f;
            part.Dirty = true;
        }

        public static void OnText(ViewTextMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || ctx.Sender != _peer || _texts.Count > 500) return;
            _texts[m.Key] = m;
            if (_parts.TryGetValue(m.Key, out var part) && part.Text != null) Write(part.Text, in m);
        }

        public static bool Apply(ENT_Player p, Transform cam, RemotePlayer target)
        {
            if (Time.unscaledTime >= _nextStats) { _nextStats = Time.unscaledTime + StatsInterval; LogStats("stats"); }
            string why = null;
            ViewFrame frame = default;
            Vector3 eye = default;
            if (p == null || p.cam == null || cam == null) why = "no local camera";
            else if (target == null || target.Peer != _peer) why = $"target {(target == null ? "none" : target.Peer.ToString())} is not the watched peer {_peer}";
            else if (_pageTimes[0] <= 0) why = "no frames received yet";
            else if (Net.Time - _pageTimes[0] > StaleSeconds) why = $"frames stale ({Net.Time - _pageTimes[0]:0.00} s since the last, clock offset suspect if they keep arriving)";
            else if (!_pages[0].SampleNow(out frame)) why = "no frame to sample";
            else if (!LevelSpace.TryToWorld(frame.Level, frame.Pos, out eye)) why = $"level {frame.Level} of the frame is not loaded here";
            if (why != null)
            {
                Why(why);
                Hide();
                return false;
            }
            Why("");
            _applied++;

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

            ShowBag(frame.BagPages > 0, frame.BagFov);
            for (byte i = 0; i < _roots.Length; i++) Follow(p, i);
            for (int i = 0; i < 2; i++) SetPrefab(ViewRoots.Item + i, target.Held[i].Prefab ?? "");

            foreach (var part in _parts.Values) part.Used = false;
            foreach (var part in frame.Parts) Place(p, in part);
            for (int page = 1; page <= frame.BagPages; page++)
                if (Net.Time - _pageTimes[page] < StaleSeconds && _pages[page].SampleNow(out var bag))
                    foreach (var part in bag.Parts) Place(p, in part);
            foreach (var part in _parts.Values)
                if (part.Root != null && part.Root.activeSelf != part.Used) part.Root.SetActive(part.Used);
            if (_logParts) LogParts(frame);
            ViewEffectGhost.Apply(p);
            ViewHudGhost.Apply(p);
            return true;
        }

        private static void Show(ENT_Player p)
        {
            _showing = true;
            _player = p;
            _fov = p.cam.fieldOfView;
            if (p.overlayCam != null) { _overlayWas = p.overlayCam.enabled; _overlayFov = p.overlayCam.fieldOfView; }
            var inv = p.inventoryCam;
            if (inv != null)
            {
                _invWas = inv.enabled; _invActiveWas = inv.gameObject.activeSelf;
                inv.enabled = true;
                inv.gameObject.SetActive(true);
            }
            _nextHide = 0f;
            ViewEffectGhost.SetVisible(true);
            CtLog.Info($"[Players] first person view of peer {_peer}: hand sources {SourcesOf(p, 0).Count}/{SourcesOf(p, 1).Count}, bag sources {SourcesOf(p, ViewRoots.Bag).Count}");
            CtLog.Info("[Players] first person view cameras: " + Cameras(p));
            _logParts = true;
        }

        private static int _built;

        private static void LogBuilt(in ViewPart s, Renderer source, Mesh mesh)
        {
            _built++;
            var mats = new System.Text.StringBuilder();
            foreach (var m in source.sharedMaterials)
            {
                if (mats.Length > 0) mats.Append(", ");
                mats.Append(m == null ? "null" : $"'{m.name}' ({(m.shader != null ? m.shader.name : "no shader")}, tex {(m.mainTexture != null ? m.mainTexture.name : "none")})");
            }
            string prefab = s.Source < _prefabs.Length && !string.IsNullOrEmpty(_prefabs[s.Source]) ? $" of '{_prefabs[s.Source]}'" : "";
            CtLog.Info($"[Players] first person view: built part {s.Source}:{s.Path}{prefab} from '{source.name}' ({source.GetType().Name}) layer {s.Layer} cam {s.Cam}, mesh '{(mesh != null ? mesh.name : "-")}', materials {mats}");
        }

        private static void Why(string why)
        {
            if (why == _why) return;
            _why = why;
            _flips++;
            if (Time.unscaledTime < _whyMuteUntil) { _mutedFlips++; return; }
            _whyMuteUntil = Time.unscaledTime + 0.5f;
            if (why.Length > 0) CtLog.Info($"[Players] first person view of peer {_peer} not shown: {why}");
            else CtLog.Info($"[Players] first person view of peer {_peer} applied");
        }

        private static void Failed(in ViewPart s, string why)
        {
            if (_failed.Count > 64 || !_failed.Add(s.Key)) return;
            CtLog.Info($"[Players] first person view: part {s.Source}:{s.Path} not built: {why}");
        }

        private static void LogStats(string what)
        {
            if (_peer == NetConst.InvalidPeer) return;
            CtLog.Info($"[Players] first person view of peer {_peer} {what}: frames in {_framesIn} (bag {_bagFramesIn}), applied {_applied}, parts placed {_placed} / unbuilt {_unbuilt}, live parts {_parts.Count}, showing {_showing}, shown/hidden changes {_flips} ({_mutedFlips} not logged), looks in {_looksIn} ({_looksMissing} with missing assets{(LookAssets.LastMissing.Length > 0 ? ", last: " + LookAssets.LastMissing : "")}){(_why.Length > 0 ? ", last problem: " + _why : "")}");
            _framesIn = _bagFramesIn = _applied = _placed = _unbuilt = _flips = _mutedFlips = _looksIn = _looksMissing = 0;
        }

        private static void LogParts(in ViewFrame frame)
        {
            if (frame.Parts == null || frame.Parts.Length == 0) return;
            _logParts = false;
            int layers = 0, built = 0, cams = 0;
            foreach (var s in frame.Parts)
            {
                layers |= 1 << s.Layer;
                cams |= 1 << s.Cam;
                if (_parts.TryGetValue(s.Key, out var part) && part.Root != null) built++;
            }
            CtLog.Info($"[Players] first person view parts: {built}/{frame.Parts.Length} built, layers {layers:X8}, cams {cams:X}, bag pages {frame.BagPages}");
        }

        private static string Cameras(ENT_Player p)
        {
            string One(string name, Camera c) => c == null ? name + "=none"
                : $"{name}='{c.name}' on={c.enabled}/{c.gameObject.activeInHierarchy} mask={c.cullingMask:X8} depth={c.depth}";
            var bag = ViewRoots.BagCamera;
            string same = bag != null && bag == p.inventoryCam ? " (bag is inventory)" : "";
            return $"{One("main", p.cam)} {One("overlay", p.overlayCam)} {One("inventory", p.inventoryCam)} {One("bag", bag)}{same}";
        }

        private static void ShowBag(bool on, float fov)
        {
            var cam = ViewRoots.BagCamera;
            if (cam == null || cam == _player.overlayCam || cam == _player.cam) return;
            if (cam == _player.inventoryCam) { if (on) cam.fieldOfView = Mathf.Clamp(fov, 10f, 170f); return; }
            if (on != _bagShown)
            {
                _bagShown = on;
                if (on)
                {
                    _bagWas = cam.enabled; _bagActiveWas = cam.gameObject.activeSelf; _bagFov = cam.fieldOfView;
                    cam.enabled = true;
                    cam.gameObject.SetActive(true);
                }
                else
                {
                    cam.fieldOfView = _bagFov;
                    cam.enabled = _bagWas;
                    cam.gameObject.SetActive(_bagActiveWas);
                }
            }
            if (on) cam.fieldOfView = Mathf.Clamp(fov, 10f, 170f);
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
                var inv = _player.inventoryCam;
                if (inv != null) { inv.enabled = _invWas; inv.gameObject.SetActive(_invActiveWas); }
            }
            if (_player != null) ShowBag(false, 0f);
            _bagShown = false;
            _player = null;
            ViewEffectGhost.SetVisible(false);
            ViewHudGhost.Hide();
            foreach (var part in _parts.Values) if (part.Root != null) part.Root.SetActive(false);
        }

        private static void HideOwn(ENT_Player p)
        {
            for (int i = 0; p.hands != null && i < p.hands.Length; i++)
            {
                var model = p.hands[i]?.handModel;
                if (model != null) foreach (var r in model.GetComponentsInChildren<Renderer>(true)) HideOwn(r);
            }
            foreach (byte source in new[] { ViewRoots.Bag, ViewRoots.BagMesh })
            {
                var bag = ViewRoots.Live(p, source);
                if (bag != null) foreach (var r in bag.GetComponentsInChildren<Renderer>(true)) HideOwn(r);
            }
            int firstPerson = (p.overlayCam != null ? p.overlayCam.cullingMask : 0) | (p.inventoryCam != null ? p.inventoryCam.cullingMask : 0);
            firstPerson &= ~p.cam.cullingMask;
            if (firstPerson == 0) return;
            foreach (var r in p.GetComponentsInChildren<Renderer>(true))
                if ((firstPerson & 1 << r.gameObject.layer) != 0) HideOwn(r);
        }

        private static void HideOwn(Renderer r)
        {
            if (r.forceRenderingOff) return;
            r.forceRenderingOff = true;
            _hidden.Add(r);
        }

        private static void Follow(ENT_Player p, byte cam)
        {
            var root = RootFor(p, cam);
            var t = ViewRoots.Cam(p, cam).transform;
            root.SetPositionAndRotation(t.position, t.rotation);
        }

        internal static Transform RootFor(ENT_Player p, byte cam)
        {
            if (cam >= _roots.Length) cam = 0;
            if (_roots[cam] == null) _roots[cam] = new GameObject("CT_View_Root" + cam).transform;
            return _roots[cam];
        }

        private static Transform SourceRoot(ENT_Player p, int source)
        {
            bool item = source >= ViewRoots.Item && source < ViewRoots.Bag, stored = source >= ViewRoots.BagItem;
            if (!item && !stored) return ViewRoots.Live(p, source);
            string prefab = _prefabs[source];
            if (string.IsNullOrEmpty(prefab)) return null;
            try
            {
                var asset = CL_AssetManager.GetItemObjectPrefab(prefab);
                if (asset == null) return null;
                if (stored) return asset.transform;
                return asset.itemData != null && asset.itemData.handItemAsset != null ? asset.itemData.handItemAsset.transform : null;
            }
            catch (System.Exception e) { CtLog.Debug("[Players] first person item " + prefab + ": " + e.Message); return null; }
        }

        private static Dictionary<ushort, Renderer> SourcesOf(ENT_Player p, int source)
        {
            if (_sources.TryGetValue(source, out var found)) return found;
            _sources[source] = found = new Dictionary<ushort, Renderer>();
            var root = SourceRoot(p, source);
            if (root == null) return found;
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                ushort path = ViewIdentity.PathOf(r.transform, root);
                if (!found.TryGetValue(path, out var old) || old == null || !Drawable(old) && Drawable(r)) found[path] = r;
            }
            return found;
        }

        private static bool Drawable(Renderer r) => r is SpriteRenderer || r is MeshRenderer || r is SkinnedMeshRenderer;

        internal static ParticleSystem FindEffect(ENT_Player p, int source, ushort path)
        {
            if (SourcesOf(p, source).TryGetValue(path, out var r) && r != null && r.TryGetComponent<ParticleSystem>(out var system)) return system;
            return null;
        }

        private static void SetPrefab(int source, string prefab)
        {
            if (string.IsNullOrEmpty(prefab) || (_prefabs[source] ?? "") == prefab) return;
            _prefabs[source] = prefab;
            _sources.Remove(source);
            _stale.Clear();
            foreach (int key in _parts.Keys) if (key >> 16 == source) _stale.Add(key);
            foreach (int key in _stale)
            {
                if (_parts[key].Root != null) Object.Destroy(_parts[key].Root);
                _parts.Remove(key);
            }
        }

        internal static void CopyText(TMP_Text from, TMP_Text to)
        {
            to.font = from.font;
            to.fontSharedMaterial = from.fontSharedMaterial;
            to.fontStyle = from.fontStyle;
            to.alignment = from.alignment;
            to.characterSpacing = from.characterSpacing;
            to.lineSpacing = from.lineSpacing;
            to.margin = from.margin;
            to.richText = from.richText;
            to.textWrappingMode = from.textWrappingMode;
            to.overflowMode = from.overflowMode;
            to.enableAutoSizing = false;
        }

        private static void Write(TMP_Text text, in ViewTextMsg m)
        {
            text.rectTransform.sizeDelta = m.Area;
            text.fontSize = m.FontSize;
            text.color = m.Color;
            text.text = m.Text;
        }

        private static void Place(ENT_Player p, in ViewPart s)
        {
            if (!_parts.TryGetValue(s.Key, out var part) || part.Root == null)
            {
                part = Create(p, in s);
                if (part == null) { _unbuilt++; return; }
                _parts[s.Key] = part;
            }
            _placed++;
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
            if (part.LookPending && Time.unscaledTime >= part.LookRetry && _looks.TryGetValue(s.Key, out var look)) ApplyLook(part, in look);
            var t = part.Root.transform;
            var parent = RootFor(p, s.Cam);
            if (t.parent != parent) t.SetParent(parent, false);
            part.Root.layer = s.Layer;
            t.localPosition = s.Pos;
            t.localRotation = s.Rot;
            t.localScale = s.Scale;
            if (part.Dirty) Paint(part);
        }

        private static Part Create(ENT_Player p, in ViewPart s)
        {
            var sources = SourcesOf(p, s.Source);
            sources.TryGetValue(s.Path, out var source);
            if (source == null && s.Sprite != 0)
            {
                foreach (var r in sources.Values) if (r is SpriteRenderer) { source = r; break; }
                if (source == null && s.Source < ViewRoots.Item) foreach (var r in SourcesOf(p, 0).Values) if (r is SpriteRenderer) { source = r; break; }
            }
            if (source == null)
            {
                string prefab = s.Source < _prefabs.Length && !string.IsNullOrEmpty(_prefabs[s.Source]) ? $", prefab '{_prefabs[s.Source]}'" : "";
                Failed(in s, $"no local renderer at path {s.Path} of source {s.Source} ({sources.Count} known{(s.Sprite != 0 ? ", sprite" : "")}{(SourceRoot(p, s.Source) == null ? ", source root missing" : "")}{prefab})");
                return null;
            }
            var go = new GameObject("CT_View_" + source.name);
            go.transform.SetParent(RootFor(p, s.Cam), false);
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
            else if (source.TryGetComponent<TMP_Text>(out var written))
            {
                part.Text = go.AddComponent<TextMeshPro>();
                part.Renderer = go.GetComponent<Renderer>();
                part.Renderer.sortingLayerID = source.sortingLayerID;
                part.Renderer.sortingOrder = source.sortingOrder;
                CopyText(written, part.Text);
                part.Text.rectTransform.pivot = written.rectTransform.pivot;
                if (_texts.TryGetValue(s.Key, out var text)) Write(part.Text, in text);
                return part;
            }
            else
            {
                Mesh mesh = null;
                if (source is SkinnedMeshRenderer skinned) mesh = skinned.sharedMesh;
                else if (source.TryGetComponent<MeshFilter>(out var filter)) mesh = filter.sharedMesh;
                if (mesh == null) { Failed(in s, $"renderer '{source.name}' ({source.GetType().Name}) has no mesh"); Object.Destroy(go); return null; }
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                part.Renderer = go.AddComponent<MeshRenderer>();
                part.Renderer.sortingOrder = source.sortingOrder;
            }
            part.Renderer.sharedMaterials = source.sharedMaterials;
            part.Renderer.sortingLayerID = source.sortingLayerID;
            part.Renderer.shadowCastingMode = source.shadowCastingMode;
            part.Renderer.receiveShadows = source.receiveShadows;
            if (s.Source >= ViewRoots.Item && _built < 60) LogBuilt(in s, source, go.GetComponent<MeshFilter>()?.sharedMesh);
            if (_looks.TryGetValue(s.Key, out var look)) ApplyLook(part, in look);
            return part;
        }

        private static void Paint(Part part)
        {
            part.Dirty = false;
            if (part.Text != null || part.Renderer == null) return;
            var mat = part.Renderer.sharedMaterial;
            if (_block == null) _block = new MaterialPropertyBlock();
            _block.Clear();
            foreach (var tex in part.Textures) if (tex.Value != null) _block.SetTexture(tex.Key, tex.Value);
            if (mat != null) foreach (var prop in ViewIdentity.Properties(mat.shader))
            {
                if (!part.Props.TryGetValue(prop.Name, out var v) || v.Kind != prop.Kind) continue;
                if (prop.Kind == PropKind.Color) _block.SetColor(prop.Id, v.Value);
                else if (prop.Kind == PropKind.Vector) _block.SetVector(prop.Id, v.Value);
                else _block.SetFloat(prop.Id, v.Value.x);
            }
            if (_block.isEmpty) part.Renderer.SetPropertyBlock(null);
            else part.Renderer.SetPropertyBlock(_block);
        }

        private static int _spriteLogs;

        internal static void ForgetSprites()
        {
            _sprites.Clear();
            _missing.Clear();
        }

        internal static Sprite FindSprite(uint key)
        {
            if (key == 0) return null;
            if (ViewIdentity.KeysChanged) ForgetSprites();
            if (_sprites.TryGetValue(key, out var sprite) && sprite != null) return sprite;
            if (_missing.TryGetValue(key, out float retry) && Time.unscaledTime < retry) return null;
            _sprites.Clear();
            foreach (var s in Resources.FindObjectsOfTypeAll<Sprite>()) if (s != null) _sprites[ViewIdentity.SpriteKey(s)] = s;
            if (_sprites.TryGetValue(key, out sprite)) return sprite;
            _missing[key] = Time.unscaledTime + SpriteRetry;
            if (_spriteLogs++ < 40) CtLog.Info($"[Players] first person view: sprite {key:X8} is not loaded here ({_sprites.Count} sprites known, {CosmeticAssets.Assets} cosmetic assets)");
            return null;
        }
    }
}
