using System;
using System.Collections;
using System.Collections.Generic;
using ClimbTogether.Networking;
using TMPro;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal static class ViewCapture
    {
        public const float WatchSeconds = 3f;
        private const int FrameBytes = 1050, HeaderBytes = 36, PartBytes = 36, PropBytes = 11;
        private const int MaxBagParts = ViewFrame.MaxParts * (ViewFrame.MaxPages - 1);

        private static readonly Dictionary<byte, float> _watchers = new Dictionary<byte, float>();
        private static readonly List<byte> _expired = new List<byte>();
        private static readonly List<Renderer> _renderers = new List<Renderer>();
        private static readonly List<ViewPart> _hands = new List<ViewPart>(), _bag = new List<ViewPart>();
        private static readonly List<ViewProp> _allProps = new List<ViewProp>();
        private static readonly ViewProp[] _props = new ViewProp[ViewFrame.MaxProps];
        private static readonly Dictionary<Renderer, ushort> _paths = new Dictionary<Renderer, ushort>();
        private static readonly Dictionary<int, ViewTextMsg> _texts = new Dictionary<int, ViewTextMsg>();
        private static readonly Item[] _slots = new Item[ViewRoots.MaxBagItems];
        private static readonly string[] _slotPrefabs = new string[ViewRoots.MaxBagItems];
        private static readonly Dictionary<int, string> _sentLooks = new Dictionary<int, string>();
        private static readonly Dictionary<int, ViewLookMsg> _lookQueue = new Dictionary<int, ViewLookMsg>();
        private static readonly List<int> _lookKeys = new List<int>();
        private const int LooksPerTick = 6, LookEvery = 8;
        private static bool _lookDue;
        private static int _looksOut;
        private static MaterialPropertyBlock _block;
        private static Coroutine _loop;
        private static float _nextSend;
        private static int _cursor, _tick;
        private static bool _warned, _slotsChanged;
        private const float StatsInterval = 5f;
        private static float _nextStats;
        private static int _framesOut, _bagFramesOut, _partsOut;
        private static string _idle = "";

        public static void OnWatch(ViewWatchMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            if (!m.On)
            {
                if (_watchers.Remove(ctx.Sender)) CtLog.Info($"[Players] view capture: peer {ctx.Sender} stopped watching");
                return;
            }
            if (!_watchers.ContainsKey(ctx.Sender))
            {
                CtLog.Info($"[Players] view capture: peer {ctx.Sender} started watching ({_watchers.Count + 1} watcher(s))");
                _nextStats = Time.unscaledTime + StatsInterval;
                _texts.Clear();
                _sentLooks.Clear();
                _lookQueue.Clear();
                _lookLogs = 0;
                Guard(LogHandCosmetics);
                _slotsChanged = true;
                ViewHudCapture.Restart();
            }
            _watchers[ctx.Sender] = Time.unscaledTime + WatchSeconds;
            if (_loop == null && Plugin.Instance != null) _loop = Plugin.Instance.StartCoroutine(Loop());
        }

        public static void Reset()
        {
            _watchers.Clear();
            _slotLogs = 0;
            _paths.Clear();
            _texts.Clear();
            _sentLooks.Clear();
            _lookQueue.Clear();
            Array.Clear(_slots, 0, _slots.Length);
            Array.Clear(_slotPrefabs, 0, _slotPrefabs.Length);
            ViewEffectCapture.Reset();
            ViewHudCapture.Restart();
        }

        internal static void Send<T>(in T msg, Delivery delivery) where T : struct, INetMessage
        {
            foreach (byte peer in _watchers.Keys) Net.Send(in msg, Target.ToPeer(peer), delivery);
        }

        private static IEnumerator Loop()
        {
            var wait = new WaitForEndOfFrame();
            while (_watchers.Count > 0)
            {
                yield return wait;
                Guard(Tick);
            }
            _loop = null;
        }

        private static void Guard(Action a)
        {
            try { a(); }
            catch (Exception e)
            {
                if (!_warned) CtLog.Error("[Players] view capture", e);
                _warned = true;
            }
        }

        private static void Tick()
        {
            float now = Time.unscaledTime;
            _expired.Clear();
            foreach (var w in _watchers) if (now > w.Value) _expired.Add(w.Key);
            foreach (byte peer in _expired)
            {
                _watchers.Remove(peer);
                CtLog.Info($"[Players] view capture: peer {peer} stopped watching (no request for {WatchSeconds:0} s)");
            }
            var p = ENT_Player.playerObject;
            if (_watchers.Count > 0 && now >= _nextStats)
            {
                _nextStats = now + StatsInterval;
                CtLog.Info($"[Players] view capture stats: {_watchers.Count} watcher(s), frames out {_framesOut} (bag {_bagFramesOut}), parts per frame {(_framesOut > 0 ? _partsOut / (float)_framesOut : 0f):0.0}, looks out {_looksOut} ({_lookQueue.Count} queued){(_idle.Length > 0 ? ", not sending: " + _idle : "")}");
                _framesOut = _bagFramesOut = _partsOut = _looksOut = 0;
            }
            string idle = _watchers.Count == 0 ? "" : !Net.Active ? "offline" : p == null ? "no local player" : p.cam == null ? "no camera" : Spectator.IsOutOfPlay(p) ? "local player out of play" : "";
            if (idle != _idle)
            {
                if (idle.Length > 0) CtLog.Info($"[Players] view capture: not sending ({idle})");
                else if (_idle.Length > 0) CtLog.Info("[Players] view capture: sending again");
                _idle = idle;
            }
            if (_watchers.Count == 0 || idle.Length > 0) return;
            Guard(() => ViewEffectCapture.Sample(p));
            if (now < _nextSend) return;
            _nextSend = Mathf.Max(_nextSend + LocalPlayerSync.SendInterval, now - LocalPlayerSync.SendInterval);
            _tick++;
            SendView(p);
            Guard(ViewEffectCapture.Send);
            if ((_tick & 1) == 0) Guard(() => ViewHudCapture.Tick(p));
        }

        private static void SendView(ENT_Player p)
        {
            _hands.Clear();
            _bag.Clear();
            _allProps.Clear();
            if (_paths.Count > 512) _paths.Clear();
            if (_sentLooks.Count > 2048) _sentLooks.Clear();
            _lookDue = _tick % LookEvery == 0;
            for (int hand = 0; hand < 2; hand++)
            {
                Collect(p, hand, _hands, ViewFrame.MaxParts);
                Collect(p, hand + ViewRoots.Item, _hands, ViewFrame.MaxParts);
            }
            if (ViewRoots.BagOpen) CollectBag(p);

            var frame = Head(p);
            frame.BagPages = (byte)((_bag.Count + ViewFrame.MaxParts - 1) / ViewFrame.MaxParts);
            frame.Parts = _hands.ToArray();
            var msg = new ViewFrameMsg { Frame = frame, Props = _props };
            int room = (FrameBytes - HeaderBytes - _hands.Count * PartBytes) / PropBytes;
            msg.PropCount = Mathf.Clamp(room, 0, Mathf.Min(_allProps.Count, ViewFrame.MaxProps));
            for (int i = 0; i < msg.PropCount; i++) _props[i] = _allProps[(_cursor + i) % _allProps.Count];
            _cursor = _allProps.Count > 0 ? (_cursor + msg.PropCount) % _allProps.Count : 0;
            Send(in msg, Delivery.Unreliable);
            _framesOut++;
            _partsOut += _hands.Count;
            SendLooks();

            if ((_tick & 1) != 0) return;
            for (int page = 0; page < frame.BagPages; page++)
            {
                int from = page * ViewFrame.MaxParts;
                frame.Page = (byte)(page + 1);
                frame.Parts = _bag.GetRange(from, Mathf.Min(ViewFrame.MaxParts, _bag.Count - from)).ToArray();
                Send(new ViewFrameMsg { Frame = frame }, Delivery.Unreliable);
                _bagFramesOut++;
            }
        }

        private static ViewFrame Head(ENT_Player p)
        {
            var cam = p.cam.transform;
            var bag = ViewRoots.BagCamera;
            ushort level = LevelSpace.Locate(p.transform.position);
            return new ViewFrame
            {
                Level = level,
                Pos = LevelSpace.ToLocal(level, cam.position),
                Rot = cam.rotation,
                Fov = p.cam.fieldOfView,
                OverlayFov = p.overlayCam != null ? p.overlayCam.fieldOfView : p.cam.fieldOfView,
                BagFov = bag != null ? bag.fieldOfView : p.cam.fieldOfView,
            };
        }

        private static void CollectBag(ENT_Player p)
        {
            AssignSlots();
            Collect(p, ViewRoots.Bag, _bag, MaxBagParts);
            var mesh = ViewRoots.Live(p, ViewRoots.BagMesh);
            var bag = ViewRoots.Live(p, ViewRoots.Bag);
            if (mesh != null && (bag == null || !mesh.IsChildOf(bag))) Collect(p, ViewRoots.BagMesh, mesh, null, _bag, MaxBagParts);
            for (int i = 0; i < _slots.Length; i++)
            {
                if (_slots[i] == null) continue;
                var drop = _slots[i].GetDropObject(false);
                if (drop != null) Collect(p, ViewRoots.BagItem + i, drop.transform, null, _bag, MaxBagParts);
            }
        }

        private static void AssignSlots()
        {
            var items = Inventory.instance.bagItems;
            for (int i = 0; i < _slots.Length; i++)
            {
                if (_slots[i] == null || items != null && items.Contains(_slots[i])) continue;
                _slots[i] = null;
                _slotPrefabs[i] = "";
                _slotsChanged = true;
            }
            if (items != null)
                foreach (var item in items)
                {
                    if (item == null || item.hasBeenDestroyed || Array.IndexOf(_slots, item) >= 0) continue;
                    int free = Array.IndexOf(_slots, null);
                    if (free < 0) break;
                    _slots[free] = item;
                    _slotPrefabs[free] = item.prefabName ?? "";
                    _slotsChanged = true;
                    Guard(() => LogSlot(free, item));
                }
            if (!_slotsChanged) return;
            _slotsChanged = false;
            Send(new ViewItemsMsg { Prefabs = _slotPrefabs }, Delivery.Reliable);
        }

        private static int _slotLogs;

        private static void LogSlot(int slot, Item item)
        {
            if (_slotLogs >= 40) return;
            _slotLogs++;
            var drop = item.GetDropObject(false);
            string cosmetic = "none";
            try
            {
                var c = CL_CosmeticManager.GetActiveItemCosmetic(item.prefabName);
                if (c != null) cosmetic = $"'{c.name}' mesh {(c.swapMesh != null ? c.swapMesh.name : "-")} material {(c.swapMaterial != null ? c.swapMaterial.name : "-")} item {(c.swapItem != null ? c.swapItem.name : "-")}";
            }
            catch (Exception e) { cosmetic = "? " + e.Message; }
            var sb = new System.Text.StringBuilder();
            if (drop != null)
                foreach (var r in drop.GetComponentsInChildren<Renderer>(true))
                {
                    var mesh = r is SkinnedMeshRenderer sk ? sk.sharedMesh : r.TryGetComponent<MeshFilter>(out var f) ? f.sharedMesh : null;
                    sb.Append($" | '{r.name}' {r.GetType().Name} on={r.enabled}/{r.gameObject.activeInHierarchy} layer {r.gameObject.layer} path {ViewIdentity.PathOf(r.transform, drop.transform)} mesh {(mesh != null ? mesh.name : "-")} block {r.HasPropertyBlock()}");
                    foreach (var m in r.sharedMaterials)
                        sb.Append(m == null ? " mat null" : $" mat '{m.name}' ({(m.shader != null ? m.shader.name : "-")}, tex {(m.mainTexture != null ? m.mainTexture.name : "none")})");
                }
            CtLog.Info($"[Players] view capture: bag slot {slot} holds '{item.prefabName}' (drop object '{(drop != null ? drop.name : "none")}', cosmetic {cosmetic}){sb}");
        }

        private static void Collect(ENT_Player p, int source, List<ViewPart> into, int max) =>
            Collect(p, source, ViewRoots.Live(p, source), ViewRoots.Except(p, source), into, max);

        private static void Collect(ENT_Player p, int source, Transform root, Transform except, List<ViewPart> into, int max)
        {
            if (root == null) return;
            root.GetComponentsInChildren(false, _renderers);
            foreach (var r in _renderers)
            {
                if (into.Count >= max) return;
                if (r == null || !r.enabled || r.forceRenderingOff || except != null && except != root && r.transform.IsChildOf(except)) continue;
                var sr = r as SpriteRenderer;
                if (sr == null && !(r is MeshRenderer) && !(r is SkinnedMeshRenderer)) continue;
                if (sr != null && (sr.sprite == null || sr.color.a <= 0.002f)) continue;
                byte cam = ViewRoots.CamFor(p, r.gameObject.layer);
                if (!ViewRoots.Decompose(ViewRoots.Cam(p, cam).transform, r.transform, out var pos, out var rot, out var scale)) continue;
                if (!_paths.TryGetValue(r, out ushort path)) _paths[r] = path = ViewIdentity.PathOf(r.transform, root);
                var part = new ViewPart
                {
                    Source = (byte)source, Path = path, Layer = (byte)r.gameObject.layer, Cam = cam,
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
                else if (r.TryGetComponent<TMP_Text>(out var text)) SendText(in part, text);
                if (_lookDue && (sr != null || !r.TryGetComponent<TMP_Text>(out _))) QueueLook(r, sr != null, in part);
                if (into == _hands) CollectProps(r, (byte)into.Count, true);
                into.Add(part);
            }
        }

        private static void QueueLook(Renderer r, bool sprite, in ViewPart part)
        {
            var mats = r.sharedMaterials;
            var look = new ViewLookMsg { Source = part.Source, Path = part.Path, Materials = new string[Mathf.Min(mats.Length, ViewLookMsg.MaxMaterials)] };
            for (int i = 0; i < look.Materials.Length; i++) look.Materials[i] = mats[i] != null ? PlainName(mats[i].name) : "";
            if (!sprite)
            {
                var mesh = r is SkinnedMeshRenderer skinned ? skinned.sharedMesh : r.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
                look.Mesh = mesh != null ? mesh.name : "";
            }
            var mat = mats.Length > 0 ? mats[0] : null;
            var props = new List<string>();
            var textures = new List<string>();
            if (mat != null)
                foreach (var t in ViewIdentity.Textures(mat.shader))
                {
                    if (props.Count >= ViewLookMsg.MaxTextures) break;
                    if (sprite && t.Value == "_MainTex") continue;
                    var tex = mat.GetTexture(t.Key);
                    string texName = tex != null ? CosmeticAssets.KeyOf(tex) ?? tex.name : null;
                    if (string.IsNullOrEmpty(texName)) continue;
                    props.Add(t.Value);
                    textures.Add(texName);
                }
            look.TextureProps = props.ToArray();
            look.Textures = textures.ToArray();
            string sig = look.Signature();
            int key = part.Key;
            if (_sentLooks.TryGetValue(key, out string old) && old == sig) return;
            _sentLooks[key] = sig;
            _lookQueue[key] = look;
            if (part.Source < ViewRoots.Bag && _lookLogs < 60)
            {
                _lookLogs++;
                var sp = (r as SpriteRenderer)?.sprite;
                string spriteInfo = sp == null ? "-" : $"'{sp.name}' owner {CosmeticAssets.KeyOf(sp) ?? "none"} key {ViewIdentity.SpriteKey(sp):X8} tex '{(sp.texture != null ? sp.texture.name : "")}'";
                string shader = mat != null && mat.shader != null ? mat.shader.name : "-";
                CtLog.Info($"[Players] view capture: look of {part.Source}:{part.Path} on '{r.name}': sprite {spriteInfo}, materials {string.Join(", ", look.Materials)} ({shader}), textures {Pairs(look.TextureProps, look.Textures)}");
            }
        }

        private static int _lookLogs;

        private static string Pairs(string[] a, string[] b)
        {
            if (a == null || a.Length == 0) return "none";
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < a.Length && i < b.Length; i++) sb.Append(i > 0 ? ", " : "").Append(a[i]).Append('=').Append(b[i]);
            return sb.ToString();
        }

        private static void LogHandCosmetics()
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < 2; i++)
            {
                Cosmetic_HandItem c = null;
                try { c = CL_CosmeticManager.GetCosmeticInHand(i); } catch { }
                sb.Append(i > 0 ? ", " : "").Append(i == 0 ? "left " : "right ");
                sb.Append(c == null ? "none" : $"'{c.cosmeticInfo?.id}' palette {c.currentPaletteId}");
            }
            CtLog.Info("[Players] view capture: hand cosmetics " + sb);
        }

        internal static string PlainName(string name)
        {
            if (name == null) return "";
            const string suffix = " (Instance)";
            while (name.EndsWith(suffix, StringComparison.Ordinal)) name = name.Substring(0, name.Length - suffix.Length);
            return name;
        }

        private static void SendLooks()
        {
            if (_lookQueue.Count == 0) return;
            _lookKeys.Clear();
            foreach (int key in _lookQueue.Keys)
            {
                if (_lookKeys.Count >= LooksPerTick) break;
                _lookKeys.Add(key);
            }
            foreach (int key in _lookKeys)
            {
                var look = _lookQueue[key];
                _lookQueue.Remove(key);
                Send(in look, Delivery.Reliable);
                _looksOut++;
            }
        }

        private static void SendText(in ViewPart part, TMP_Text text)
        {
            var area = text.rectTransform.rect.size;
            var msg = new ViewTextMsg { Source = part.Source, Path = part.Path, FontSize = text.fontSize, Area = area, Color = text.color, Text = text.text ?? "" };
            if (_texts.TryGetValue(msg.Key, out var old) && old.Text == msg.Text && Mathf.Abs(old.FontSize - msg.FontSize) < 0.01f
                && (old.Area - area).sqrMagnitude < 1e-4f && (Color)old.Color == (Color)msg.Color) return;
            _texts[msg.Key] = msg;
            Send(in msg, Delivery.Reliable);
        }

        private static void CollectProps(Renderer r, byte part, bool shared)
        {
            var mat = r.sharedMaterial;
            if (mat == null) return;
            bool own = shared || mat.name.EndsWith("(Instance)", StringComparison.Ordinal);
            bool block = r.HasPropertyBlock();
            if (!own && !block) return;
            if (_block == null) _block = new MaterialPropertyBlock();
            if (block) r.GetPropertyBlock(_block);
            foreach (var prop in ViewIdentity.Properties(mat.shader))
            {
                bool inBlock = block && (prop.Kind == PropKind.Color ? _block.HasColor(prop.Id) : prop.Kind == PropKind.Vector ? _block.HasVector(prop.Id) : _block.HasFloat(prop.Id));
                if (!inBlock && !own) continue;
                var v = new ViewProp { Part = part, Name = prop.Name, Kind = prop.Kind };
                if (prop.Kind == PropKind.Color) v.Value = inBlock ? _block.GetColor(prop.Id) : mat.GetColor(prop.Id);
                else if (prop.Kind == PropKind.Vector) v.Value = inBlock ? _block.GetVector(prop.Id) : mat.GetVector(prop.Id);
                else v.Value.x = inBlock ? _block.GetFloat(prop.Id) : mat.GetFloat(prop.Id);
                _allProps.Add(v);
            }
        }
    }
}
