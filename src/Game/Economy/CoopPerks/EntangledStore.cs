using System;
using System.Collections.Generic;
using ClimbTogether.Game.Interact;
using ClimbTogether.Game.World;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Economy.CoopPerks
{
    public struct EntangledEntry
    {
        public uint Uid; public string Prefab; public string Json; public float U, V;

        internal static float Disk(float v) => float.IsNaN(v) || float.IsInfinity(v) ? 0f : Mathf.Clamp(v, -1f, 1f);
    }

    public enum EntangledAck : byte { None, PutOk, PutRejected, TakeOk, TakeRejected }

    [NetMessage(MsgIds.EconomyBase + 24, RateLimit = 10)]
    public struct EntangledPutMsg : INetMessage
    {
        public uint Token; public string Prefab; public string Json; public float U, V;
        public void Write(BitWriter w) { w.WriteVarUInt(Token); w.WriteString(Prefab ?? "", 128); w.WriteJson(Json); w.WriteHalf(U); w.WriteHalf(V); }
        public void Read(BitReader r) { Token = r.ReadVarUInt(); Prefab = r.ReadString(128); Json = r.ReadJson(16 * 1024); U = r.ReadHalf(); V = r.ReadHalf(); }
    }

    [NetMessage(MsgIds.EconomyBase + 25, RateLimit = 10)]
    public struct EntangledTakeMsg : INetMessage
    {
        public uint Uid;
        public void Write(BitWriter w) { w.WriteVarUInt(Uid); }
        public void Read(BitReader r) { Uid = r.ReadVarUInt(); }
    }

    [NetMessage(MsgIds.EconomyBase + 26, HostOnly = true)]
    public struct EntangledStateMsg : INetMessage
    {
        public uint Seq; public ushort Capacity;
        public EntangledEntry[] Entries;
        public byte AckPeer; public EntangledAck Ack; public uint AckToken; public uint AckUid;

        public void Write(BitWriter w)
        {
            w.WriteVarUInt(Seq); w.WriteVarUInt(Capacity);
            int n = Entries == null ? 0 : Math.Min(Entries.Length, 64);
            w.WriteVarUInt((uint)n);
            for (int i = 0; i < n; i++) { w.WriteVarUInt(Entries[i].Uid); w.WriteString(Entries[i].Prefab ?? "", 128); w.WriteJson(Entries[i].Json); w.WriteHalf(Entries[i].U); w.WriteHalf(Entries[i].V); }
            w.WriteByte(AckPeer); w.WriteByte((byte)Ack); w.WriteVarUInt(AckToken); w.WriteVarUInt(AckUid);
        }

        public void Read(BitReader r)
        {
            Seq = r.ReadVarUInt(); Capacity = (ushort)Math.Min(r.ReadVarUInt(), 255u);
            uint n = Math.Min(r.ReadVarUInt(), 64u);
            Entries = new EntangledEntry[n];
            for (int i = 0; i < n && !r.Overflow; i++) Entries[i] = new EntangledEntry { Uid = r.ReadVarUInt(), Prefab = r.ReadString(128), Json = r.ReadJson(16 * 1024), U = EntangledEntry.Disk(r.ReadHalf()), V = EntangledEntry.Disk(r.ReadHalf()) };
            AckPeer = r.ReadByte(); Ack = (EntangledAck)r.ReadByte(); AckToken = r.ReadVarUInt(); AckUid = r.ReadVarUInt();
        }
    }

    internal static class EntangledStore
    {
        public const int BaseCapacity = 5;
        public const int PerOtherCarrier = 2;

        private static readonly List<EntangledEntry> _host = new List<EntangledEntry>();
        private static uint _hostSeq, _nextUid = 1, _hostRun = uint.MaxValue;
        private static int _hostCapacity = BaseCapacity;
        private static float _nextCapacityCheck;
        private static List<EntangledEntry> _pendingRestore;
        private static uint _pendingSince;

        internal static readonly List<EntangledEntry> View = new List<EntangledEntry>();
        internal static int Capacity = BaseCapacity;
        internal static uint ViewSeq;
        internal static bool HaveState;
        public static int Puts, Takes, Rejects;

        public static void Init()
        {
            Net.On<EntangledPutMsg>(OnPut);
            Net.On<EntangledTakeMsg>(OnTake);
            Net.On<EntangledStateMsg>(OnState);
        }

        public static void Reset()
        {
            _host.Clear(); _hostSeq = 0; _nextUid = 1; _hostRun = uint.MaxValue; _hostCapacity = BaseCapacity;
            View.Clear(); Capacity = BaseCapacity; ViewSeq = 0; HaveState = false;
            Puts = 0; Takes = 0; Rejects = 0;
            _pendingRestore = null;
            PerkModule_EntangledPouch.Local?.ResetView();
        }

        internal static List<EntangledEntry> Export() => new List<EntangledEntry>(_host);

        internal static void RestoreOnNextRun(List<EntangledEntry> entries)
        {
            _pendingRestore = entries;
            _pendingSince = RunLifecycle.RunId;
        }

        internal static void Tick()
        {
            if (!Net.IsHost) return;
            uint run = RunLifecycle.RunId;
            if (run != _hostRun)
            {
                if (_hostRun != uint.MaxValue && _host.Count > 0) CtLog.Info($"[CoopPerks] new run: the Entangled Pouch forgets {_host.Count} items");
                _hostRun = run;
                _host.Clear();
                if (_pendingRestore != null && run != _pendingSince)
                {
                    foreach (var e in _pendingRestore) _host.Add(new EntangledEntry { Uid = _nextUid++, Prefab = e.Prefab, Json = e.Json, U = e.U, V = e.V });
                    _pendingRestore = null;
                    CtLog.Info($"[CoopPerks] continued run: {_host.Count} items back in the Entangled Pouch");
                }
                Broadcast(Target.All, 0, EntangledAck.None, 0, 0);
            }
            if (Time.unscaledTime < _nextCapacityCheck) return;
            _nextCapacityCheck = Time.unscaledTime + 1f;
            int cap = HostCapacity();
            if (cap == _hostCapacity) return;
            CtLog.Info($"[CoopPerks] Entangled Pouch capacity {_hostCapacity} -> {cap}");
            _hostCapacity = cap;
            Broadcast(Target.All, 0, EntangledAck.None, 0, 0);
        }

        private static int HostCapacity()
        {
            int carriers = 0;
            foreach (var p in Net.Peers) if (CoopPerks.Owns(p.Id, CoopPerkIds.EntangledPouchPerk)) carriers++;
            return BaseCapacity + PerOtherCarrier * Mathf.Max(0, carriers - 1);
        }

        internal static void OnPeerJoined(byte peer)
        {
            if (!Net.IsHost) return;
            _nextCapacityCheck = 0f;
            Send(Target.ToPeer(peer), 0, EntangledAck.None, 0, 0);
        }

        internal static void OnPeerLeft(byte peer)
        {
            if (Net.IsHost) _nextCapacityCheck = 0f;
        }

        public static void Put(uint token, string prefab, string json, Vector2 disk)
        {
            var m = new EntangledPutMsg { Token = token, Prefab = prefab, Json = json, U = disk.x, V = disk.y };
            if (Net.IsHost) HostPut(Net.LocalPeer, m);
            else Net.Send(in m, Target.Host);
        }

        public static void Take(uint uid)
        {
            var m = new EntangledTakeMsg { Uid = uid };
            if (Net.IsHost) HostTake(Net.LocalPeer, m);
            else Net.Send(in m, Target.Host);
        }

        private static void OnPut(EntangledPutMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal || ctx.Sender >= NetConst.MaxPlayers) return;
            HostPut(ctx.Sender, m);
        }

        private static void OnTake(EntangledTakeMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal || ctx.Sender >= NetConst.MaxPlayers) return;
            HostTake(ctx.Sender, m);
        }

        internal static string Refusal(string prefab, Item data)
        {
            if (string.IsNullOrEmpty(prefab)) return "unknown item";
            if (PerPlayerItems.IsPerPlayer(prefab)) return "everyone gets their own " + prefab;
            var asset = CL_AssetManager.GetItemObjectPrefab(prefab);
            var item = data ?? asset?.itemData;
            if (asset == null || item == null) return "unknown item " + prefab;
            if (!item.pocketable || !asset.itemData.pocketable || !item.pouchable || !asset.itemData.pouchable) return "too large";
            if (IsMoney(item) || IsMoney(asset.itemData)) return "roaches can't be stashed";
            return null;
        }

        internal static bool IsMoney(Item it)
        {
            if (it == null) return false;
            if (it.HasTag("roach") || it.HasTag("currency")) return true;
            if (it.itemTags != null) foreach (var t in it.itemTags) if (t != null && t.IndexOf("roach", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return it.interactType == Item.InteractType.roach;
        }

        private static void HostPut(byte sender, EntangledPutMsg m)
        {
            string why = !CoopPerkConfig.Enabled ? "co-op perks are off"
                       : !CoopPerks.Owns(sender, CoopPerkIds.EntangledPouchPerk) ? "no Entangled Pouch"
                       : _host.Count >= _hostCapacity ? "the pouch is full"
                       : Refusal(m.Prefab, null);
            if (why != null)
            {
                Rejects++;
                CtLog.Info($"[CoopPerks] host: Entangled Pouch refused {m.Prefab} from #{sender}: {why}");
                Send(Target.ToPeer(sender), sender, EntangledAck.PutRejected, m.Token, 0);
                return;
            }
            uint uid = _nextUid++;
            _host.Add(new EntangledEntry { Uid = uid, Prefab = m.Prefab, Json = m.Json ?? "", U = EntangledEntry.Disk(m.U), V = EntangledEntry.Disk(m.V) });
            Puts++;
            CtLog.Info($"[CoopPerks] host: #{sender} put {m.Prefab} into the Entangled Pouch ({_host.Count}/{_hostCapacity})");
            Broadcast(Target.All, sender, EntangledAck.PutOk, m.Token, uid);
        }

        private static void HostTake(byte sender, EntangledTakeMsg m)
        {
            int at = _host.FindIndex(x => x.Uid == m.Uid);
            if (!CoopPerks.Owns(sender, CoopPerkIds.EntangledPouchPerk) || at < 0)
            {
                Rejects++;
                CtLog.Info($"[CoopPerks] host: #{sender} tried to take item {m.Uid} from the Entangled Pouch, but it is no longer there");
                Send(Target.ToPeer(sender), sender, EntangledAck.TakeRejected, 0, m.Uid);
                return;
            }
            var e = _host[at];
            _host.RemoveAt(at);
            Takes++;
            CtLog.Info($"[CoopPerks] host: #{sender} took {e.Prefab} from the Entangled Pouch ({_host.Count}/{_hostCapacity})");
            Broadcast(Target.All, sender, EntangledAck.TakeOk, 0, m.Uid);
        }

        private static EntangledStateMsg Snapshot(byte ackPeer, EntangledAck ack, uint token, uint uid)
        {
            _hostSeq++;
            return new EntangledStateMsg { Seq = _hostSeq, Capacity = (ushort)Mathf.Clamp(_hostCapacity, 0, 255), Entries = _host.ToArray(), AckPeer = ackPeer, Ack = ack, AckToken = token, AckUid = uid };
        }

        private static void Broadcast(Target t, byte ackPeer, EntangledAck ack, uint token, uint uid) => Send(t, ackPeer, ack, token, uid);

        private static void Send(Target t, byte ackPeer, EntangledAck ack, uint token, uint uid)
        {
            var m = Snapshot(ackPeer, ack, token, uid);
            bool toMe = t.Kind == TargetKind.All || (t.Kind == TargetKind.Peer && t.Peer == Net.LocalPeer);
            if (t.Kind != TargetKind.Peer || t.Peer != Net.LocalPeer) Net.Send(in m, t.Kind == TargetKind.All ? Target.Others : t);
            if (toMe) Receive(m);
        }

        private static void OnState(EntangledStateMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost || ctx.IsLocal || Net.IsHost || m.Entries == null) return;
            Receive(m);
        }

        private static void Receive(EntangledStateMsg m)
        {
            if (HaveState && m.Seq != 0 && m.Seq < ViewSeq && !Net.IsHost) return;
            ViewSeq = m.Seq;
            View.Clear();
            View.AddRange(m.Entries);
            Capacity = m.Capacity;
            HaveState = true;
            PerkModule_EntangledPouch.Local?.OnState(m);
        }

        public static string Describe()
        {
            string host = Net.IsHost ? $" host {_host.Count}/{_hostCapacity} seq {_hostSeq}" : "";
            return $"entangled view {View.Count}/{Capacity} seq {ViewSeq}{host} puts {Puts} takes {Takes} rejects {Rejects}";
        }
    }
}
