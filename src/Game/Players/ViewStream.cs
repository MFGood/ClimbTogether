using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    [NetMessage(MsgIds.PlayersBase + 57, RateLimit = 10)]
    public struct ViewWatchMsg : INetMessage
    {
        public bool On;
        public void Write(BitWriter w) => w.WriteBool(On);
        public void Read(BitReader r) => On = r.ReadBool();
    }

    public struct ViewPart
    {
        public byte Hand, Layer;
        public bool Item, Overlay, FlipX, FlipY;
        public ushort Path;
        public int Order;
        public uint Sprite;
        public Color32 Color;
        public Vector3 Pos, Scale;
        public Quaternion Rot;

        public int Key => Path | Hand << 16 | (Item ? 1 << 17 : 0);

        public void Write(BitWriter w)
        {
            w.WriteBits(Hand, 1);
            w.WriteBool(Item);
            w.WriteBool(Overlay);
            w.WriteUShort(Path);
            w.WriteBits(Layer, 5);
            w.WriteHalfVector3(Pos);
            w.WriteHalfVector3(Scale);
            ViewFrame.WriteRot(w, Rot, 12);
            w.WriteBool(Sprite != 0);
            if (Sprite == 0) return;
            w.WriteUInt(Sprite);
            w.WriteVarInt(Order);
            w.WriteBool(FlipX);
            w.WriteBool(FlipY);
            w.WriteByte(Color.r); w.WriteByte(Color.g); w.WriteByte(Color.b); w.WriteByte(Color.a);
        }

        public void Read(BitReader r)
        {
            Hand = (byte)r.ReadBits(1);
            Item = r.ReadBool();
            Overlay = r.ReadBool();
            Path = r.ReadUShort();
            Layer = (byte)r.ReadBits(5);
            Pos = r.ReadHalfVector3();
            Scale = r.ReadHalfVector3();
            Rot = ViewFrame.ReadRot(r, 12);
            if (!Finite.Ok(Pos) || !Finite.Ok(Scale)) { Pos = Vector3.zero; Scale = Vector3.zero; }
            if (!r.ReadBool()) return;
            Sprite = r.ReadUInt();
            Order = Mathf.Clamp(r.ReadVarInt(), short.MinValue, short.MaxValue);
            FlipX = r.ReadBool();
            FlipY = r.ReadBool();
            Color = new Color32(r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte());
        }
    }

    public struct ViewProp
    {
        public byte Part;
        public ushort Name;
        public bool IsColor;
        public Vector4 Value;

        public void Write(BitWriter w)
        {
            w.WriteBits(Part, 5);
            w.WriteUShort(Name);
            w.WriteBool(IsColor);
            w.WriteHalf(Value.x);
            if (!IsColor) return;
            w.WriteHalf(Value.y); w.WriteHalf(Value.z); w.WriteHalf(Value.w);
        }

        public void Read(BitReader r)
        {
            Part = (byte)r.ReadBits(5);
            Name = r.ReadUShort();
            IsColor = r.ReadBool();
            Value.x = Safe(r.ReadHalf());
            if (!IsColor) return;
            Value.y = Safe(r.ReadHalf()); Value.z = Safe(r.ReadHalf()); Value.w = Safe(r.ReadHalf());
        }

        private static float Safe(float v) => Finite.Ok(v) ? v : 0f;
    }

    public struct ViewFrame
    {
        public const int MaxParts = 28;
        public const int MaxProps = 60;
        private static readonly ViewPart[] NoParts = new ViewPart[0];

        public ushort Level;
        public Vector3 Pos;
        public Quaternion Rot;
        public float Fov, OverlayFov;
        public ViewPart[] Parts;

        public void Write(BitWriter w)
        {
            w.WriteVarUInt(Level);
            w.WriteFloat(Pos.x); w.WriteFloat(Pos.y); w.WriteFloat(Pos.z);
            WriteRot(w, Rot, 16);
            w.WriteHalf(Fov);
            w.WriteHalf(OverlayFov);
            int n = Parts != null ? Mathf.Min(Parts.Length, MaxParts) : 0;
            w.WriteBits((uint)n, 5);
            for (int i = 0; i < n; i++) Parts[i].Write(w);
        }

        public void Read(BitReader r)
        {
            Level = (ushort)r.ReadVarUInt();
            Pos = new Vector3(r.ReadFloat(), r.ReadFloat(), r.ReadFloat());
            Rot = ReadRot(r, 16);
            Fov = r.ReadHalf();
            OverlayFov = r.ReadHalf();
            int n = (int)r.ReadBits(5);
            if (n > MaxParts || !Finite.Ok(Pos) || !Finite.Ok(Fov) || !Finite.Ok(OverlayFov)) { r.MarkOverflow(); return; }
            Parts = n == 0 ? NoParts : new ViewPart[n];
            for (int i = 0; i < n && !r.Overflow; i++) Parts[i].Read(r);
        }

        internal static void WriteRot(BitWriter w, Quaternion q, int bits)
        {
            w.WriteRanged(q.x, -1f, 1f, bits); w.WriteRanged(q.y, -1f, 1f, bits);
            w.WriteRanged(q.z, -1f, 1f, bits); w.WriteRanged(q.w, -1f, 1f, bits);
        }

        internal static Quaternion ReadRot(BitReader r, int bits)
        {
            var q = new Quaternion(r.ReadRanged(-1f, 1f, bits), r.ReadRanged(-1f, 1f, bits), r.ReadRanged(-1f, 1f, bits), r.ReadRanged(-1f, 1f, bits));
            return Quaternion.Dot(q, q) < 0.5f ? Quaternion.identity : q.normalized;
        }

        public static ViewFrame Lerp(in ViewFrame a, in ViewFrame b, float t)
        {
            if (t >= 1f) return b;
            if (t <= 0f) return a;
            bool late = t >= 0.5f;
            var o = late ? b : a;
            if (a.Level == b.Level) o.Pos = Vector3.Lerp(a.Pos, b.Pos, t);
            o.Rot = Quaternion.Slerp(a.Rot, b.Rot, t);
            o.Fov = Mathf.Lerp(a.Fov, b.Fov, t);
            o.OverlayFov = Mathf.Lerp(a.OverlayFov, b.OverlayFov, t);
            var from = o.Parts ?? NoParts;
            var other = (late ? a.Parts : b.Parts) ?? NoParts;
            float k = late ? 1f - t : t;
            var parts = new ViewPart[from.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                parts[i] = from[i];
                int j = Match(other, i, from[i].Key);
                if (j < 0 || other[j].Overlay != from[i].Overlay) continue;
                parts[i].Pos = Vector3.Lerp(from[i].Pos, other[j].Pos, k);
                parts[i].Rot = Quaternion.Slerp(from[i].Rot, other[j].Rot, k);
                parts[i].Scale = Vector3.Lerp(from[i].Scale, other[j].Scale, k);
            }
            o.Parts = parts;
            return o;
        }

        private static int Match(ViewPart[] parts, int hint, int key)
        {
            if (hint < parts.Length && parts[hint].Key == key) return hint;
            for (int i = 0; i < parts.Length; i++) if (parts[i].Key == key) return i;
            return -1;
        }
    }

    [NetMessage(MsgIds.PlayersBase + 58, RateLimit = 60)]
    public struct ViewFrameMsg : INetMessage
    {
        public ViewFrame Frame;
        public ViewProp[] Props;
        public int PropCount;

        public void Write(BitWriter w)
        {
            Frame.Write(w);
            w.WriteBits((uint)PropCount, 6);
            for (int i = 0; i < PropCount; i++) Props[i].Write(w);
        }

        public void Read(BitReader r)
        {
            Frame.Read(r);
            if (r.Overflow) return;
            PropCount = (int)r.ReadBits(6);
            if (PropCount > ViewFrame.MaxProps) { r.MarkOverflow(); return; }
            Props = new ViewProp[PropCount];
            for (int i = 0; i < PropCount && !r.Overflow; i++) Props[i].Read(r);
        }
    }
}
