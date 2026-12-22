using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    public static class PseudopodSync
    {
        public const float SendHz = 6f;
        public const int ChunkBudget = 900;
        public const int MaxRizzlers = 24;
        public const int MaxRemoved = 64;
        public const float FullSeconds = 1f;
        public const float NearMeters = 80f;
        public static int SnapshotsSent, DeltasSent, ChunksSent, ChunksApplied, BallsCreated, BallsDestroyed, RizzlersSpawned;

        internal static readonly AccessTools.FieldRef<DEN_Pseudopod, FX_MetaballSystem> SystemOf = AccessTools.FieldRefAccess<DEN_Pseudopod, FX_MetaballSystem>("system");
        private static readonly System.Reflection.FieldInfo BallIdField = AccessTools.Field(typeof(FX_MetaballManager.Ball), "id");

        public static void Init() => Net.On<PseudopodNodesMsg>(OnNodes);

        internal static bool BallValid(FX_MetaballManager.Ball b)
        {
            try { return BallIdField == null || (int)BallIdField.GetValue(b) != 0; }
            catch { return true; }
        }

        private static void OnNodes(PseudopodNodesMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost || ctx.IsLocal || Net.IsHost) return;
            var n = EntityNet.Resolve(m.Id) as PseudopodNet;
            if (n == null) return;
            ChunksApplied++;
            n.Receive(m);
        }

        public static string Describe()
        {
            var sb = new System.Text.StringBuilder($"pseudopod snapshots sent {SnapshotsSent} deltas {DeltasSent} chunks {ChunksSent}, applied {ChunksApplied}, balls +{BallsCreated}/-{BallsDestroyed}, rizzlers {RizzlersSpawned}");
            foreach (var n in EntityNet.All) if (n is PseudopodNet p) sb.Append(" | ").Append(p.Describe());
            return sb.ToString();
        }
    }

    public struct PseudopodNode
    {
        public int Id;
        public Vector3 Local;
        public float Radius;
    }

    public struct PseudopodRizzler
    {
        public int NodeId;
        public byte Prefab;
        public Vector3 Local;
        public Quaternion Rot;
        public float Scale;
    }

    [NetMessage(MsgIds.EntitiesBase + 48, HostOnly = true, RateLimit = 200)]
    public struct PseudopodNodesMsg : INetMessage
    {
        public NetId Id;
        public ushort Seq;
        public byte Chunk, Chunks;
        public bool Full;
        public List<int> Removed;
        public List<PseudopodNode> Nodes;
        public List<PseudopodRizzler> Rizzlers;

        public void Write(BitWriter w)
        {
            w.WriteNetId(Id);
            w.WriteUShort(Seq);
            w.WriteByte(Chunk);
            w.WriteByte(Chunks);
            w.WriteBool(Full);
            int g = Removed?.Count ?? 0;
            w.WriteVarUInt((uint)g);
            for (int i = 0; i < g; i++) w.WriteVarUInt((uint)Mathf.Max(0, Removed[i]));
            int n = Nodes?.Count ?? 0;
            w.WriteVarUInt((uint)n);
            for (int i = 0; i < n; i++)
            {
                var x = Nodes[i];
                w.WriteVarUInt((uint)Mathf.Max(0, x.Id));
                w.WriteHalf(x.Local.x); w.WriteHalf(x.Local.y); w.WriteHalf(x.Local.z);
                w.WriteByte((byte)Mathf.Clamp(Mathf.RoundToInt(x.Radius * 40f), 0, 255));
            }
            int k = Rizzlers?.Count ?? 0;
            w.WriteVarUInt((uint)k);
            for (int i = 0; i < k; i++)
            {
                var z = Rizzlers[i];
                w.WriteVarUInt((uint)Mathf.Max(0, z.NodeId));
                w.WriteByte(z.Prefab);
                w.WriteHalf(z.Local.x); w.WriteHalf(z.Local.y); w.WriteHalf(z.Local.z);
                w.WriteRotation(z.Rot);
                w.WriteHalf(z.Scale);
            }
        }

        public void Read(BitReader r)
        {
            Id = r.ReadNetId();
            Seq = r.ReadUShort();
            Chunk = r.ReadByte();
            Chunks = r.ReadByte();
            Full = r.ReadBool();
            uint g = r.ReadVarUInt();
            if (g > PseudopodSync.MaxRemoved) { r.MarkOverflow(); return; }
            Removed = new List<int>((int)g);
            for (uint i = 0; i < g && !r.Overflow; i++) Removed.Add((int)r.ReadVarUInt());
            uint n = r.ReadVarUInt();
            if (n > 512) { r.MarkOverflow(); return; }
            Nodes = new List<PseudopodNode>((int)n);
            for (uint i = 0; i < n && !r.Overflow; i++)
                Nodes.Add(new PseudopodNode
                {
                    Id = (int)r.ReadVarUInt(),
                    Local = new Vector3(r.ReadHalf(), r.ReadHalf(), r.ReadHalf()),
                    Radius = r.ReadByte() / 40f,
                });
            uint k = r.ReadVarUInt();
            if (k > PseudopodSync.MaxRizzlers) { r.MarkOverflow(); return; }
            Rizzlers = new List<PseudopodRizzler>((int)k);
            for (uint i = 0; i < k && !r.Overflow; i++)
                Rizzlers.Add(new PseudopodRizzler
                {
                    NodeId = (int)r.ReadVarUInt(),
                    Prefab = r.ReadByte(),
                    Local = new Vector3(r.ReadHalf(), r.ReadHalf(), r.ReadHalf()),
                    Rot = r.ReadRotation(),
                    Scale = r.ReadHalf(),
                });
        }
    }

    public class PseudopodNet : EntityNet
    {
        private const int NodeBytes = 9;
        private const float Smoothing = 12f, LostAfter = 3f;

        private sealed class ClientNode
        {
            public FX_MetaballManager.Ball Ball;
            public Vector3 Cur, Tgt;
            public float CurR, TgtR;
            public ushort Seq;
            public bool Dying, Own;
        }

        private sealed class ClientRizzler
        {
            public GameObject Go;
            public Vector3 Tgt;
            public Quaternion Rot;
            public float Scale;
            public ushort Seq;
        }

        private DEN_Pseudopod _pp;
        private float _nextSend, _nextFull;
        private ushort _seq;
        private readonly List<PseudopodNode> _nodes = new List<PseudopodNode>();
        private readonly List<PseudopodRizzler> _rizzlers = new List<PseudopodRizzler>();
        private readonly Dictionary<int, PseudopodNode> _sentNodes = new Dictionary<int, PseudopodNode>();
        private readonly Dictionary<int, PseudopodRizzler> _sentRizzlers = new Dictionary<int, PseudopodRizzler>();
        private readonly HashSet<int> _alive = new HashSet<int>();
        private readonly List<int> _removed = new List<int>();
        private readonly List<byte> _near = new List<byte>();
        private readonly Stack<DEN_Pseudopod.Node> _walk = new Stack<DEN_Pseudopod.Node>();

        private readonly Dictionary<int, ClientNode> _client = new Dictionary<int, ClientNode>();
        private readonly Dictionary<int, ClientRizzler> _clientRizzlers = new Dictionary<int, ClientRizzler>();
        private bool _adopted;
        private ushort _recvSeq;
        private int _recvMask, _recvNeed;
        private float _lastRecv;
        private readonly List<int> _gone = new List<int>();

        public override bool AlwaysRelevant => true;

        protected override void OnBind() => _pp = Entity as DEN_Pseudopod;

        protected override void Update()
        {
            base.Update();
            if (_pp == null || !Net.Active || !Net.IsHost || !IsRegistered || !HasAuthority) return;
            if (Time.unscaledTime < _nextSend) return;
            _nextSend = Time.unscaledTime + 1f / PseudopodSync.SendHz;
            if (!_pp.isActiveAndEnabled || !_pp.active || Net.Peers.Count < 2) { _nextFull = 0f; return; }
            try { SendSnapshot(); }
            catch (Exception e) { CtLog.Debug($"[Entities] pseudopod snapshot {name}: {e.Message}"); }
        }

        private void SendSnapshot()
        {
            var sys = PseudopodSync.SystemOf(_pp);
            if (sys == null || _pp.originNodes == null) return;
            var root = _pp.transform;
            _nodes.Clear(); _rizzlers.Clear(); _walk.Clear();
            foreach (var o in _pp.originNodes) if (o != null) _walk.Push(o);
            while (_walk.Count > 0 && _nodes.Count < 1024)
            {
                var node = _walk.Pop();
                var def = FX_MetaballManager.BallDef(sys.system, node.metaball);
                var world = def.transform != null ? def.transform.TransformPoint(def.pos) : def.pos;
                _nodes.Add(new PseudopodNode { Id = node.id, Local = root.InverseTransformPoint(world), Radius = def.radius });
                if (node.rizzler != null && _rizzlers.Count < PseudopodSync.MaxRizzlers)
                {
                    var rt = node.rizzler.transform;
                    _rizzlers.Add(new PseudopodRizzler
                    {
                        NodeId = node.id,
                        Prefab = RizzlerIndex(node.rizzler),
                        Local = root.InverseTransformPoint(rt.position),
                        Rot = Quaternion.Inverse(root.rotation) * rt.rotation,
                        Scale = rt.localScale.x,
                    });
                }
                if (node.childNodes != null) foreach (var c in node.childNodes) if (c != null) _walk.Push(c);
            }
            bool full = Time.unscaledTime >= _nextFull;
            if (full)
            {
                _nextFull = Time.unscaledTime + PseudopodSync.FullSeconds;
                _sentNodes.Clear(); _sentRizzlers.Clear(); _removed.Clear();
            }
            else
            {
                FindNearPeers(root);
                if (_near.Count == 0) return;
                KeepChanges();
                if (_nodes.Count + _rizzlers.Count + _removed.Count == 0) return;
            }
            foreach (var x in _nodes) _sentNodes[x.Id] = x;
            foreach (var z in _rizzlers) _sentRizzlers[z.NodeId] = z;
            SendChunks(full);
        }

        private void FindNearPeers(Transform root)
        {
            _near.Clear();
            var peers = Net.Peers;
            for (int i = 0; i < peers.Count; i++)
            {
                byte id = peers[i].Id;
                if (id == Net.LocalPeer) continue;
                var p = PlayerRegistry.Get(id);
                if (p == null || (p.TargetObject == null && p.Position == Vector3.zero) || IsNear(root, p.Position)) _near.Add(id);
            }
        }

        private bool IsNear(Transform root, Vector3 world)
        {
            const float r2 = PseudopodSync.NearMeters * PseudopodSync.NearMeters;
            if ((root.position - world).sqrMagnitude <= r2) return true;
            foreach (var x in _nodes) if ((root.TransformPoint(x.Local) - world).sqrMagnitude <= r2) return true;
            return false;
        }

        private void KeepChanges()
        {
            _alive.Clear(); _removed.Clear();
            foreach (var x in _nodes) _alive.Add(x.Id);
            foreach (var id in _sentNodes.Keys) if (!_alive.Contains(id) && _removed.Count < PseudopodSync.MaxRemoved) _removed.Add(id);
            foreach (var id in _removed) { _sentNodes.Remove(id); _sentRizzlers.Remove(id); }
            _nodes.RemoveAll(x => _sentNodes.TryGetValue(x.Id, out var s) && (s.Local - x.Local).sqrMagnitude < 0.0004f && Mathf.Abs(s.Radius - x.Radius) < 0.02f);
            _rizzlers.RemoveAll(z => _sentRizzlers.TryGetValue(z.NodeId, out var s) && s.Prefab == z.Prefab && (s.Local - z.Local).sqrMagnitude < 0.0004f
                && Quaternion.Angle(s.Rot, z.Rot) < 2f && Mathf.Abs(s.Scale - z.Scale) < 0.02f);
        }

        private void SendChunks(bool full)
        {
            int perChunk = Mathf.Max(1, (ChunkBudgetFor(_rizzlers.Count) - _removed.Count * 3) / NodeBytes);
            int chunks = Mathf.Clamp((_nodes.Count + perChunk - 1) / perChunk, 1, 255);
            _seq++;
            for (int c = 0; c < chunks; c++)
            {
                int from = c * perChunk, count = Mathf.Min(perChunk, _nodes.Count - from);
                var msg = new PseudopodNodesMsg
                {
                    Id = Id, Seq = _seq, Chunk = (byte)c, Chunks = (byte)chunks, Full = full,
                    Removed = c == 0 ? new List<int>(_removed) : null,
                    Nodes = count > 0 ? _nodes.GetRange(from, count) : null,
                    Rizzlers = c == 0 ? new List<PseudopodRizzler>(_rizzlers) : null,
                };
                if (full) { Net.Send(msg, Target.Others, Delivery.Unreliable); PseudopodSync.ChunksSent++; continue; }
                foreach (var peer in _near) { Net.Send(msg, Target.ToPeer(peer), Delivery.Unreliable); PseudopodSync.ChunksSent++; }
            }
            if (full) PseudopodSync.SnapshotsSent++; else PseudopodSync.DeltasSent++;
        }

        private static int ChunkBudgetFor(int rizzlers) => PseudopodSync.ChunkBudget - rizzlers * 20;

        private byte RizzlerIndex(GameObject go)
        {
            var list = _pp.growthEndRizzlers;
            if (list == null) return 0;
            string n = go.name.Replace("(Clone)", "").Trim();
            for (int i = 0; i < list.Count; i++) if (list[i] != null && list[i].name == n) return (byte)i;
            return 0;
        }

        internal void Receive(PseudopodNodesMsg m)
        {
            if (_pp == null || HasAuthority) return;
            var sys = PseudopodSync.SystemOf(_pp);
            if (sys == null || !Adopt(sys)) return;
            if (m.Seq != _recvSeq)
            {
                short d = (short)(m.Seq - _recvSeq);
                if (d < 0 && d > -64) return;
                _recvSeq = m.Seq; _recvMask = 0; _recvNeed = m.Full ? Mathf.Min((int)m.Chunks, 31) : 0;
            }
            _lastRecv = Time.unscaledTime;
            if (m.Chunk < 31) _recvMask |= 1 << m.Chunk;
            if (m.Removed != null)
                foreach (var id in m.Removed)
                {
                    if (_client.TryGetValue(id, out var old)) old.Dying = true;
                    DropRizzler(id);
                }
            if (m.Nodes != null)
                foreach (var x in m.Nodes)
                {
                    if (!_client.TryGetValue(x.Id, out var cn))
                    {
                        var ball = FX_MetaballManager.BallCreate(sys.system);
                        if (!PseudopodSync.BallValid(ball)) continue;
                        PseudopodSync.BallsCreated++;
                        cn = new ClientNode { Ball = ball, Cur = x.Local, CurR = 0f, Own = true };
                        _client[x.Id] = cn;
                    }
                    cn.Tgt = x.Local; cn.TgtR = x.Radius; cn.Seq = m.Seq; cn.Dying = false;
                }
            if (m.Chunk == 0 && m.Rizzlers != null)
            {
                foreach (var z in m.Rizzlers) UpsertRizzler(z, m.Seq);
                if (m.Full) foreach (var kv in _clientRizzlers) if (kv.Value.Seq != m.Seq) _gone.Add(kv.Key);
                foreach (var id in _gone) DropRizzler(id);
                _gone.Clear();
            }
            if (_recvNeed > 0 && _recvMask == (1 << _recvNeed) - 1)
                foreach (var kv in _client) if (kv.Value.Seq != m.Seq) kv.Value.Dying = true;
        }

        private bool Adopt(FX_MetaballSystem sys)
        {
            if (_adopted) return true;
            if (_pp.originNodes == null || _pp.originNodes.Count == 0 || _pp.originNodes[0] == null || !PseudopodSync.BallValid(_pp.originNodes[0].metaball)) return false;
            _adopted = true;
            var root = _pp.transform;
            _walk.Clear();
            if (_pp.originNodes != null) foreach (var o in _pp.originNodes) if (o != null) _walk.Push(o);
            while (_walk.Count > 0)
            {
                var node = _walk.Pop();
                if (!_client.ContainsKey(node.id) && PseudopodSync.BallValid(node.metaball))
                {
                    var def = FX_MetaballManager.BallDef(sys.system, node.metaball);
                    var world = def.transform != null ? def.transform.TransformPoint(def.pos) : def.pos;
                    var local = root.InverseTransformPoint(world);
                    _client[node.id] = new ClientNode { Ball = node.metaball, Cur = local, Tgt = local, CurR = def.radius, TgtR = def.radius };
                }
                if (node.childNodes != null) foreach (var c in node.childNodes) if (c != null) _walk.Push(c);
            }
            CtLog.Info($"[Entities] pseudopod {name}: following the host's growth ({_client.Count} starting nodes)");
            return true;
        }

        private void UpsertRizzler(PseudopodRizzler z, ushort seq)
        {
            if (!_clientRizzlers.TryGetValue(z.NodeId, out var cr))
            {
                var list = _pp.growthEndRizzlers;
                if (list == null || list.Count == 0) return;
                var prefab = list[Mathf.Clamp(z.Prefab, 0, list.Count - 1)];
                if (prefab == null) return;
                var root = _pp.transform;
                GameObject go;
                using (Net.Suppress()) go = Instantiate(prefab, root.TransformPoint(z.Local), root.rotation * z.Rot);
                go.transform.SetParent(root, true);
                go.transform.localScale = Vector3.one * 0.0001f;
                if (go.TryGetComponent<DEN_Pseudopod.Rizzleable>(out var rz))
                {
                    try { rz.Initialize(_pp); rz.AboutToGrow(go.transform.position, 1f); }
                    catch (Exception e) { CtLog.Debug($"[Entities] pseudopod rizzler init: {e.Message}"); }
                }
                cr = new ClientRizzler { Go = go };
                _clientRizzlers[z.NodeId] = cr;
                PseudopodSync.RizzlersSpawned++;
            }
            cr.Tgt = z.Local; cr.Rot = z.Rot; cr.Scale = z.Scale; cr.Seq = seq;
        }

        private void DropRizzler(int nodeId)
        {
            if (!_clientRizzlers.TryGetValue(nodeId, out var cr)) return;
            _clientRizzlers.Remove(nodeId);
            if (cr.Go == null) return;
            if (cr.Go.TryGetComponent<DEN_Pseudopod.Rizzleable>(out var rz))
            {
                try { rz.AboutToAtrophy(cr.Go.transform.position, 0.5f); rz.Despawn(); }
                catch { Destroy(cr.Go); }
            }
            else Destroy(cr.Go);
        }

        protected override void PuppetUpdate()
        {
            if (_pp == null || !_adopted) return;
            var sys = PseudopodSync.SystemOf(_pp);
            if (sys == null) return;
            var root = _pp.transform;
            float dt = Time.deltaTime, k = 1f - Mathf.Exp(-Smoothing * dt);
            bool lost = Time.unscaledTime - _lastRecv > LostAfter;
            foreach (var kv in _client)
            {
                var cn = kv.Value;
                if (lost) cn.Dying = true;
                if (cn.Dying) cn.TgtR = 0f;
                cn.Cur = Vector3.Lerp(cn.Cur, cn.Tgt, k);
                cn.CurR = Mathf.Lerp(cn.CurR, cn.TgtR, k);
                if (cn.Dying && cn.CurR < 0.02f) { _gone.Add(kv.Key); continue; }
                FX_MetaballManager.BallXForm(sys.system, cn.Ball, null, root.TransformPoint(cn.Cur));
                FX_MetaballManager.BallRadius(sys.system, cn.Ball, cn.CurR);
            }
            foreach (var id in _gone)
            {
                FX_MetaballManager.BallDestroy(sys.system, _client[id].Ball);
                _client.Remove(id);
                PseudopodSync.BallsDestroyed++;
            }
            _gone.Clear();
            foreach (var kv in _clientRizzlers)
            {
                var cr = kv.Value;
                if (lost || cr.Go == null) { _gone.Add(kv.Key); continue; }
                var t = cr.Go.transform;
                t.position = Vector3.Lerp(t.position, root.TransformPoint(cr.Tgt), k);
                t.rotation = Quaternion.Slerp(t.rotation, root.rotation * cr.Rot, k);
                float s = Mathf.Lerp(t.localScale.x, Mathf.Max(0.0001f, cr.Scale), k);
                t.localScale = new Vector3(s, s, s);
            }
            foreach (var id in _gone) DropRizzler(id);
            _gone.Clear();
        }

        protected override void OnPuppetModeChanged(bool puppet)
        {
            if (puppet) return;
            foreach (var id in new List<int>(_clientRizzlers.Keys)) DropRizzler(id);
            var sys = _pp != null ? PseudopodSync.SystemOf(_pp) : null;
            foreach (var kv in _client)
                if (kv.Value.Own && sys != null) { FX_MetaballManager.BallDestroy(sys.system, kv.Value.Ball); PseudopodSync.BallsDestroyed++; }
            _client.Clear(); _adopted = false; _recvMask = 0; _recvNeed = 0;
        }

        internal string Describe() => $"{name}: client nodes {_client.Count}, rizzlers {_clientRizzlers.Count}, adopted {_adopted}, last seq {_recvSeq}";
    }
}
