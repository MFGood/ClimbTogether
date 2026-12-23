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
        public byte Source, Cam, Layer;
        public bool FlipX, FlipY;
        public ushort Path;
        public int Order;
        public uint Sprite;
        public Color32 Color;
        public Vector3 Pos, Scale;
        public Quaternion Rot;

        public int Key => Path | Source << 16;

        public void Write(BitWriter w)
        {
            w.WriteBits(Source, ViewRoots.SourceBits);
            w.WriteBits(Cam, 2);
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
            Source = (byte)r.ReadBits(ViewRoots.SourceBits);
            Cam = (byte)r.ReadBits(2);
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

    public enum PropKind : byte { Float, Color, Vector }

    public struct ViewProp
    {
        public byte Part;
        public ushort Name;
        public PropKind Kind;
        public Vector4 Value;

        public void Write(BitWriter w)
        {
            w.WriteBits(Part, 5);
            w.WriteUShort(Name);
            w.WriteBits((uint)Kind, 2);
            w.WriteHalf(Value.x);
            if (Kind == PropKind.Float) return;
            w.WriteHalf(Value.y); w.WriteHalf(Value.z); w.WriteHalf(Value.w);
        }

        public void Read(BitReader r)
        {
            Part = (byte)r.ReadBits(5);
            Name = r.ReadUShort();
            uint kind = r.ReadBits(2);
            if (kind > (uint)PropKind.Vector) r.MarkOverflow();
            Kind = (PropKind)Mathf.Min((int)kind, (int)PropKind.Vector);
            Value.x = Safe(r.ReadHalf());
            if (Kind == PropKind.Float) return;
            Value.y = Safe(r.ReadHalf()); Value.z = Safe(r.ReadHalf()); Value.w = Safe(r.ReadHalf());
        }

        private static float Safe(float v) => Finite.Ok(v) ? v : 0f;
    }

    public struct ViewFrame
    {
        public const int MaxParts = 28;
        public const int MaxProps = 60;
        public const int MaxPages = 4;
        private static readonly ViewPart[] NoParts = new ViewPart[0];

        public ushort Level;
        public Vector3 Pos;
        public Quaternion Rot;
        public float Fov, OverlayFov, BagFov;
        public byte Page, BagPages;
        public ViewPart[] Parts;

        public void Write(BitWriter w)
        {
            w.WriteVarUInt(Level);
            w.WriteFloat(Pos.x); w.WriteFloat(Pos.y); w.WriteFloat(Pos.z);
            WriteRot(w, Rot, 16);
            w.WriteHalf(Fov);
            w.WriteHalf(OverlayFov);
            w.WriteHalf(BagFov);
            w.WriteBits(Page, 2);
            w.WriteBits(BagPages, 2);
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
            BagFov = r.ReadHalf();
            Page = (byte)r.ReadBits(2);
            BagPages = (byte)r.ReadBits(2);
            int n = (int)r.ReadBits(5);
            if (n > MaxParts || !Finite.Ok(Pos) || !Finite.Ok(Fov) || !Finite.Ok(OverlayFov) || !Finite.Ok(BagFov)) { r.MarkOverflow(); return; }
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
            o.BagFov = Mathf.Lerp(a.BagFov, b.BagFov, t);
            var from = o.Parts ?? NoParts;
            var other = (late ? a.Parts : b.Parts) ?? NoParts;
            float k = late ? 1f - t : t;
            var parts = new ViewPart[from.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                parts[i] = from[i];
                int j = Match(other, i, from[i].Key);
                if (j < 0 || other[j].Cam != from[i].Cam) continue;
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

    [NetMessage(MsgIds.PlayersBase + 58, RateLimit = 140)]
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

    [NetMessage(MsgIds.PlayersBase + 59, RateLimit = 40)]
    public struct ViewItemsMsg : INetMessage
    {
        public string[] Prefabs;

        public void Write(BitWriter w)
        {
            int n = Prefabs?.Length ?? 0;
            w.WriteBits((uint)n, ViewRoots.SourceBits);
            for (int i = 0; i < n; i++) w.WriteString(Prefabs[i] ?? "", 64);
        }

        public void Read(BitReader r)
        {
            int n = (int)r.ReadBits(ViewRoots.SourceBits);
            if (n > ViewRoots.MaxBagItems) { r.MarkOverflow(); return; }
            Prefabs = new string[n];
            for (int i = 0; i < n && !r.Overflow; i++) Prefabs[i] = r.ReadString(64);
        }
    }

    [NetMessage(MsgIds.PlayersBase + 65, RateLimit = 200)]
    public struct ViewLookMsg : INetMessage
    {
        public const int MaxMaterials = 4, MaxTextures = 8, MaxName = 96;

        public byte Source;
        public ushort Path;
        public string Mesh;
        public string[] Materials;
        public string[] TextureProps;
        public string[] Textures;

        public int Key => Path | Source << 16;

        public void Write(BitWriter w)
        {
            w.WriteBits(Source, ViewRoots.SourceBits);
            w.WriteUShort(Path);
            w.WriteString(Mesh ?? "", MaxName);
            int n = Materials == null ? 0 : Mathf.Min(Materials.Length, MaxMaterials);
            w.WriteBits((uint)n, 3);
            for (int i = 0; i < n; i++) w.WriteString(Materials[i] ?? "", MaxName);
            int t = TextureProps == null || Textures == null ? 0 : Mathf.Min(Mathf.Min(TextureProps.Length, Textures.Length), MaxTextures);
            w.WriteBits((uint)t, 4);
            for (int i = 0; i < t; i++) { w.WriteString(TextureProps[i] ?? "", 48); w.WriteString(Textures[i] ?? "", MaxName); }
        }

        public void Read(BitReader r)
        {
            Source = (byte)r.ReadBits(ViewRoots.SourceBits);
            Path = r.ReadUShort();
            Mesh = r.ReadString(MaxName);
            int n = (int)r.ReadBits(3);
            if (n > MaxMaterials) { r.MarkOverflow(); n = 0; }
            Materials = new string[n];
            for (int i = 0; i < n; i++) Materials[i] = r.ReadString(MaxName);
            int t = (int)r.ReadBits(4);
            if (t > MaxTextures) { r.MarkOverflow(); t = 0; }
            TextureProps = new string[t];
            Textures = new string[t];
            for (int i = 0; i < t; i++) { TextureProps[i] = r.ReadString(48); Textures[i] = r.ReadString(MaxName); }
        }

        public string Signature()
        {
            var sb = new System.Text.StringBuilder(Mesh ?? "");
            if (Materials != null) foreach (string m in Materials) sb.Append('|').Append(m);
            sb.Append('#');
            for (int i = 0; TextureProps != null && i < TextureProps.Length; i++) sb.Append(TextureProps[i]).Append('=').Append(Textures[i]).Append(';');
            return sb.ToString();
        }
    }

    [NetMessage(MsgIds.PlayersBase + 60, RateLimit = 120)]
    public struct ViewTextMsg : INetMessage
    {
        public const int MaxBytes = 2000;

        public byte Source;
        public ushort Path;
        public float FontSize;
        public Vector2 Area;
        public Color32 Color;
        public string Text;

        public int Key => Path | Source << 16;

        public void Write(BitWriter w)
        {
            w.WriteBits(Source, ViewRoots.SourceBits);
            w.WriteUShort(Path);
            w.WriteHalf(FontSize);
            w.WriteHalf(Area.x); w.WriteHalf(Area.y);
            w.WriteByte(Color.r); w.WriteByte(Color.g); w.WriteByte(Color.b); w.WriteByte(Color.a);
            w.WriteString(Text ?? "", MaxBytes);
        }

        public void Read(BitReader r)
        {
            Source = (byte)r.ReadBits(ViewRoots.SourceBits);
            Path = r.ReadUShort();
            FontSize = r.ReadHalf();
            Area = new Vector2(r.ReadHalf(), r.ReadHalf());
            Color = new Color32(r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte());
            Text = r.ReadString(MaxBytes);
            if (!Finite.Ok(FontSize) || !Finite.Ok(Area.x) || !Finite.Ok(Area.y)) r.MarkOverflow();
        }
    }

    public struct ViewEffect
    {
        public byte Source, Cam, Layer, Plays;
        public ushort Path, Emitted;
        public bool Emitting;
        public Vector3 Pos, Scale;
        public Quaternion Rot;

        public int Key => Path | Source << 16;

        public void Write(BitWriter w)
        {
            w.WriteBits(Source, ViewRoots.SourceBits);
            w.WriteBits(Cam, 2);
            w.WriteBits(Layer, 5);
            w.WriteUShort(Path);
            w.WriteByte(Plays);
            w.WriteUShort(Emitted);
            w.WriteBool(Emitting);
            w.WriteHalfVector3(Pos);
            w.WriteHalfVector3(Scale);
            ViewFrame.WriteRot(w, Rot, 12);
        }

        public void Read(BitReader r)
        {
            Source = (byte)r.ReadBits(ViewRoots.SourceBits);
            Cam = (byte)r.ReadBits(2);
            Layer = (byte)r.ReadBits(5);
            Path = r.ReadUShort();
            Plays = r.ReadByte();
            Emitted = r.ReadUShort();
            Emitting = r.ReadBool();
            Pos = r.ReadHalfVector3();
            Scale = r.ReadHalfVector3();
            Rot = ViewFrame.ReadRot(r, 12);
            if (!Finite.Ok(Pos) || !Finite.Ok(Scale)) { Pos = Vector3.zero; Scale = Vector3.zero; }
        }
    }

    [NetMessage(MsgIds.PlayersBase + 61, RateLimit = 60)]
    public struct ViewEffectsMsg : INetMessage
    {
        public const int Max = 28;
        public ViewEffect[] Effects;

        public void Write(BitWriter w)
        {
            int n = Effects?.Length ?? 0;
            w.WriteBits((uint)n, 5);
            for (int i = 0; i < n; i++) Effects[i].Write(w);
        }

        public void Read(BitReader r)
        {
            int n = (int)r.ReadBits(5);
            if (n > Max) { r.MarkOverflow(); return; }
            Effects = new ViewEffect[n];
            for (int i = 0; i < n && !r.Overflow; i++) Effects[i].Read(r);
        }
    }

    public enum HudKind : byte { Image = 0, Text = 1, Raw = 2 }

    public struct HudElement
    {
        public const int MaxText = 400;

        public uint Key, Sprite;
        public HudKind Kind;
        public ushort Order;
        public Vector2 Pos, Size;
        public float Angle, Fill, FontSize;
        public Color32 Color;
        public string Text;

        public void Write(BitWriter w)
        {
            w.WriteUInt(Key);
            w.WriteBits((uint)Kind, 2);
            w.WriteUShort(Order);
            w.WriteHalf(Pos.x); w.WriteHalf(Pos.y); w.WriteHalf(Size.x); w.WriteHalf(Size.y);
            w.WriteHalf(Angle);
            w.WriteByte(Color.r); w.WriteByte(Color.g); w.WriteByte(Color.b); w.WriteByte(Color.a);
            if (Kind == HudKind.Image) { w.WriteUInt(Sprite); w.WriteRanged(Fill, 0f, 1f, 8); }
            if (Kind == HudKind.Text) { w.WriteHalf(FontSize); w.WriteString(Text ?? "", MaxText); }
        }

        public void Read(BitReader r)
        {
            Key = r.ReadUInt();
            Kind = (HudKind)r.ReadBits(2);
            Order = r.ReadUShort();
            Pos = new Vector2(r.ReadHalf(), r.ReadHalf());
            Size = new Vector2(r.ReadHalf(), r.ReadHalf());
            Angle = r.ReadHalf();
            Color = new Color32(r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte());
            if (Kind == HudKind.Image) { Sprite = r.ReadUInt(); Fill = r.ReadRanged(0f, 1f, 8); }
            if (Kind == HudKind.Text) { FontSize = r.ReadHalf(); Text = r.ReadString(MaxText); }
            if (Kind > HudKind.Raw || !Finite.Ok(Pos.x) || !Finite.Ok(Pos.y) || !Finite.Ok(Size.x) || !Finite.Ok(Size.y) || !Finite.Ok(Angle) || !Finite.Ok(FontSize)) r.MarkOverflow();
        }

        public bool Same(in HudElement o) =>
            Kind == o.Kind && Order == o.Order && Sprite == o.Sprite && Text == o.Text
            && Color.r == o.Color.r && Color.g == o.Color.g && Color.b == o.Color.b && Color.a == o.Color.a
            && Near(Pos.x, o.Pos.x) && Near(Pos.y, o.Pos.y) && Near(Size.x, o.Size.x) && Near(Size.y, o.Size.y)
            && Mathf.Abs(Angle - o.Angle) < 0.2f && Mathf.Abs(Fill - o.Fill) < 0.004f && Near(FontSize, o.FontSize);

        private static bool Near(float a, float b) => Mathf.Abs(a - b) < 0.0005f;
    }

    [NetMessage(MsgIds.PlayersBase + 62, RateLimit = 150)]
    public struct ViewHudMsg : INetMessage
    {
        public const int MaxElements = 24, MaxRemoved = 200;

        public bool Reset;
        public float Aspect;
        public uint[] Removed;
        public HudElement[] Elements;

        public void Write(BitWriter w)
        {
            w.WriteBool(Reset);
            w.WriteHalf(Aspect);
            int gone = Removed?.Length ?? 0, n = Elements?.Length ?? 0;
            w.WriteByte((byte)gone);
            for (int i = 0; i < gone; i++) w.WriteUInt(Removed[i]);
            w.WriteBits((uint)n, 5);
            for (int i = 0; i < n; i++) Elements[i].Write(w);
        }

        public void Read(BitReader r)
        {
            Reset = r.ReadBool();
            Aspect = r.ReadHalf();
            int gone = r.ReadByte();
            if (gone > MaxRemoved || !Finite.Ok(Aspect) || Aspect < 0.1f) { r.MarkOverflow(); return; }
            Removed = new uint[gone];
            for (int i = 0; i < gone && !r.Overflow; i++) Removed[i] = r.ReadUInt();
            int n = (int)r.ReadBits(5);
            if (n > MaxElements) { r.MarkOverflow(); return; }
            Elements = new HudElement[n];
            for (int i = 0; i < n && !r.Overflow; i++) Elements[i].Read(r);
        }
    }
}
