using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    [System.Flags]
    public enum PoseFlags : byte
    {
        None = 0,
        Crouch = 1 << 0,
        Sprint = 1 << 1,
        Swim = 1 << 2,
        Grounded = 1 << 3,
        Dead = 1 << 4,
        Hanging = 1 << 5,
        Spectating = 1 << 6,
        Locked = 1 << 7,
    }

    public struct HandPose
    {
        public byte State;
        public float Grip;
        public Vector3 RelPos;
        public Vector2 View;

        public bool IsGripping => State == (byte)ENT_Player.InteractType.hanging || State == (byte)ENT_Player.InteractType.hold || State == (byte)ENT_Player.InteractType.grab;
    }

    public struct PoseState
    {
        public ushort Level;
        public Vector3 Pos;
        public float Yaw;
        public float Pitch;
        public Vector3 Vel;
        public Vector2 Move;
        public PoseFlags Flags;
        public float Health;
        public float Visibility;
        public float Ascent;
        public HandPose H0, H1;
        public NetId Platform;
        public Vector3 PlatPos;
        public float PlatYaw;

        public bool OnPlatform => !Platform.IsNone;

        public bool Has(PoseFlags f) => (Flags & f) != 0;

        public void Write(BitWriter w)
        {
            w.WriteVarUInt(Level);
            w.WritePos(Pos);
            w.WriteAngle(Yaw);
            w.WriteRanged(Mathf.Clamp(Pitch, -90f, 90f), -90f, 90f, 10);
            w.WriteHalfVector3(Vel);
            w.WriteRanged(Mathf.Clamp(Move.x, -1f, 1f), -1f, 1f, 5);
            w.WriteRanged(Mathf.Clamp(Move.y, -1f, 1f), -1f, 1f, 5);
            w.WriteByte((byte)Flags);
            w.WriteRanged(Health, 0f, 1f, 7);
            w.WriteRanged(Visibility, 0f, 1f, 5);
            w.WriteFixed(Ascent, 0.1f);
            WriteHand(w, in H0);
            WriteHand(w, in H1);
            w.WriteBool(OnPlatform);
            if (OnPlatform)
            {
                Platform.Write(w);
                w.WritePos(PlatPos);
                w.WriteAngle(PlatYaw);
            }
        }

        public void Read(BitReader r)
        {
            Level = (ushort)r.ReadVarUInt();
            Pos = r.ReadPos();
            Yaw = r.ReadAngle();
            Pitch = r.ReadRanged(-90f, 90f, 10);
            Vel = r.ReadHalfVector3();
            Move = new Vector2(r.ReadRanged(-1f, 1f, 5), r.ReadRanged(-1f, 1f, 5));
            Flags = (PoseFlags)r.ReadByte();
            Health = r.ReadRanged(0f, 1f, 7);
            Visibility = r.ReadRanged(0f, 1f, 5);
            Ascent = r.ReadFixed(0.1f);
            H0 = ReadHand(r);
            H1 = ReadHand(r);
            Platform = NetId.None; PlatPos = Vector3.zero; PlatYaw = 0f;
            if (r.ReadBool())
            {
                Platform = NetId.Read(r);
                PlatPos = r.ReadPos();
                PlatYaw = r.ReadAngle();
            }
            Sanitize();
        }

        private static void WriteHand(BitWriter w, in HandPose h)
        {
            w.WriteBits(h.State, 3);
            w.WriteRanged(h.Grip, 0f, 1f, 6);
            w.WritePos(Vector3.ClampMagnitude(h.RelPos, 8f));
            w.WriteRanged(Mathf.Clamp(h.View.x, -ViewRange, ViewRange), -ViewRange, ViewRange, 8);
            w.WriteRanged(Mathf.Clamp(h.View.y, -ViewRange, ViewRange), -ViewRange, ViewRange, 8);
        }

        public const float ViewRange = 1.5f;

        private static HandPose ReadHand(BitReader r)
        {
            var h = new HandPose
            {
                State = (byte)r.ReadBits(3),
                Grip = r.ReadRanged(0f, 1f, 6),
                RelPos = r.ReadPos(),
                View = new Vector2(r.ReadRanged(-ViewRange, ViewRange, 8), r.ReadRanged(-ViewRange, ViewRange, 8)),
            };
            if (h.State > 4) h.State = 0;
            if (!Valid(h.RelPos) || h.RelPos.sqrMagnitude > 64f * 1.01f) h.RelPos = Vector3.zero;
            return h;
        }

        private void Sanitize()
        {
            if (!Valid(Pos)) Pos = Vector3.zero;
            if (OnPlatform && (!Valid(PlatPos) || float.IsNaN(PlatYaw) || float.IsInfinity(PlatYaw))) { Platform = NetId.None; PlatPos = Vector3.zero; PlatYaw = 0f; }
            if (!Valid(Vel) || Vel.sqrMagnitude > 400f * 400f) Vel = Vector3.zero;
            if (float.IsNaN(Move.x) || float.IsNaN(Move.y)) Move = Vector2.zero;
            if (float.IsNaN(Ascent) || float.IsInfinity(Ascent)) Ascent = 0f;
        }

        private static bool Valid(Vector3 v) =>
            !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) || float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z))
            && Mathf.Abs(v.x) < 1e6f && Mathf.Abs(v.y) < 1e6f && Mathf.Abs(v.z) < 1e6f;

        private const float MaxExtrapolation = 0.25f, ExtrapolationDamping = 0.12f, MaxPlatformSpeed = 10f;

        private static float Damped(float ahead) => ExtrapolationDamping * (1f - Mathf.Exp(-ahead / ExtrapolationDamping));

        public static PoseState Lerp(in PoseState a, in PoseState b, float t)
        {
            if (a.Level != b.Level) return t < 0.5f ? a : b;
            float tc = Mathf.Clamp01(t);
            var o = b;
            if (t > 1f)
            {
                float ahead = Mathf.Min((t - 1f) * LocalPlayerSync.SendInterval, MaxExtrapolation);
                o.Pos = b.Pos + b.Vel * Damped(ahead);
                o.Yaw = b.Yaw;
                if (b.OnPlatform && a.Platform == b.Platform)
                {
                    Vector3 rel = Vector3.ClampMagnitude((b.PlatPos - a.PlatPos) / LocalPlayerSync.SendInterval, MaxPlatformSpeed);
                    o.PlatPos = b.PlatPos + rel * Damped(ahead);
                }
            }
            else
            {
                o.Pos = Vector3.LerpUnclamped(a.Pos, b.Pos, t);
                o.Yaw = a.Yaw + Mathf.DeltaAngle(a.Yaw, b.Yaw) * t;
                if (a.Platform == b.Platform)
                {
                    o.PlatPos = Vector3.LerpUnclamped(a.PlatPos, b.PlatPos, t);
                    o.PlatYaw = a.PlatYaw + Mathf.DeltaAngle(a.PlatYaw, b.PlatYaw) * t;
                }
                else if (t < 0.5f) { o.Platform = a.Platform; o.PlatPos = a.PlatPos; o.PlatYaw = a.PlatYaw; }
            }
            o.Pitch = Mathf.Lerp(a.Pitch, b.Pitch, tc);
            o.Vel = Vector3.Lerp(a.Vel, b.Vel, tc);
            o.Move = Vector2.Lerp(a.Move, b.Move, tc);
            o.Flags = tc < 0.5f ? a.Flags : b.Flags;
            o.Health = Mathf.Lerp(a.Health, b.Health, tc);
            o.Visibility = Mathf.Lerp(a.Visibility, b.Visibility, tc);
            o.H0 = LerpHand(a.H0, b.H0, tc);
            o.H1 = LerpHand(a.H1, b.H1, tc);
            return o;
        }

        private static HandPose LerpHand(in HandPose a, in HandPose b, float t)
        {
            var o = t < 0.5f ? a : b;
            o.Grip = Mathf.Lerp(a.Grip, b.Grip, t);
            o.RelPos = Vector3.Lerp(a.RelPos, b.RelPos, t);
            o.View = Vector2.Lerp(a.View, b.View, t);
            return o;
        }

        public static bool SameEncoding(BitWriter scratchA, BitWriter scratchB, in PoseState a, in PoseState b)
        {
            scratchA.Reset(); scratchB.Reset();
            a.Write(scratchA); b.Write(scratchB);
            if (scratchA.BitLength != scratchB.BitLength) return false;
            var ba = scratchA.Buffer; var bb = scratchB.Buffer;
            for (int i = 0, n = scratchA.ByteLength; i < n; i++) if (ba[i] != bb[i]) return false;
            return true;
        }
    }
}
