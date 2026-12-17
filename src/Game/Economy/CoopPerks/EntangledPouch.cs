using System;
using System.Collections.Generic;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Economy.CoopPerks
{
    [Serializable]
    public class PerkModule_EntangledPouch : CoopPerkModule
    {
        private sealed class PendingPut { public string Prefab, Json; public float At; public Item Item; public bool Cancelled; }

        internal static readonly AccessTools.FieldRef<Inventory, List<Inventory.Pouch>> Pouches = AccessTools.FieldRefAccess<Inventory, List<Inventory.Pouch>>("pouches");
        internal static readonly AccessTools.FieldRef<Item, float> WeightMult = AccessTools.FieldRefAccess<Item, float>("currentWeightMult");
        private static readonly System.Reflection.FieldInfo _centreLocator = AccessTools.Field(typeof(Inventory), "inventoryCenterLocator");
        private static readonly AccessTools.FieldRef<Inventory, float> MinDistance = AccessTools.FieldRefAccess<Inventory, float>("minDistance");
        private static readonly AccessTools.FieldRef<Inventory, float> MoveSpeed = AccessTools.FieldRefAccess<Inventory, float>("moveSpeed");
        internal const float BagItemScale = 1.3f;

        private const float ShellRadius = 1.6f;

        internal static PerkModule_EntangledPouch Local;
        internal static int Syncing;

        private Inventory _inv;
        private PouchCircle _circle;
        private readonly List<Item> _items = new List<Item>();
        private readonly Dictionary<Item, uint> _uidOf = new Dictionary<Item, uint>();
        private readonly Dictionary<uint, PendingPut> _puts = new Dictionary<uint, PendingPut>();
        private readonly Dictionary<uint, Item> _takes = new Dictionary<uint, Item>();
        private readonly Dictionary<Item, uint> _pendingTok = new Dictionary<Item, uint>();
        private readonly List<Item> _putQueue = new List<Item>();
        private readonly List<(Item item, uint uid)> _removed = new List<(Item, uint)>();
        private readonly HashSet<Item> _refusedShown = new HashSet<Item>();
        private readonly HashSet<uint> _expired = new HashSet<uint>();
        private Action<Item> _onGone;
        private uint _nextToken = 1;
        private bool _dirty = true;
        private float _nextCheck;

        internal bool Ready => _circle != null && _inv != null;
        internal IReadOnlyList<Item> Items => _items;
        internal Vector3 CentreLocal => _circle != null ? _circle.Centre : Vector3.forward * ShellRadius;
        internal string DescribeCircle() => _circle != null ? _circle.Describe() : "no circle";

        public override void Initialize(Perk p, bool firstTime)
        {
            base.Initialize(p, firstTime);
            if (p != null) Local = this;
            _dirty = true;
        }

        public override void Update()
        {
            base.Update();
            if (Owner == null || Player == null || Player != ENT_Player.GetPlayer()) return;
            Local = this;
            if (!CoopPerkConfig.Enabled) { Teardown(); return; }
            var inv = Inventory.instance;
            if (inv == null || inv.bagHandler == null || inv.itemRoot == null) return;
            if (_inv != inv || _circle == null || !_circle.Alive) { Teardown(); Build(inv); _dirty = true; }
            if (_circle == null) return;
            if (_circle.Capacity != EntangledStore.Capacity) _circle.Resize(EntangledStore.Capacity, Taken(inv));
            ProcessPuts();
            ProcessRemoved();
            ExpirePending();
            if (!_dirty && Time.time >= _nextCheck) _dirty = true;
            if (_dirty && !Spectator.IsOutOfPlay(Player)) Rebuild();
        }

        internal void OnState(EntangledStateMsg m)
        {
            _dirty = true;
            if (m.AckPeer != Net.LocalPeer) return;
            switch (m.Ack)
            {
                case EntangledAck.PutOk:
                    if (_puts.TryGetValue(m.AckToken, out var done))
                    {
                        _puts.Remove(m.AckToken);
                        Confirm(done, m.AckUid);
                    }
                    else if (_expired.Remove(m.AckToken))
                    {
                        CtLog.Info($"[CoopPerks] Entangled Pouch: late answer for item {m.AckUid}, the item already went back to the bag: taking it out of the pouch");
                        EntangledStore.Take(m.AckUid);
                    }
                    break;
                case EntangledAck.PutRejected:
                    if (_puts.TryGetValue(m.AckToken, out var put))
                    {
                        _puts.Remove(m.AckToken);
                        Refuse(put);
                        Notices.Toast("The Entangled Pouch refused that item.", NoticeKind.Error);
                    }
                    break;
                case EntangledAck.TakeOk:
                    _takes.Remove(m.AckUid);
                    break;
                case EntangledAck.TakeRejected:
                    if (_takes.TryGetValue(m.AckUid, out var item))
                    {
                        _takes.Remove(m.AckUid);
                        DestroyTaken(item);
                        Notices.Toast("Someone else took it first.", NoticeKind.Error);
                    }
                    break;
            }
        }

        internal void ResetView()
        {
            foreach (var put in new List<PendingPut>(_puts.Values)) Refuse(put);
            _puts.Clear(); _takes.Clear(); _putQueue.Clear(); _removed.Clear(); _pendingTok.Clear(); _expired.Clear();
            _dirty = true;
        }

        private void Confirm(PendingPut put, uint uid)
        {
            var item = put.Item;
            if (item == null) return;
            _pendingTok.Remove(item);
            if (put.Cancelled)
            {
                if (item.hasBeenDestroyed)
                {
                    CtLog.Info($"[CoopPerks] Entangled Pouch: {put.Prefab} was used up before the host answered: taking it out of the pouch");
                    EntangledStore.Take(uid);
                    return;
                }
                _takes[uid] = item;
                CtLog.Info($"[CoopPerks] Entangled Pouch: {item.prefabName} was taken back before the host answered");
                EntangledStore.Take(uid);
                return;
            }
            if (!item.hasBeenDestroyed && _items.Contains(item)) _uidOf[item] = uid;
        }

        private void Refuse(PendingPut put)
        {
            var item = put.Item;
            if (item != null) _pendingTok.Remove(item);
            if (item == null || item.hasBeenDestroyed) { if (!put.Cancelled) ReturnToBag(put.Prefab, put.Json); return; }
            if (put.Cancelled) return;
            Eject(item);
        }

        private void Eject(Item item)
        {
            Unhook(item);
            _items.Remove(item);
            WeightMult(item) = 1f;
            var drop = item.GetDropObject(false);
            if (drop != null)
            {
                drop.transform.localScale = Vector3.one;
                if (_circle != null) drop.transform.localPosition = _circle.PushOut(drop.transform.localPosition);
            }
            ApplyWeights();
            _inv?.CalculateEncumberance(false);
        }

        private void Build(Inventory inv)
        {
            try
            {
                var bh = inv.bagHandler;
                Vector3 centreLocator = Vector3.forward * ShellRadius;
                if (_centreLocator?.GetValue(inv) is Transform loc && loc != null) centreLocator = inv.itemRoot.InverseTransformPoint(loc.position);
                _circle = new PouchCircle(inv.itemRoot, bh, centreLocator);
                _circle.Resize(EntangledStore.Capacity, Taken(inv));
                _inv = inv;
                _onGone = OnMirrorGone;
                CtLog.Info("[CoopPerks] Entangled Pouch circle added to the bag: " + _circle.Describe());
            }
            catch (Exception e) { CtLog.Warn("[CoopPerks] Entangled Pouch: " + e.Message); Teardown(); }
        }

        private static List<Vector3> Taken(Inventory inv)
        {
            var taken = new List<Vector3>();
            var list = Pouches(inv);
            if (list != null) foreach (var p in list) if (p?.pouchVisual != null) taken.Add(p.GetCorrectedPosition());
            return taken;
        }

        private void Teardown()
        {
            foreach (var it in new List<Item>(_items)) { Unhook(it); DestroyLocal(it); }
            _items.Clear();
            _uidOf.Clear();
            _pendingTok.Clear();
            _refusedShown.Clear();
            _circle?.Destroy();
            _circle = null; _inv = null;
        }

        internal bool CanAccept(Item item, out string why)
        {
            why = null;
            if (item == null || _circle == null || !CoopPerkConfig.Enabled) { why = "no pouch"; return false; }
            if (!item.pocketable || !item.pouchable) { why = "too large"; return false; }
            if (_items.Count + _putQueue.Count >= EntangledStore.Capacity) { why = "the pouch is full"; return false; }
            why = EntangledStore.Refusal(item.prefabName, item);
            return why == null;
        }

        internal void AfterPushApart(Inventory inv)
        {
            if (inv != _inv || _circle == null) return;
            _circle.Face();
            Arrange(inv);
            if (Syncing > 0 || Spectator.IsOutOfPlay(Player)) return;
            var vanilla = Pouches(inv);
            foreach (var it in new List<Item>(inv.bagItems))
            {
                if (it == null || it.hasBeenDestroyed || _items.Contains(it) || _putQueue.Contains(it)) continue;
                var drop = it.GetDropObject(false);
                if (drop == null || !drop.gameObject.activeSelf) continue;
                if (!_circle.Inside(drop.transform.localPosition)) { _refusedShown.Remove(it); continue; }
                bool pouched = false;
                if (vanilla != null) foreach (var p in vanilla) if (p != null && p.pouchItems.Contains(it)) { pouched = true; break; }
                if (pouched) continue;
                if (CanAccept(it, out string why)) { StartPut(it); _refusedShown.Remove(it); continue; }
                drop.transform.localPosition = _circle.PushOut(drop.transform.localPosition);
                if (_refusedShown.Add(it)) Notices.Toast("Entangled Pouch: " + why + ".", NoticeKind.Error);
            }
        }

        private readonly List<Transform> _arrange = new List<Transform>();

        private void Arrange(Inventory inv)
        {
            float min = 0.35f, speed = 4f;
            try { min = Mathf.Max(0.05f, MinDistance(inv)); speed = Mathf.Max(0.1f, MoveSpeed(inv)); } catch { }
            float dt = Time.deltaTime;
            _arrange.Clear();
            foreach (var it in _items)
            {
                var drop = it?.GetDropObject(false);
                if (drop == null) continue;
                if (!drop.gameObject.activeSelf) drop.gameObject.SetActive(true);
                _arrange.Add(drop.transform);
            }
            for (int a = 0; a < _arrange.Count; a++)
                for (int b = a + 1; b < _arrange.Count; b++)
                {
                    var ta = _arrange[a]; var tb = _arrange[b];
                    var d = ta.localPosition - tb.localPosition;
                    float m = d.magnitude;
                    if (m >= min) continue;
                    var push = (m > 1e-4f ? d / m : Vector3.Cross(_circle.Centre, Vector3.up).normalized) * (min - m) * speed * dt;
                    ta.localPosition += push * 0.5f;
                    tb.localPosition -= push * 0.5f;
                }
            foreach (var it in _items)
            {
                var drop = it?.GetDropObject(false);
                if (drop == null) continue;
                var t = drop.transform;
                t.localPosition = _circle.Contain(t.localPosition, PouchCircle.KeepInside);
                t.localRotation = _circle.Facing(t.localPosition, it.upDirection);
                t.localScale = Vector3.Lerp(t.localScale, Vector3.one * BagItemScale * Mathf.Max(0.01f, it.inventoryScale), dt * 6f);
            }
        }

        private void OnMirrorGone(Item item)
        {
            if (Syncing > 0 || item == null) return;
            if (_pendingTok.TryGetValue(item, out uint token))
            {
                _pendingTok.Remove(item);
                if (_puts.TryGetValue(token, out var put)) put.Cancelled = true;
                Unhook(item);
                _items.Remove(item);
                WeightMult(item) = 1f;
                var d = item.GetDropObject(false);
                if (d != null) d.transform.localScale = Vector3.one;
                ApplyWeights();
                return;
            }
            if (!_uidOf.TryGetValue(item, out uint uid)) return;
            Unhook(item);
            _uidOf.Remove(item);
            _items.Remove(item);
            WeightMult(item) = 1f;
            var drop = item.GetDropObject(false);
            if (drop != null) drop.transform.localScale = Vector3.one;
            _removed.Add((item, uid));
        }

        private void Hook(Item item)
        {
            item._OnPickupAction -= _onGone;
            item._OnClearDropObject -= _onGone;
            item._OnPickupAction += _onGone;
            item._OnClearDropObject += _onGone;
        }

        private void Unhook(Item item)
        {
            if (item == null || _onGone == null) return;
            item._OnPickupAction -= _onGone;
            item._OnClearDropObject -= _onGone;
        }

        private void ProcessPuts()
        {
            if (_putQueue.Count == 0) return;
            var queue = new List<Item>(_putQueue);
            _putQueue.Clear();
            foreach (var item in queue) StartPut(item);
        }

        private void StartPut(Item item)
        {
            if (item == null || item.hasBeenDestroyed || InAHand(item) || _items.Contains(item)) return;
            string json = "";
            try { json = item.GetSaveInfo().data ?? ""; } catch (Exception e) { CtLog.Warn("[CoopPerks] pouch item json: " + e.Message); }
            uint token = _nextToken++;
            var putDrop = item.GetDropObject(false);
            var disk = putDrop != null && _circle != null ? _circle.ToDisk(putDrop.transform.localPosition) : Vector2.zero;
            _puts[token] = new PendingPut { Prefab = item.prefabName, Json = json, At = Time.unscaledTime, Item = item };
            _pendingTok[item] = token;
            _items.Add(item);
            Hook(item);
            ApplyWeights();
            _inv?.CalculateEncumberance(false);
            CtLog.Info($"[CoopPerks] Entangled Pouch: putting {item.prefabName} in");
            EntangledStore.Put(token, item.prefabName, json, disk);
        }

        private void ProcessRemoved()
        {
            if (_removed.Count == 0) return;
            var list = new List<(Item, uint)>(_removed);
            _removed.Clear();
            foreach (var (item, uid) in list)
            {
                if (item == null || item.hasBeenDestroyed) { _dirty = true; continue; }
                _takes[uid] = item;
                CtLog.Info($"[CoopPerks] Entangled Pouch: taking {item.prefabName} out");
                EntangledStore.Take(uid);
            }
            ApplyWeights();
            _dirty = true;
        }

        private void ExpirePending()
        {
            if (_puts.Count == 0) return;
            float now = Time.unscaledTime;
            List<uint> late = null;
            foreach (var kv in _puts) if (now - kv.Value.At > 10f) (late ??= new List<uint>()).Add(kv.Key);
            if (late == null) return;
            foreach (var t in late)
            {
                var put = _puts[t];
                _puts.Remove(t);
                CtLog.Warn($"[CoopPerks] Entangled Pouch: no answer for {put.Prefab}, returning it to the bag");
                _expired.Add(t);
                Refuse(put);
            }
        }

        private void Rebuild()
        {
            _dirty = false;
            _nextCheck = Time.time + 1f;
            if (_circle == null || _inv == null) return;
            var want = new List<EntangledEntry>();
            if (EntangledStore.HaveState)
                foreach (var e in EntangledStore.View)
                {
                    if (_takes.ContainsKey(e.Uid)) continue;
                    want.Add(e);
                }
            var wantIds = new HashSet<uint>();
            foreach (var e in want) wantIds.Add(e.Uid);

            var byUid = new Dictionary<uint, Item>();
            var pending = new List<Item>();
            bool changed = false;
            Syncing++;
            try
            {
                foreach (var it in new List<Item>(_items))
                {
                    if (it == null || it.hasBeenDestroyed) { _items.Remove(it); if (it != null) { _uidOf.Remove(it); _pendingTok.Remove(it); } changed = true; continue; }
                    if (_pendingTok.ContainsKey(it)) { pending.Add(it); continue; }
                    if (_uidOf.TryGetValue(it, out uint uid) && wantIds.Contains(uid) && !byUid.ContainsKey(uid)) { byUid[uid] = it; continue; }
                    _items.Remove(it);
                    _uidOf.Remove(it);
                    Unhook(it);
                    DestroyLocal(it);
                    changed = true;
                }
                foreach (var e in want)
                {
                    if (byUid.ContainsKey(e.Uid)) continue;
                    var item = MakeItem(e.Prefab, e.Json);
                    if (item == null) continue;
                    _inv.AddItemToInventoryScreen(_circle.FromDisk(e.U, e.V), item, true, false, false);
                    _uidOf[item] = e.Uid;
                    byUid[e.Uid] = item;
                    Hook(item);
                    changed = true;
                }
                var order = new List<Item>();
                foreach (var e in want) if (byUid.TryGetValue(e.Uid, out var it)) order.Add(it);
                order.AddRange(pending);
                if (_items.Count != order.Count) changed = true;
                for (int i = 0; i < order.Count && !changed; i++) if (_items[i] != order[i]) changed = true;
                if (changed)
                {
                    _items.Clear();
                    _items.AddRange(order);
                    ApplyWeights();
                    _inv.CalculateEncumberance(false);
                }
            }
            catch (Exception e) { CtLog.Warn("[CoopPerks] Entangled Pouch sync: " + e.Message); }
            finally { Syncing--; }
        }

        private void ApplyWeights()
        {
            for (int i = 0; i < _items.Count; i++) if (_items[i] != null) WeightMult(_items[i]) = i == 0 ? 1f : 0f;
        }

        internal static Item MakeItem(string prefab, string json)
        {
            var asset = string.IsNullOrEmpty(prefab) ? null : CL_AssetManager.GetItemObjectPrefab(prefab);
            if (asset == null || asset.itemData == null) { CtLog.Warn("[CoopPerks] Entangled Pouch: unknown item " + prefab); return null; }
            Item clone = null;
            if (!string.IsNullOrEmpty(json))
            {
                try
                {
                    var parsed = JsonUtility.FromJson<Item>(json);
                    if (parsed != null)
                    {
                        clone = parsed.GetClone();
                        clone.CopyNonDataFromItemAsset(asset.itemData);
                    }
                }
                catch (Exception e) { CtLog.Debug("[CoopPerks] pouch item data: " + e.Message); clone = null; }
            }
            if (clone == null) clone = asset.itemData.GetClone();
            if (string.IsNullOrEmpty(clone.prefabName)) clone.prefabName = prefab;
            return clone;
        }

        private void ReturnToBag(string prefab, string json)
        {
            var inv = Inventory.instance;
            var item = MakeItem(prefab, json);
            if (inv == null || item == null) return;
            Syncing++;
            try
            {
                var at = _circle != null ? _circle.PushOut(_circle.Centre) : new Vector3(0f, 0f, 1f);
                inv.AddItemToInventoryScreen(at, item, true, false, true);
            }
            catch (Exception e) { CtLog.Warn("[CoopPerks] pouch return: " + e.Message); }
            finally { Syncing--; }
        }

        private static void DestroyLocal(Item item)
        {
            if (item == null || item.hasBeenDestroyed) return;
            Syncing++;
            try { item.Destroy(); }
            catch (Exception e) { CtLog.Debug("[CoopPerks] pouch item destroy: " + e.Message); }
            finally { Syncing--; }
        }

        private static bool InAHand(Item item)
        {
            var inv = Inventory.instance;
            if (inv?.itemHands != null) foreach (var h in inv.itemHands) if (h?.currentItem == item) return true;
            return false;
        }

        private static void DestroyTaken(Item item)
        {
            var inv = Inventory.instance;
            if (inv?.itemHands != null)
                for (int h = 0; h < inv.itemHands.Length; h++)
                    if (inv.itemHands[h]?.currentItem == item) { inv.DestroyItemInHand(h); return; }
            DestroyLocal(item);
        }

        internal void MarkDirty() => _dirty = true;

        internal bool IsMirror(Item item) => item != null && _items.Contains(item);

        internal IEnumerable<Item> Mirrors => _items;

        public override void OnDestroy(Perk p)
        {
            Teardown();
            if (Local == this) Local = null;
            base.OnDestroy(p);
        }

        public override string GetCounterString()
        {
            if (_circle == null) return "";
            return _items.Count + "/" + EntangledStore.Capacity;
        }
    }

    internal sealed class PouchCircle
    {
        private const float ShellRadius = 1.6f;
        private const float BackRadius = 1.68f;
        private const float SizePerBag = 0.22f;
        private const float RimGap = 3f;
        private const float SizeBoost = 1.5f;
        internal const float KeepInside = 0.8f;
        private const float PocketGap = 14f;

        private static Sprite _sprite;

        private readonly Transform _root;
        private readonly Bag_Handler _bag;
        private readonly Vector3 _axis;
        private readonly float _bagAngle;
        private readonly GameObject _go;
        private readonly SpriteRenderer _sr;
        private Vector3 _dir = Vector3.forward;
        private float _angle;
        private Vector3 _right = Vector3.right, _up = Vector3.up;

        internal int Capacity { get; private set; }
        internal float Radius { get; private set; }
        internal Vector3 Centre => _dir * ShellRadius;
        internal bool Alive => _go != null;

        internal PouchCircle(Transform root, Bag_Handler bag, Vector3 locator)
        {
            _root = root;
            _bag = bag;
            _axis = locator.sqrMagnitude > 1e-4f ? locator.normalized : Vector3.forward;
            _bagAngle = BagAngle(root, bag, _axis);
            _go = new GameObject("CT_EntangledPouchCircle");
            _go.layer = bag.backgroundCircle != null ? bag.backgroundCircle.gameObject.layer : root.gameObject.layer;
            _go.transform.SetParent(root, false);
            _sr = _go.AddComponent<SpriteRenderer>();
            _sr.sprite = CircleSprite();
            var shader = Shader.Find("Sprites/Default");
            if (shader != null) _sr.sharedMaterial = new Material(shader);
            if (bag.backgroundCircle != null)
            {
                _sr.sortingLayerID = bag.backgroundCircle.sortingLayerID;
                _sr.sortingOrder = bag.backgroundCircle.sortingOrder;
            }
        }

        private static float BagAngle(Transform root, Bag_Handler bag, Vector3 axis)
        {
            var bc = bag.backgroundCircle;
            if (bc == null) return 33f;
            var rim = bag.transform.TransformPoint(bc.transform.localPosition + Vector3.right * Mathf.Abs(bag.backgroundCircleSize));
            var eye = bag.bagCamera != null ? root.InverseTransformPoint(bag.bagCamera.transform.position) : Vector3.zero;
            float a = Vector3.Angle(root.InverseTransformPoint(rim) - eye, axis);
            return a > 5f && a < 80f ? a : 33f;
        }

        internal string Describe() => $"capacity {Capacity}, radius {Radius:0.0} deg, bag {_bagAngle:0.0} deg, at {_angle:0} degrees, centre {Centre}";

        private static Vector3 Tilt(Vector3 from, Vector3 toward, float degrees)
        {
            var ax = Vector3.Cross(from, toward);
            if (ax.sqrMagnitude < 1e-6f) return from;
            return (Quaternion.AngleAxis(degrees, ax.normalized) * from).normalized;
        }

        internal void Resize(int capacity, List<Vector3> taken)
        {
            Capacity = Mathf.Max(1, capacity);
            Radius = _bagAngle * SizePerBag * SizeBoost * Mathf.Sqrt(Capacity / 5f);
            Place(taken);
            var right = Vector3.Cross(Vector3.up, _dir);
            if (right.sqrMagnitude < 1e-4f) right = Vector3.right;
            _right = right.normalized;
            _up = Vector3.Cross(_dir, _right).normalized;
            Face();
        }

        private bool _placed;
        private Vector3 _flat;
        private float _extra;

        private void Place(List<Vector3> taken)
        {
            if (_placed)
            {
                _dir = Tilt(_axis, _axis + _flat, _bagAngle + Radius + RimGap + _extra);
                return;
            }
            var want = new Vector3(Aspect(), 1f, 0f).normalized;
            Vector3 best = Tilt(_axis, _axis + want, _bagAngle + Radius + RimGap);
            Vector3 bestFlat = want;
            float bestExtra = 0f, bestScore = float.MinValue;
            _angle = 45f;
            float big = _bagAngle * SizePerBag * SizeBoost * Mathf.Sqrt(11f / 5f);
            foreach (float extra in new[] { 0f, 4f, 8f, 12f, 16f, 20f })
                for (int a = 0; a < 360; a += 5)
                {
                    var flat = new Vector3(Mathf.Cos(a * Mathf.Deg2Rad), Mathf.Sin(a * Mathf.Deg2Rad), 0f);
                    var d = Tilt(_axis, _axis + flat, _bagAngle + Radius + RimGap + extra);
                    var dBig = Tilt(_axis, _axis + flat, _bagAngle + big + RimGap + extra);
                    float overlap = 0f;
                    foreach (var t in taken) overlap = Mathf.Max(overlap, Radius + PocketGap - Vector3.Angle(d, t));
                    float off = Mathf.Max(OffScreen(d, Radius), OffScreen(dBig, big) * 0.5f);
                    float score = Vector3.Dot(flat, want) - extra * 0.01f - Mathf.Max(0f, overlap) * 0.2f - off * 20f;
                    if (score > bestScore) { bestScore = score; best = d; bestFlat = flat; bestExtra = extra; _angle = a; }
                }
            _dir = best;
            _flat = bestFlat;
            _extra = bestExtra;
            _placed = true;
        }

        private float Aspect() => _bag.bagCamera != null && _bag.bagCamera.aspect > 0.1f ? _bag.bagCamera.aspect : 16f / 9f;

        private float OffScreen(Vector3 d, float radius)
        {
            float fov = _bag.bagCamera != null && _bag.bagCamera.fieldOfView > 1f ? _bag.bagCamera.fieldOfView : 88f;
            float ty = Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad), tx = ty * Aspect();
            var fwd = _axis;
            var right = Vector3.Cross(Vector3.up, fwd);
            if (right.sqrMagnitude < 1e-4f) right = Vector3.right;
            right.Normalize();
            var up = Vector3.Cross(fwd, right).normalized;
            var r2 = Vector3.Cross(Vector3.up, d);
            if (r2.sqrMagnitude < 1e-4f) r2 = Vector3.right;
            r2.Normalize();
            var u2 = Vector3.Cross(d, r2).normalized;
            float worst = 0f;
            for (int k = 0; k < 8; k++)
            {
                float th = k * Mathf.PI / 4f;
                var e = Tilt(d, d + r2 * Mathf.Cos(th) + u2 * Mathf.Sin(th), radius);
                float z = Vector3.Dot(e, fwd);
                if (z <= 0.01f) return 10f;
                float vx = 0.5f + Vector3.Dot(e, right) / z / (2f * tx);
                float vy = 0.5f + Vector3.Dot(e, up) / z / (2f * ty);
                worst = Mathf.Max(worst, Mathf.Max(Mathf.Max(0.02f - vx, vx - 0.98f), Mathf.Max(0.04f - vy, vy - 0.97f)));
                if (vx > 0.34f && vx < 0.66f) worst = Mathf.Max(worst, vy - 0.82f);
            }
            return Mathf.Max(0f, worst);
        }

        internal void Face()
        {
            if (_go == null) return;
            var cam = _bag.bagCamera;
            _go.transform.localPosition = _dir * BackRadius;
            _go.transform.localScale = Vector3.one * (2f * BackRadius * Mathf.Tan(Radius * Mathf.Deg2Rad));
            if (cam != null) _go.transform.rotation = Quaternion.LookRotation(_go.transform.position - cam.transform.position, cam.transform.up);
        }

        internal Quaternion Facing(Vector3 local, Vector3 itemUp)
        {
            var eye = _bag.bagCamera != null ? _root.InverseTransformPoint(_bag.bagCamera.transform.position) : Vector3.zero;
            var camUp = _bag.bagCamera != null ? _root.InverseTransformDirection(_bag.bagCamera.transform.up) : Vector3.up;
            var look = local - eye + camUp * 0.5f;
            if (look.sqrMagnitude < 1e-6f) look = _dir;
            var up = Vector3.Lerp(camUp, Vector3.up, 0.5f);
            if (up.sqrMagnitude < 1e-6f) up = Vector3.up;
            var face = Quaternion.LookRotation(look, up);
            return itemUp.sqrMagnitude > 1e-6f ? face * Quaternion.LookRotation(itemUp) : face;
        }

        internal Vector2 ToDisk(Vector3 local)
        {
            if (local.sqrMagnitude < 1e-6f || Radius <= 0f) return Vector2.zero;
            var d = local.normalized;
            var flat = new Vector2(Vector3.Dot(d, _right), Vector3.Dot(d, _up));
            if (flat.sqrMagnitude < 1e-8f) return Vector2.zero;
            return flat.normalized * Mathf.Min(Vector3.Angle(d, _dir) / Radius, 1f);
        }

        internal Vector3 FromDisk(float u, float v)
        {
            var flat = new Vector2(u, v);
            float m = Mathf.Min(flat.magnitude, KeepInside);
            if (m < 1e-4f) return Centre;
            var o = _right * flat.x + _up * flat.y;
            return Tilt(_dir, _dir + o.normalized, m * Radius) * ShellRadius;
        }

        internal Vector3 Contain(Vector3 local, float frac)
        {
            var d = local.sqrMagnitude > 1e-6f ? local.normalized : _dir;
            float lim = Radius * frac;
            if (Vector3.Angle(d, _dir) > lim) d = Tilt(_dir, d, lim);
            return d * ShellRadius;
        }

        internal bool Inside(Vector3 local) => local.sqrMagnitude > 1e-6f && Vector3.Angle(local, _dir) < Radius * 0.85f;

        internal Vector3 PushOut(Vector3 local)
        {
            var toward = local.sqrMagnitude > 1e-6f ? local.normalized : _axis;
            if (Vector3.Angle(toward, _dir) < 0.5f) toward = _axis;
            var away = Tilt(_dir, toward, Radius + _bagAngle * 0.2f);
            if (Vector3.Angle(toward, _dir) < 0.5f || toward == _axis) away = Tilt(_dir, _axis, Radius + _bagAngle * 0.2f);
            return away * ShellRadius;
        }

        internal void Destroy()
        {
            if (_go != null) UnityEngine.Object.Destroy(_go);
        }

        private static Sprite CircleSprite()
        {
            if (_sprite != null) return _sprite;
            const int n = 256;
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, name = "CT_EntangledPouchCircle" };
            var fill = new Color(0.36f, 0.12f, 0.55f, 0.16f);
            var rim = new Color(0.62f, 0.40f, 0.80f, 0.55f);
            var px = new Color[n * n];
            float c = (n - 1) * 0.5f, r = n * 0.5f - 2f;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float d = Mathf.Sqrt((x - c) * (x - c) + (y - c) * (y - c));
                    float inside = Mathf.Clamp01(r - d + 0.5f);
                    float ring = Mathf.Clamp01(1f - Mathf.Abs(d - (r - 1.5f)) / 1.5f);
                    var col = Color.Lerp(fill, rim, ring);
                    col.a *= inside;
                    px[y * n + x] = col;
                }
            tex.SetPixels(px);
            tex.Apply(false, true);
            _sprite = Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), n);
            _sprite.name = "CT_EntangledPouchCircle";
            UnityEngine.Object.DontDestroyOnLoad(tex);
            return _sprite;
        }
    }

    [HarmonyPatch(typeof(Inventory.Pouch), nameof(Inventory.Pouch.CanAddItemToPouch))]
    internal static class Patch_Pouch_CanAddItemToPouch_Entangled
    {
        private static bool Prefix(Item item, ref bool __result)
        {
            var l = PerkModule_EntangledPouch.Local;
            if (l == null || !l.IsMirror(item)) return true;
            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(Inventory), "PushItemsApart")]
    internal static class Patch_Inventory_PushItemsApart_Entangled
    {
        private static void Prefix(Inventory __instance, out List<Item> __state)
        {
            __state = null;
            var l = PerkModule_EntangledPouch.Local;
            if (l == null || __instance.bagItems == null) return;
            foreach (var it in l.Mirrors)
            {
                if (it == null || !__instance.bagItems.Remove(it)) continue;
                (__state ??= new List<Item>()).Add(it);
            }
        }

        private static Exception Finalizer(Inventory __instance, List<Item> __state, Exception __exception)
        {
            if (__state != null && __instance.bagItems != null)
                foreach (var it in __state) if (!__instance.bagItems.Contains(it)) __instance.bagItems.Add(it);
            if (__exception == null) PerkModule_EntangledPouch.Local?.AfterPushApart(__instance);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(ENT_Player.SaveData), nameof(ENT_Player.SaveData.SaveDataIntoClass))]
    internal static class Patch_PlayerSave_SkipEntangled
    {
        private struct Hidden { public Inventory Inv; public List<Item> Items; }

        [ThreadStatic] internal static int Saving;

        internal static void StripMirrors(Inventory inv)
        {
            var l = PerkModule_EntangledPouch.Local;
            if (l == null || inv == null || inv.bagItems == null) return;
            foreach (var it in l.Mirrors) inv.bagItems.Remove(it);
        }

        private static void Prefix(out Hidden __state)
        {
            __state = default;
            Saving++;
            var l = PerkModule_EntangledPouch.Local;
            var inv = Inventory.instance;
            if (l == null || inv == null) return;
            var items = new List<Item>(l.Mirrors);
            StripMirrors(inv);
            __state = new Hidden { Inv = inv, Items = items };
        }

        private static Exception Finalizer(Exception __exception, Hidden __state)
        {
            if (Saving > 0) Saving--;
            if (__state.Inv != null)
                foreach (var it in __state.Items) if (it != null && !it.hasBeenDestroyed && !__state.Inv.bagItems.Contains(it)) __state.Inv.bagItems.Add(it);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(Inventory), nameof(Inventory.RescanInventory))]
    internal static class Patch_Inventory_Rescan_SkipEntangled
    {
        private static void Postfix(Inventory __instance)
        {
            if (Patch_PlayerSave_SkipEntangled.Saving > 0) Patch_PlayerSave_SkipEntangled.StripMirrors(__instance);
        }
    }

    [HarmonyPatch(typeof(ENT_Player.SaveData), nameof(ENT_Player.SaveData.LoadDataIntoPlayer))]
    internal static class Patch_PlayerLoad_KeepEntangled
    {
        private static void Prefix(out bool __state)
        {
            __state = PerkModule_EntangledPouch.Local != null;
            if (__state) PerkModule_EntangledPouch.Syncing++;
        }

        private static Exception Finalizer(Exception __exception, bool __state)
        {
            if (__state)
            {
                PerkModule_EntangledPouch.Syncing--;
                PerkModule_EntangledPouch.Local?.MarkDirty();
            }
            return __exception;
        }
    }
}
