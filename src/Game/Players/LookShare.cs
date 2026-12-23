using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using BepInEx.Configuration;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    [NetMessage(MsgIds.PlayersBase + 66, RateLimit = 20)]
    public struct LookOfferMsg : INetMessage
    {
        public LookKind Kind;
        public string Id;
        public string Hash;
        public int Size;

        public void Write(BitWriter w) { w.WriteBits((uint)Kind, 2); w.WriteString(Id ?? "", 64); w.WriteString(Hash ?? "", 32); w.WriteVarUInt((uint)Mathf.Max(0, Size)); }
        public void Read(BitReader r)
        {
            uint k = r.ReadBits(2);
            if (k > (uint)LookKind.Character) r.MarkOverflow();
            Kind = (LookKind)Mathf.Min((int)k, (int)LookKind.Character);
            Id = r.ReadString(64); Hash = r.ReadString(32); Size = (int)Mathf.Min(r.ReadVarUInt(), int.MaxValue);
        }
    }

    [NetMessage(MsgIds.PlayersBase + 67, RateLimit = 20)]
    public struct LookRequestMsg : INetMessage
    {
        public LookKind Kind;
        public string Id;
        public string Hash;

        public void Write(BitWriter w) { w.WriteBits((uint)Kind, 2); w.WriteString(Id ?? "", 64); w.WriteString(Hash ?? "", 32); }
        public void Read(BitReader r)
        {
            uint k = r.ReadBits(2);
            if (k > (uint)LookKind.Character) r.MarkOverflow();
            Kind = (LookKind)Mathf.Min((int)k, (int)LookKind.Character);
            Id = r.ReadString(64); Hash = r.ReadString(32);
        }
    }

    [NetMessage(MsgIds.PlayersBase + 68, RateLimit = 20)]
    public struct LookBeginMsg : INetMessage
    {
        public uint Transfer;
        public LookKind Kind;
        public string Id;
        public string Hash;
        public int Size;
        public int Count;

        public void Write(BitWriter w)
        {
            w.WriteVarUInt(Transfer); w.WriteBits((uint)Kind, 2); w.WriteString(Id ?? "", 64); w.WriteString(Hash ?? "", 32);
            w.WriteVarUInt((uint)Mathf.Max(0, Size)); w.WriteVarUInt((uint)Mathf.Max(0, Count));
        }

        public void Read(BitReader r)
        {
            Transfer = r.ReadVarUInt();
            uint k = r.ReadBits(2);
            if (k > (uint)LookKind.Character) r.MarkOverflow();
            Kind = (LookKind)Mathf.Min((int)k, (int)LookKind.Character);
            Id = r.ReadString(64); Hash = r.ReadString(32);
            Size = (int)Mathf.Min(r.ReadVarUInt(), int.MaxValue); Count = (int)Mathf.Min(r.ReadVarUInt(), int.MaxValue);
        }
    }

    [NetMessage(MsgIds.PlayersBase + 69, RateLimit = 3000)]
    public struct LookChunkMsg : INetMessage
    {
        public uint Transfer;
        public ushort Index;
        public ushort Count;
        public byte[] Data;

        public void Write(BitWriter w) { w.WriteVarUInt(Transfer); w.WriteVarUInt(Index); w.WriteVarUInt(Count); w.WriteBlob(Data); }
        public void Read(BitReader r) { Transfer = r.ReadVarUInt(); Index = (ushort)r.ReadVarUInt(); Count = (ushort)r.ReadVarUInt(); Data = r.ReadBlob(LookShare.ChunkSize); }
    }

    public sealed class LookShareModule : CtModule
    {
        public override string Name => "LookShare";
        public override int Order => 11;

        public override void Init() => LookShare.Init();
        public override void Update() => LookShare.Update();
        public override void OnSessionStarted() => LookShare.ForceResend();
        public override void OnSessionEnded(string reason) => LookShare.Reset();
        public override void OnPeerJoined(NetPeerInfo peer) => LookShare.ForceResend();
        public override void OnPeerLeft(NetPeerInfo peer) => LookShare.PeerLeft(peer.Id);
    }

    internal static class LookShare
    {
        public const int ChunkSize = 16 * 1024;
        private const int ChunksPerFrame = 4;
        private const float OfferRefresh = 10f;
        private const float IncomingTimeout = 90f;
        private const float RetryAfter = 30f;
        private const int MaxTries = 3;

        public static ConfigEntry<bool> Share, Accept, AcceptCharacters;

        private sealed class Pack
        {
            public LookKind Kind;
            public string Id, Dir, Hash, Error;
            public byte[] Blob;
            public Task Work;
        }

        private sealed class Outgoing
        {
            public byte Peer;
            public uint Transfer;
            public List<byte[]> Chunks;
            public int Next;
            public Pack Pack;
        }

        private sealed class Incoming
        {
            public uint Transfer;
            public LookKind Kind;
            public string Id, Hash;
            public float Started;
            public readonly ChunkAssembler Assembler = new ChunkAssembler { MaxChunkSize = ChunkSize };
        }

        private sealed class Want
        {
            public int Tries;
            public float NextTry;
            public bool Done;
            public byte From;
        }

        private static readonly HashSet<string> _logged = new HashSet<string>();
        private static readonly Dictionary<string, Pack> _packs = new Dictionary<string, Pack>();
        private static readonly Dictionary<byte, Queue<Pack>> _queued = new Dictionary<byte, Queue<Pack>>();
        private static readonly Dictionary<byte, Outgoing> _out = new Dictionary<byte, Outgoing>();
        private static readonly Dictionary<byte, Incoming> _in = new Dictionary<byte, Incoming>();
        private static readonly Dictionary<string, Want> _wants = new Dictionary<string, Want>();
        private static readonly List<Pack> _offers = new List<Pack>();
        private static readonly List<byte> _peers = new List<byte>();
        private static readonly Dictionary<string, string> _handDirs = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> _voiceDirs = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly List<Cosmetic_HandItem> _hands = new List<Cosmetic_HandItem>();
        private static string _sentOffers;
        private static float _nextOffer, _nextScan, _nextCheck;
        private static uint _transfers;
        private static int _loaded;

        public static string ReceivedRoot => Path.Combine(BepInEx.Paths.CachePath, "ClimbTogether", "received");

        public static void Init()
        {
            Share = ConfigKeys.Bind(ConfigKeys.Players, "ShareCustomLooks", true,
                "Send your custom hand cosmetic, voice and character to other players who do not have them, for the session only.");
            Accept = ConfigKeys.Bind(ConfigKeys.Players, "AcceptCustomCosmetics", true,
                "Receive other players' custom hand cosmetics and voices you do not have. They are kept for the session only and never added to your cosmetics.");
            AcceptCharacters = ConfigKeys.Bind(ConfigKeys.Players, "AcceptCustomCharacters", true,
                "Receive other players' custom characters you do not have, for the session only. Turn this off in lobbies with strangers: a character is a Unity asset bundle.");
            Net.On<LookOfferMsg>(OnOffer);
            Net.On<LookRequestMsg>(OnRequest);
            Net.On<LookBeginMsg>(OnBegin);
            Net.On<LookChunkMsg>(OnChunk);
            Diagnostics.Register("Look share", Describe);
            DeleteReceived();
        }

        public static void ForceResend() => _sentOffers = null;

        public static void Reset()
        {
            _out.Clear();
            _queued.Clear();
            _in.Clear();
            _wants.Clear();
            _sentOffers = null;
            CosmeticAssets.ClearExtra();
            _hands.Clear();
            PlayerSounds.ClearReceived();
            CharacterLibrary.RemoveReceived();
            DeleteReceived();
        }

        public static void PeerLeft(byte peer)
        {
            _out.Remove(peer);
            _queued.Remove(peer);
            _in.Remove(peer);
        }

        public static void Update()
        {
            Pump();
            if (!Net.Active) return;
            try
            {
                TickOffers();
                TickSends();
                TickWants();
            }
            catch (Exception e) { CtLog.Debug("[Looks] " + e.Message); }
        }

        private static string Key(LookKind kind, string id) => (int)kind + ":" + id;

        private static void TickOffers()
        {
            float now = Time.unscaledTime;
            if (!Share.Value || now < _nextCheck && _sentOffers != null) return;
            _nextCheck = now + 1f;
            _offers.Clear();
            Offer(LookKind.Character, CharacterChoice.LocalId);
            for (int i = 0; i < 2; i++)
            {
                try { Offer(LookKind.Hand, CL_CosmeticManager.GetCosmeticInHand(i)?.cosmeticInfo?.id); } catch { }
            }
            try
            {
                var voices = CL_CosmeticManager.GetActiveVoiceCosmetics();
                if (voices != null) foreach (var v in voices) Offer(LookKind.Voice, v?.cosmeticInfo?.id);
            }
            catch { }
            var sig = new System.Text.StringBuilder();
            foreach (var p in _offers)
            {
                if (p.Work != null && !p.Work.IsCompleted) return;
                sig.Append(Key(p.Kind, p.Id)).Append('=').Append(p.Hash).Append(';');
            }
            string s = sig.ToString();
            if (s == _sentOffers && now < _nextOffer) return;
            foreach (var p in _offers)
                if (_logged.Add(Key(p.Kind, p.Id) + "@" + p.Hash))
                    CtLog.Info(p.Blob != null
                        ? $"[Looks] sharing my {p.Kind.ToString().ToLowerInvariant()} {p.Id} ({p.Blob.Length / 1024} KB) with players who do not have it"
                        : $"[Looks] cannot share my {p.Kind.ToString().ToLowerInvariant()} {p.Id}: {p.Error}");
            _sentOffers = s;
            _nextOffer = now + OfferRefresh;
            foreach (var p in _offers)
                if (p.Blob != null) Net.Send(new LookOfferMsg { Kind = p.Kind, Id = p.Id, Hash = p.Hash, Size = p.Blob.Length }, Target.Others, Delivery.Reliable);
        }

        private static void Offer(LookKind kind, string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 64) return;
            string key = Key(kind, id);
            if (!_packs.TryGetValue(key, out var pack))
            {
                string dir = FolderOf(kind, id, out var only);
                if (dir == null) return;
                pack = new Pack { Kind = kind, Id = id, Dir = dir };
                _packs[key] = pack;
                pack.Work = Task.Run(() =>
                {
                    try
                    {
                        pack.Blob = LookPack.Build(kind, dir, only, out string error);
                        pack.Error = error;
                        if (pack.Blob != null) pack.Hash = LookPack.Hash(pack.Blob);
                    }
                    catch (Exception e) { pack.Error = e.Message; pack.Blob = null; }
                });
            }
            if (!_offers.Contains(pack)) _offers.Add(pack);
        }

        private static string FolderOf(LookKind kind, string id, out List<string> only)
        {
            only = null;
            if (kind == LookKind.Character)
            {
                string dir = CharacterLibrary.DirOf(id, out string bundle);
                if (dir == null) return null;
                only = new List<string> { "character.json", bundle };
                return dir;
            }
            ScanCosmeticFolders();
            var map = kind == LookKind.Hand ? _handDirs : _voiceDirs;
            return map.TryGetValue(id, out string found) ? found : null;
        }

        private static void ScanCosmeticFolders()
        {
            if (Time.unscaledTime < _nextScan) return;
            _nextScan = Time.unscaledTime + 30f;
            _handDirs.Clear();
            _voiceDirs.Clear();
            string root;
            try { root = CosmeticUtilities.GetCosmeticFolderPath(); }
            catch (Exception e) { CtLog.Debug("[Looks] cosmetic folder: " + e.Message); return; }
            Scan(Path.Combine(root, "Hands"), "cosmetic-handitem-settings.json", _handDirs);
            Scan(Path.Combine(root, "Voices"), "cosmetic-voice-settings.json", _voiceDirs);
        }

        private static void Scan(string root, string json, Dictionary<string, string> into)
        {
            if (!Directory.Exists(root)) return;
            foreach (string dir in Directory.GetDirectories(root))
            {
                string file = Path.Combine(dir, json);
                if (!File.Exists(file)) continue;
                try
                {
                    var o = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(file));
                    string id = (string)o["id"];
                    if (!string.IsNullOrEmpty(id) && !into.ContainsKey(id)) into[id] = dir;
                }
                catch (Exception e) { CtLog.Debug($"[Looks] {file}: {e.Message}"); }
            }
        }

        private static bool Have(LookKind kind, string id)
        {
            switch (kind)
            {
                case LookKind.Character: return CharacterLibrary.Has(id);
                case LookKind.Voice: return PlayerSounds.HasVoice(id);
                default: return CosmeticAssets.HasHand(id);
            }
        }

        private static bool Accepts(LookKind kind) => kind == LookKind.Character ? AcceptCharacters.Value : Accept.Value;

        private static void OnOffer(LookOfferMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || string.IsNullOrEmpty(m.Id) || string.IsNullOrEmpty(m.Hash)) return;
            if (m.Kind == LookKind.Character && !CharacterLibrary.IsValidId(m.Id)) return;
            if (!Accepts(m.Kind) || Have(m.Kind, m.Id)) return;
            if (m.Size <= 0 || m.Size > LookPack.MaxBytes(m.Kind))
            {
                CtLog.Info($"[Looks] peer {ctx.Sender} offers {m.Kind.ToString().ToLowerInvariant()} {m.Id} of {m.Size / 1024} KB, over the {LookPack.MaxBytes(m.Kind) >> 20} MB limit; not taking it");
                return;
            }
            string key = Key(m.Kind, m.Id) + "@" + m.Hash;
            if (!_wants.TryGetValue(key, out var want)) _wants[key] = want = new Want();
            want.From = ctx.Sender;
            if (want.Done || want.Tries >= MaxTries || Time.unscaledTime < want.NextTry) return;
            if (_in.ContainsKey(ctx.Sender)) return;
            want.Tries++;
            want.NextTry = Time.unscaledTime + RetryAfter;
            CtLog.Info($"[Looks] asking peer {ctx.Sender} for {m.Kind.ToString().ToLowerInvariant()} {m.Id} ({m.Size / 1024} KB)");
            Net.Send(new LookRequestMsg { Kind = m.Kind, Id = m.Id, Hash = m.Hash }, Target.ToPeer(ctx.Sender), Delivery.Reliable);
        }

        private static void TickWants()
        {
            float now = Time.unscaledTime;
            _peers.Clear();
            foreach (var kv in _in) if (now - kv.Value.Started > IncomingTimeout) _peers.Add(kv.Key);
            foreach (byte peer in _peers)
            {
                CtLog.Warn($"[Looks] transfer of {_in[peer].Id} from peer {peer} timed out");
                _in.Remove(peer);
            }
        }

        private static void OnRequest(LookRequestMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || !Share.Value) return;
            if (!_packs.TryGetValue(Key(m.Kind, m.Id), out var pack) || pack.Blob == null || pack.Hash != m.Hash)
            {
                CtLog.Info($"[Looks] peer {ctx.Sender} asked for {m.Kind.ToString().ToLowerInvariant()} {m.Id}, which I am not sharing");
                return;
            }
            if (!_queued.TryGetValue(ctx.Sender, out var q)) _queued[ctx.Sender] = q = new Queue<Pack>();
            if (q.Contains(pack) || _out.TryGetValue(ctx.Sender, out var cur) && cur.Pack == pack) return;
            q.Enqueue(pack);
        }

        private static void TickSends()
        {
            foreach (var kv in _queued)
            {
                if (kv.Value.Count == 0 || _out.ContainsKey(kv.Key)) continue;
                var pack = kv.Value.Dequeue();
                var o = new Outgoing { Peer = kv.Key, Transfer = ++_transfers, Chunks = Chunker.Split(pack.Blob, ChunkSize), Pack = pack };
                _out[kv.Key] = o;
                CtLog.Info($"[Looks] sending {pack.Kind.ToString().ToLowerInvariant()} {pack.Id} to peer {kv.Key} ({pack.Blob.Length / 1024} KB in {o.Chunks.Count} chunks)");
                Net.Send(new LookBeginMsg { Transfer = o.Transfer, Kind = pack.Kind, Id = pack.Id, Hash = pack.Hash, Size = pack.Blob.Length, Count = o.Chunks.Count },
                    Target.ToPeer(kv.Key), Delivery.Reliable);
            }
            _peers.Clear();
            foreach (var o in _out.Values)
            {
                for (int i = 0; i < ChunksPerFrame && o.Next < o.Chunks.Count; i++, o.Next++)
                    Net.Send(new LookChunkMsg { Transfer = o.Transfer, Index = (ushort)o.Next, Count = (ushort)o.Chunks.Count, Data = o.Chunks[o.Next] }, Target.ToPeer(o.Peer), Delivery.Reliable);
                if (o.Next >= o.Chunks.Count) _peers.Add(o.Peer);
            }
            foreach (byte peer in _peers) _out.Remove(peer);
        }

        private static void OnBegin(LookBeginMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || !Accepts(m.Kind)) return;
            string key = Key(m.Kind, m.Id) + "@" + m.Hash;
            if (!_wants.TryGetValue(key, out var want) || want.Done || want.From != ctx.Sender) return;
            long max = LookPack.MaxBytes(m.Kind);
            if (m.Size <= 0 || m.Size > max || m.Count <= 0 || (long)m.Count * ChunkSize < m.Size || m.Count > max / ChunkSize + 1) return;
            var inc = new Incoming { Transfer = m.Transfer, Kind = m.Kind, Id = m.Id, Hash = m.Hash, Started = Time.unscaledTime };
            inc.Assembler.MaxTotalBytes = (int)Math.Min(max, int.MaxValue);
            inc.Assembler.MaxChunks = m.Count;
            _in[ctx.Sender] = inc;
        }

        private static void OnChunk(LookChunkMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || !_in.TryGetValue(ctx.Sender, out var inc) || inc.Transfer != m.Transfer) return;
            var res = inc.Assembler.Add(m.Transfer, m.Index, m.Count, m.Data, out var blob);
            if (res == ChunkAssembler.Result.Rejected)
            {
                CtLog.Warn($"[Looks] transfer of {inc.Id} from peer {ctx.Sender} rejected a chunk; dropping it");
                _in.Remove(ctx.Sender);
                return;
            }
            if (res != ChunkAssembler.Result.Complete) return;
            _in.Remove(ctx.Sender);
            byte sender = ctx.Sender;
            Task.Run(() => Unpack(inc, blob, sender));
        }

        private static readonly Queue<Action> _main = new Queue<Action>();

        private static void Unpack(Incoming inc, byte[] blob, byte sender)
        {
            string what = $"{inc.Kind.ToString().ToLowerInvariant()} {inc.Id}";
            try
            {
                if (LookPack.Hash(blob) != inc.Hash) { Main(() => CtLog.Warn($"[Looks] {what} from peer {sender} does not match its hash; dropped")); return; }
                var files = LookPack.Read(inc.Kind, blob, out string error);
                if (files == null) { Main(() => CtLog.Warn($"[Looks] {what} from peer {sender} refused: {error}")); return; }
                string dir = Path.Combine(ReceivedRoot, LookPack.Folder(inc.Kind), inc.Hash);
                LookPack.Write(dir, files);
                Main(() => Load(inc, dir, sender, files.Count, blob.Length));
            }
            catch (Exception e) { Main(() => CtLog.Warn($"[Looks] {what} from peer {sender}: {e.Message}")); }
        }

        private static void Main(Action a) { lock (_main) _main.Enqueue(a); }

        internal static void Pump()
        {
            while (true)
            {
                Action a;
                lock (_main) { if (_main.Count == 0) return; a = _main.Dequeue(); }
                try { a(); } catch (Exception e) { CtLog.Warn("[Looks] " + e.Message); }
            }
        }

        private static void Load(Incoming inc, string dir, byte sender, int files, int bytes)
        {
            string key = Key(inc.Kind, inc.Id) + "@" + inc.Hash;
            if (!_wants.TryGetValue(key, out var want)) return;
            if (Have(inc.Kind, inc.Id)) { want.Done = true; return; }
            string what = $"{inc.Kind.ToString().ToLowerInvariant()} {inc.Id}";
            bool ok;
            switch (inc.Kind)
            {
                case LookKind.Character: ok = CharacterLibrary.AddReceived(dir, inc.Id); break;
                case LookKind.Voice: ok = LoadVoice(dir, inc.Id); break;
                default: ok = LoadHand(dir, inc.Id); break;
            }
            want.Done = ok;
            if (!ok) { CtLog.Warn($"[Looks] {what} from peer {sender} did not load"); return; }
            _loaded++;
            CtLog.Info($"[Looks] received {what} from peer {sender} ({files} files, {bytes / 1024} KB), for this session only");
            if (inc.Kind == LookKind.Character)
                foreach (var rp in RemotePlayers.All.Values)
                    if (rp.Avatar != null && string.Equals(rp.Character, inc.Id, StringComparison.OrdinalIgnoreCase)) rp.Avatar.ReloadCharacter();
        }

        private static bool LoadVoice(string dir, string id)
        {
            string json = Path.Combine(dir, "cosmetic-voice-settings.json");
            if (!File.Exists(json)) { CtLog.Warn("[Looks] voice " + id + " has no cosmetic-voice-settings.json"); return false; }
            var voice = Cosmetic_Voice.BuildVoiceCosmetic(dir, json);
            if (voice == null) return false;
            PlayerSounds.AddVoice(id, voice);
            return true;
        }

        private static readonly System.Reflection.MethodInfo CreateHands = AccessTools.Method(typeof(CL_CosmeticManager), "CreateHandCosmetics");
        private static readonly AccessTools.FieldRef<List<Cosmetic_HandItem>> HandList = AccessTools.StaticFieldRefAccess<List<Cosmetic_HandItem>>(AccessTools.Field(typeof(CL_CosmeticManager), "cosmeticHands"));
        private static readonly System.Reflection.FieldInfo HandDict = AccessTools.Field(typeof(CL_CosmeticManager), "cosmeticHandDict");

        private static bool LoadHand(string dir, string id)
        {
            string json = Path.Combine(dir, "cosmetic-handitem-settings.json");
            if (!File.Exists(json)) { CtLog.Warn("[Looks] hand cosmetic " + id + " has no cosmetic-handitem-settings.json"); return false; }
            if (CreateHands == null || HandList == null) { CtLog.Warn("[Looks] this game version has no hand cosmetic loader"); return false; }
            var list = HandList();
            if (list == null) return false;
            var before = new HashSet<Cosmetic_HandItem>(list);
            var dict = HandDict?.GetValue(null) as System.Collections.IDictionary;
            var keysBefore = new HashSet<object>();
            if (dict != null) foreach (var k in dict.Keys) keysBefore.Add(k);
            CreateHands.Invoke(null, new object[] { dir, new List<string> { json } });
            Cosmetic_HandItem made = null;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (before.Contains(list[i])) continue;
                if (made == null) made = list[i];
                list.RemoveAt(i);
            }
            if (dict != null)
            {
                var added = new List<object>();
                foreach (var k in dict.Keys) if (!keysBefore.Contains(k)) added.Add(k);
                foreach (var k in added) dict.Remove(k);
            }
            if (made == null) return false;
            if (made.cosmeticInfo != null && made.cosmeticInfo.id != id)
                CtLog.Info($"[Looks] hand cosmetic {id} calls itself {made.cosmeticInfo.id}; using it as {id}");
            _hands.Add(made);
            CosmeticAssets.AddExtra(made, "hand:" + id);
            return true;
        }

        private static void DeleteReceived()
        {
            try { if (Directory.Exists(ReceivedRoot)) Directory.Delete(ReceivedRoot, true); }
            catch (Exception e) { CtLog.Debug("[Looks] clearing received looks: " + e.Message); }
        }

        public static string Describe() =>
            $"look share: {_out.Count} sending, {_in.Count} receiving, {_loaded} received, wanted {_wants.Count}, sharing {(Share != null && Share.Value ? "on" : "off")}";
    }
}
