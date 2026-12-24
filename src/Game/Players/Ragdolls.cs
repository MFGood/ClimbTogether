using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal sealed class Ragdoll
    {
        public byte Peer;
        public GameObject Holder;
        public CharacterModel Model;
        public Rigidbody Core;
        public readonly List<Rigidbody> Bodies = new List<Rigidbody>();
        public readonly List<Collider> Colliders = new List<Collider>();
        public float Born, Life;
        public Vector3 Offset;
        public Vector3 Scale;
        public bool Fading;

        public bool Alive => Holder != null;
        public float Age => Time.time - Born;
        public Vector3 Center => Core != null ? Core.worldCenterOfMass : Holder != null ? Holder.transform.position : default;

        public void Destroy()
        {
            Model?.Destroy();
            Model = null;
            if (Holder != null) UnityEngine.Object.Destroy(Holder);
            Holder = null;
        }
    }

    internal static class Ragdolls
    {
        public const float RemoteLifetime = 2f;
        private const float FadeTime = 0.3f;
        private const float RecentDeath = 3f;
        private const float TotalMass = 40f;

        private static readonly List<Ragdoll> _live = new List<Ragdoll>();
        private static readonly Dictionary<byte, (string type, float at)> _died = new Dictionary<byte, (string, float)>();
        private static int _layer = -1;
        private static int _layerGround = -1;

        public static int Layer => _layer;
        public static int Count => _live.Count;

        public static bool Consumes(string type)
        {
            type = (type ?? "").Trim();
            return type.Equals("deathfloor", StringComparison.OrdinalIgnoreCase)
                || type.Equals("face", StringComparison.OrdinalIgnoreCase)
                || type.Equals(Rejoin.DeathType, StringComparison.OrdinalIgnoreCase);
        }

        public static Ragdoll ForLocal(ENT_Player p, string type, float life)
        {
            if (p == null || Consumes(type)) return null;
            RemoteAvatar avatar = null;
            try
            {
                avatar = new RemoteAvatar(Net.LocalPeer, "ragdoll");
                avatar.SetVisible(true);
                avatar.SetCharacter(CharacterChoice.LocalId);
                if (!avatar.HasModel) return null;
                Vector3 pos = p.transform.position;
                float yaw = p.transform.eulerAngles.y;
                bool crouch = false;
                try { crouch = p.IsCrouching(); } catch { }
                avatar.Apply(pos, yaw, 0f, crouch, avatar.IdleHand(0, pos, yaw, 0f), false, avatar.IdleHand(1, pos, yaw, 0f), false, 0f, null, PoseFlags.Grounded);
                var anim = avatar.Model.Animator;
                if (anim != null && anim.isActiveAndEnabled) anim.Update(0f);
                return Spawn(Net.LocalPeer, avatar, PlayerAccess.Velocity(p), life, p);
            }
            catch (Exception e) { CtLog.Warn("[Ragdoll] local ragdoll: " + e.Message); return null; }
            finally { avatar?.Destroy(); }
        }

        public static void OnRemoteDying(RemotePlayer rp)
        {
            if (rp?.Avatar == null || !rp.Avatar.Visible || !rp.Avatar.HasModel) return;
            if (_died.TryGetValue(rp.Peer, out var d) && Time.time - d.at < RecentDeath && Consumes(d.type)) return;
            Remove(rp.Peer);
            try
            {
                var r = Spawn(rp.Peer, rp.Avatar, rp.Avatar.Velocity, RemoteLifetime, ENT_Player.playerObject);
                if (r != null) CtLog.Info($"[Ragdoll] {rp.Name}: ragdoll with {r.Bodies.Count} bodies");
            }
            catch (Exception e) { CtLog.Warn($"[Ragdoll] {rp.Name}: " + e.Message); }
        }

        public static void OnDied(DiedMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            _died[ctx.Sender] = (m.Type ?? "", Time.time);
            if (!Consumes(m.Type)) return;
            foreach (var r in _live)
                if (r.Peer == ctx.Sender && r.Age < 1f) r.Life = 0f;
        }

        private static void Remove(byte peer)
        {
            for (int i = _live.Count - 1; i >= 0; i--)
                if (_live[i].Peer == peer && peer != Net.LocalPeer) { _live[i].Destroy(); _live.RemoveAt(i); }
        }

        public static void Clear()
        {
            foreach (var r in _live) r.Destroy();
            _live.Clear();
            _died.Clear();
        }

        public static void Tick()
        {
            if (_live.Count == 0) return;
            float dt = Time.deltaTime;
            Vector3 off = LevelSpace.WorldOffset();
            for (int i = _live.Count - 1; i >= 0; i--)
            {
                var r = _live[i];
                if (!r.Alive || r.Model == null || r.Model.Root == null || r.Age >= r.Life)
                {
                    r.Destroy();
                    _live.RemoveAt(i);
                    continue;
                }
                if (off != r.Offset)
                {
                    r.Holder.transform.position += off - r.Offset;
                    r.Offset = off;
                    foreach (var b in r.Bodies) if (b != null) b.position = b.transform.position;
                }
                float left = r.Life - r.Age;
                if (left < FadeTime)
                {
                    if (!r.Fading)
                    {
                        r.Fading = true;
                        foreach (var b in r.Bodies) if (b != null) b.isKinematic = true;
                    }
                    r.Model.Root.transform.localScale = r.Scale * Mathf.Clamp01(left / FadeTime);
                }
                r.Model.TickSprings(dt);
            }
        }

        private static Ragdoll Spawn(byte peer, RemoteAvatar avatar, Vector3 velocity, float life, ENT_Player local)
        {
            var model = avatar.DetachModel();
            if (model == null) return null;
            var root = model.Root;
            var holder = new GameObject("CT_Ragdoll_" + peer);
            holder.transform.SetPositionAndRotation(root.transform.position, avatar.Root.transform.rotation);

            var anim = model.Animator;
            var bones = anim != null && anim.isHuman ? Humanoid.Find(anim) : null;
            var all = root.GetComponentsInChildren<Transform>(true);
            var lp = new Vector3[all.Length];
            var lr = new Quaternion[all.Length];
            var ls = new Vector3[all.Length];
            for (int i = 0; i < all.Length; i++) { lp[i] = all[i].localPosition; lr[i] = all[i].localRotation; ls[i] = all[i].localScale; }
            if (anim != null) anim.enabled = false;
            root.transform.SetParent(holder.transform, true);
            for (int i = 1; i < all.Length; i++)
            {
                if (all[i] == null) continue;
                all[i].localPosition = lp[i]; all[i].localRotation = lr[i]; all[i].localScale = ls[i];
            }
            model.SetRenderersEnabled(true);
            model.SetFade(0);
            model.SetTint(Color.white);

            var r = new Ragdoll
            {
                Peer = peer,
                Holder = holder,
                Model = model,
                Born = Time.time,
                Life = Mathf.Max(0.1f, life),
                Offset = LevelSpace.WorldOffset(),
                Scale = root.transform.localScale,
            };
            var bounds = WorldBounds(model, root.transform.position);
            PickLayer(local, bounds.center);
            if (velocity.sqrMagnitude > 60f * 60f) velocity = velocity.normalized * 60f;
            Vector3 push = velocity - holder.transform.forward * 0.8f + Vector3.up * 0.3f;

            if (bones == null || !BuildHumanoid(r, bones, bounds, push)) BuildRigid(r, bounds, push);
            IgnorePlayers(r, local);
            _live.Add(r);
            return r;
        }

        private static Bounds WorldBounds(CharacterModel model, Vector3 fallback)
        {
            bool any = false;
            var b = new Bounds(fallback, Vector3.zero);
            foreach (var rend in model.Renderers)
            {
                if (rend == null || rend is ParticleSystemRenderer) continue;
                if (!any) { b = rend.bounds; any = true; }
                else b.Encapsulate(rend.bounds);
            }
            if (!any) b = new Bounds(fallback + Vector3.up * 0.9f, new Vector3(0.6f, 1.8f, 0.6f));
            return b;
        }

        private static void PickLayer(ENT_Player p, Vector3 at)
        {
            int playerLayer = p != null ? p.gameObject.layer : LayerMask.NameToLayer("Player");
            int ground = 0;
            int probe = playerLayer >= 0 ? ~(1 << playerLayer) : ~0;
            if (Physics.Raycast(at + Vector3.up * 0.5f, Vector3.down, out var hit, 30f, probe, QueryTriggerInteraction.Ignore)) ground = hit.collider.gameObject.layer;
            if (_layer >= 0 && _layerGround == ground) return;
            _layerGround = ground;
            int interact = p != null ? p.interactMask.value : 0;
            int pick = -1;
            int ir = LayerMask.NameToLayer("Ignore Raycast");
            if (ir >= 0 && (interact & (1 << ir)) == 0 && !Physics.GetIgnoreLayerCollision(ir, ground)) pick = ir;
            for (int l = 0; l < 32 && pick < 0; l++)
            {
                if (l == playerLayer || string.IsNullOrEmpty(LayerMask.LayerToName(l))) continue;
                if ((interact & (1 << l)) != 0 || Physics.GetIgnoreLayerCollision(l, ground)) continue;
                pick = l;
            }
            if (pick < 0) pick = ground;
            if (pick != _layer) CtLog.Info($"[Ragdoll] layer {LayerMask.LayerToName(pick)} ({pick}), ground {LayerMask.LayerToName(ground)} ({ground})");
            _layer = pick;
        }

        private static void IgnorePlayers(Ragdoll r, ENT_Player local)
        {
            int exclude = 0;
            foreach (var n in new[] { "Player", "Player Physics", "Inventory" })
            {
                int l = LayerMask.NameToLayer(n);
                if (l >= 0) exclude |= 1 << l;
            }
            if (local != null) exclude |= 1 << local.gameObject.layer;
            var mine = local != null ? local.GetComponentsInChildren<Collider>(true) : Array.Empty<Collider>();
            for (int i = 0; i < r.Colliders.Count; i++)
            {
                var c = r.Colliders[i];
                c.excludeLayers = exclude;
                foreach (var m in mine) if (m != null) Physics.IgnoreCollision(c, m, true);
                for (int j = i + 1; j < r.Colliders.Count; j++) Physics.IgnoreCollision(c, r.Colliders[j], true);
            }
        }

        private sealed class Humanoid
        {
            public Transform Hips, Chest, Head;
            public Transform LUpLeg, LLeg, LFoot, RUpLeg, RLeg, RFoot;
            public Transform LArm, LForearm, LHand, RArm, RForearm, RHand;

            public static Humanoid Find(Animator a)
            {
                Transform B(HumanBodyBones b) { try { return a.GetBoneTransform(b); } catch { return null; } }
                var h = new Humanoid
                {
                    Hips = B(HumanBodyBones.Hips),
                    Chest = B(HumanBodyBones.Chest) ?? B(HumanBodyBones.Spine),
                    Head = B(HumanBodyBones.Head),
                    LUpLeg = B(HumanBodyBones.LeftUpperLeg), LLeg = B(HumanBodyBones.LeftLowerLeg), LFoot = B(HumanBodyBones.LeftFoot),
                    RUpLeg = B(HumanBodyBones.RightUpperLeg), RLeg = B(HumanBodyBones.RightLowerLeg), RFoot = B(HumanBodyBones.RightFoot),
                    LArm = B(HumanBodyBones.LeftUpperArm), LForearm = B(HumanBodyBones.LeftLowerArm), LHand = B(HumanBodyBones.LeftHand),
                    RArm = B(HumanBodyBones.RightUpperArm), RForearm = B(HumanBodyBones.RightLowerArm), RHand = B(HumanBodyBones.RightHand),
                };
                bool ok = h.Hips != null && h.Chest != null && h.Head != null && h.LUpLeg != null && h.LLeg != null && h.RUpLeg != null && h.RLeg != null
                    && h.LArm != null && h.LForearm != null && h.RArm != null && h.RForearm != null && h.Chest != h.Hips;
                return ok ? h : null;
            }
        }

        private static bool BuildHumanoid(Ragdoll r, Humanoid h, Bounds bounds, Vector3 velocity)
        {
            var frame = r.Holder.transform;
            Vector3 right = frame.right, fwd = frame.forward, up = frame.up;
            float height = Mathf.Max(0.3f, bounds.size.y);

            var hips = Body(r, h.Hips, 2.5f);
            Box(r, h.Hips, h.Hips.position, h.LUpLeg.position, h.RUpLeg.position, h.Chest.position);
            r.Core = hips;

            var chest = Body(r, h.Chest, 2.5f);
            Box(r, h.Chest, h.Chest.position, h.LArm.position, h.RArm.position, h.Head.position);
            Joint(h.Chest, hips, right, fwd, -20f, 20f, 10f);

            var head = Body(r, h.Head, 1f);
            float headR = Mathf.Clamp((bounds.max.y - h.Head.position.y) * 0.5f, height * 0.05f, height * 0.3f);
            var sphere = h.Head.gameObject.AddComponent<SphereCollider>();
            float hs = Scale(h.Head);
            sphere.radius = headR / hs;
            sphere.center = h.Head.InverseTransformPoint(h.Head.position + up * headR * 0.9f);
            r.Colliders.Add(sphere);
            Joint(h.Head, chest, right, fwd, -40f, 25f, 25f);

            for (int side = 0; side < 2; side++)
            {
                var upLeg = side == 0 ? h.LUpLeg : h.RUpLeg;
                var leg = side == 0 ? h.LLeg : h.RLeg;
                var foot = side == 0 ? h.LFoot : h.RFoot;
                var thigh = Body(r, upLeg, 1.5f);
                Capsule(r, upLeg, leg.position, 0.3f);
                Joint(upLeg, hips, right, fwd, -20f, 70f, 30f);
                Body(r, leg, 1.5f);
                Vector3 legEnd = foot != null ? foot.position + (foot.position - leg.position) * 0.1f : leg.position + (leg.position - upLeg.position);
                Capsule(r, leg, legEnd, 0.25f);
                Joint(leg, thigh, right, fwd, -90f, 0f, 0f);

                var arm = side == 0 ? h.LArm : h.RArm;
                var forearm = side == 0 ? h.LForearm : h.RForearm;
                var hand = side == 0 ? h.LHand : h.RHand;
                var upper = Body(r, arm, 1f);
                Capsule(r, arm, forearm.position, 0.25f);
                Joint(arm, chest, up, fwd, -70f, 10f, 50f);
                Body(r, forearm, 1f);
                Vector3 armEnd = hand != null ? hand.position + (hand.position - forearm.position) * 0.3f : forearm.position + (forearm.position - arm.position);
                Capsule(r, forearm, armEnd, 0.22f);
                Joint(forearm, upper, fwd, up, -90f, 0f, 0f);
            }

            float sum = 0f;
            foreach (var b in r.Bodies) sum += b.mass;
            foreach (var b in r.Bodies)
            {
                b.mass *= TotalMass / Mathf.Max(0.01f, sum);
                b.linearVelocity = velocity;
            }
            hips.angularVelocity = right * -1.5f;
            foreach (var c in r.Colliders) SetLayer(c.gameObject);
            return true;
        }

        private static void BuildRigid(Ragdoll r, Bounds bounds, Vector3 velocity)
        {
            var frame = r.Holder.transform;
            var local = new Bounds(frame.InverseTransformPoint(bounds.center), Vector3.zero);
            Vector3 e = bounds.extents;
            for (int i = 0; i < 8; i++)
                local.Encapsulate(frame.InverseTransformPoint(bounds.center + new Vector3((i & 1) != 0 ? e.x : -e.x, (i & 2) != 0 ? e.y : -e.y, (i & 4) != 0 ? e.z : -e.z)));
            var box = r.Holder.AddComponent<BoxCollider>();
            box.center = local.center;
            box.size = Vector3.Max(local.size, Vector3.one * 0.1f);
            r.Colliders.Add(box);
            var rb = Body(r, frame, TotalMass);
            rb.linearVelocity = velocity;
            rb.angularVelocity = frame.right * -2f;
            r.Core = rb;
            SetLayer(r.Holder);
        }

        private static void SetLayer(GameObject go)
        {
            if (_layer >= 0 && go.GetComponent<Renderer>() == null) go.layer = _layer;
        }

        private static float Scale(Transform t) => Mathf.Max(1e-4f, Mathf.Abs(t.lossyScale.x));

        private static Rigidbody Body(Ragdoll r, Transform t, float mass)
        {
            var rb = t.gameObject.AddComponent<Rigidbody>();
            rb.mass = mass;
            rb.linearDamping = 0.05f;
            rb.angularDamping = 0.6f;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            rb.maxDepenetrationVelocity = 3f;
            rb.solverIterations = 12;
            rb.solverVelocityIterations = 4;
            r.Bodies.Add(rb);
            return rb;
        }

        private static void Box(Ragdoll r, Transform bone, params Vector3[] world)
        {
            var b = new Bounds(bone.InverseTransformPoint(world[0]), Vector3.zero);
            for (int i = 1; i < world.Length; i++) b.Encapsulate(bone.InverseTransformPoint(world[i]));
            Vector3 size = b.size;
            float max = Mathf.Max(size.x, Mathf.Max(size.y, size.z));
            float min = Mathf.Max(max * 0.45f, 0.02f / Scale(bone));
            size = new Vector3(Mathf.Max(size.x, min), Mathf.Max(size.y, min), Mathf.Max(size.z, min));
            var box = bone.gameObject.AddComponent<BoxCollider>();
            box.center = b.center;
            box.size = size;
            r.Colliders.Add(box);
        }

        private static void Capsule(Ragdoll r, Transform bone, Vector3 endWorld, float radiusFactor)
        {
            Vector3 end = bone.InverseTransformPoint(endWorld);
            int axis = 0;
            float best = Mathf.Abs(end.x);
            if (Mathf.Abs(end.y) > best) { axis = 1; best = Mathf.Abs(end.y); }
            if (Mathf.Abs(end.z) > best) { axis = 2; best = Mathf.Abs(end.z); }
            float len = end.magnitude;
            if (len < 1e-4f) return;
            var cap = bone.gameObject.AddComponent<CapsuleCollider>();
            cap.direction = axis;
            cap.center = end * 0.5f;
            cap.radius = len * radiusFactor;
            cap.height = len + cap.radius;
            r.Colliders.Add(cap);
        }

        private static void Joint(Transform bone, Rigidbody parent, Vector3 twistWorld, Vector3 swingWorld, float low, float high, float swing)
        {
            var j = bone.gameObject.AddComponent<CharacterJoint>();
            j.connectedBody = parent;
            j.anchor = Vector3.zero;
            j.axis = Snap(bone.InverseTransformDirection(twistWorld));
            j.swingAxis = Snap(bone.InverseTransformDirection(swingWorld));
            j.lowTwistLimit = new SoftJointLimit { limit = low };
            j.highTwistLimit = new SoftJointLimit { limit = high };
            j.swing1Limit = new SoftJointLimit { limit = swing };
            j.swing2Limit = new SoftJointLimit { limit = swing };
            j.enableProjection = true;
            j.enablePreprocessing = false;
        }

        private static Vector3 Snap(Vector3 v)
        {
            float x = Mathf.Abs(v.x), y = Mathf.Abs(v.y), z = Mathf.Abs(v.z);
            if (x >= y && x >= z) return new Vector3(Mathf.Sign(v.x), 0f, 0f);
            if (y >= z) return new Vector3(0f, Mathf.Sign(v.y), 0f);
            return new Vector3(0f, 0f, Mathf.Sign(v.z));
        }
    }
}
