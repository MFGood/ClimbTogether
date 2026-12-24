using System.Collections.Generic;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal struct CharacterInput
    {
        public float Speed, PlanarSpeed, VerticalSpeed, Pitch, Yaw;
        public Vector2 Move;
        public bool Grounded, OnGround, Crouch, Sprint, Swim, Hanging, Dead;
        public Vector3 GripPointL, GripPointR;
        public bool GripL, GripR;
        public int ItemL, ItemR;
    }

    internal sealed class CharacterModel
    {
        public const string AimName = "Aim";
        private const float ReloadTimeout = 4f;
        private const float JumpWindow = 0.4f;
        private const float JumpSpeed = 1f;
        private static readonly string[] GripNames = { "Target_GripL", "Target_GripR" };
        private static readonly string[] SocketNames = { "Socket_HandL", "Socket_HandR" };
        private static readonly string[] ItemAimNames = { "ItemAim_L", "ItemAim_R" };

        private sealed class Arm
        {
            public int Index;
            public Transform Upper, Lower, Hand, Socket, ItemAim;
            public Transform[] Chain;
            public Vector3[] Rest;
            public float[] Stretch;
            public Vector3 ElbowHint;
            public (Transform t, int param)[] Targets;
            public float Reach;
        }

        public string Id { get; }
        public GameObject Root { get; private set; }
        public Animator Animator => _animator;

        private readonly Animator _animator;
        private readonly Renderer[] _renderers;
        private readonly MaterialPropertyBlock _mpb = new MaterialPropertyBlock();
        private readonly Arm[] _arms = new Arm[2];
        private readonly int[] _order = { 0, 1 };
        private readonly Transform _aim;
        private readonly Transform[] _grip = new Transform[2];
        private readonly ArmStretchMode _stretchMode;
        private readonly float _maxStretch;
        private readonly bool _socketRotation;
        private readonly bool _forearmRotation;
        private enum P
        {
            Speed, PlanarSpeed, VerticalSpeed, MoveX, MoveY, Pitch, ReachL, ReachR,
            Grounded, Crouch, Sprint, Swim, Hanging, Dead, GripL, GripR, HoldL, HoldR, ReloadingL, ReloadingR,
            ItemL, ItemR,
            Jump, ReloadL, ReloadR, SwingL, SwingR, SwingChargedL, SwingChargedR, FireL, FireR,
            Count
        }

        private static readonly AnimatorControllerParameterType[] ParamTypes = BuildParamTypes();

        private static AnimatorControllerParameterType[] BuildParamTypes()
        {
            var t = new AnimatorControllerParameterType[(int)P.Count];
            for (int k = 0; k < t.Length; k++)
                t[k] = k <= (int)P.ReachR ? AnimatorControllerParameterType.Float
                    : k <= (int)P.ReloadingR ? AnimatorControllerParameterType.Bool
                    : k <= (int)P.ItemR ? AnimatorControllerParameterType.Int
                    : AnimatorControllerParameterType.Trigger;
            return t;
        }

        private readonly int[] _hash = new int[(int)P.Count];
        private readonly bool[] _has = new bool[(int)P.Count];
        private readonly float[] _reloadUntil = { -1f, -1f };
        private bool _paramsBound;
        private bool _jumpArmed;
        private float _leftGroundAt = -1f;
        private readonly CharacterSprings _springs;
        private readonly bool _aimFollow;
        private readonly Vector3 _aimRest, _shouldersRest;
        private Quaternion _view = Quaternion.identity;
        private bool _posed;
        private bool _renderersOn = true;
        private readonly FadeMaterials _fade;
        private Color _tint = Color.white;

        private CharacterModel(CharacterAsset asset, GameObject root, bool gameMaterials)
        {
            Id = asset.Id;
            Root = root;
            _stretchMode = asset.StretchMode;
            _maxStretch = Mathf.Max(1f, asset.MaxElasticStretch);
            _socketRotation = string.Equals(asset.Manifest?.itemRotation, "socket", System.StringComparison.OrdinalIgnoreCase);
            _forearmRotation = string.Equals(asset.Manifest?.itemRotation, "forearm", System.StringComparison.OrdinalIgnoreCase);
            _animator = root.GetComponent<Animator>();
            _animator.applyRootMotion = false;
            _animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            _animator.updateMode = AnimatorUpdateMode.Normal;

            _renderers = root.GetComponentsInChildren<Renderer>(true);
            foreach (var r in _renderers)
            {
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                r.receiveShadows = true;
                if (r is SkinnedMeshRenderer smr) smr.updateWhenOffscreen = true;
            }
            foreach (var c in root.GetComponentsInChildren<Collider>(true)) Object.Destroy(c);
            if (gameMaterials)
            {
                CharacterMaterials.Apply(_renderers);
                _fade = new FadeMaterials(_renderers);
            }
            ApplyBlock();

            var byName = new Dictionary<string, Transform>();
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                if (!byName.ContainsKey(t.name)) byName[t.name] = t;
            _aim = Find(byName, AimName);
            for (int i = 0; i < 2; i++)
            {
                _grip[i] = Find(byName, GripNames[i]);
                if (_grip[i] != null) continue;
                _grip[i] = new GameObject(GripNames[i]).transform;
                _grip[i].SetParent(root.transform, false);
                byName[GripNames[i]] = _grip[i];
            }
            var arms = asset.Manifest?.arms;
            _arms[0] = BuildArm(0, arms?.left, byName, HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand);
            _arms[1] = BuildArm(1, arms?.right, byName, HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand);
            if (_arms[0] != null && _arms[1] != null && DependsOn(_arms[0], _arms[1])) { _order[0] = 1; _order[1] = 0; }
            _springs = CharacterSprings.Build(Id, asset.Manifest, byName, root.transform);
            _aimFollow = string.Equals(asset.Manifest?.aimFollow, "shoulders", System.StringComparison.OrdinalIgnoreCase) && _aim != null && _arms[0] != null && _arms[1] != null;
            if (_aimFollow)
            {
                _aimRest = root.transform.InverseTransformPoint(_aim.position);
                _shouldersRest = Shoulders();
            }
            if (_springs != null) CtLog.Info($"[Characters] {Id}: springs {_springs.ChainCount} chains, {_springs.ColliderCount} colliders");
            CtLog.Info($"[Characters] {Id}: arms L={Describe(_arms[0])} R={Describe(_arms[1])} aim={(_aim != null ? "yes" : "no")} (manifest arms {(arms?.left?.targets?.Length ?? -1)}/{(arms?.right?.targets?.Length ?? -1)} targets)");
        }

        private static string Describe(Arm a) => a == null ? "none" : $"{a.Chain.Length} bones, {a.Targets.Length} targets, socket {(a.Socket != null ? "yes" : "no")}";

        private static Transform Find(Dictionary<string, Transform> byName, string name) =>
            !string.IsNullOrEmpty(name) && byName.TryGetValue(name, out var t) ? t : null;

        private Arm BuildArm(int index, CharacterArm cfg, Dictionary<string, Transform> byName, HumanBodyBones upper, HumanBodyBones lower, HumanBodyBones hand)
        {
            Transform[] chain = null;
            if (cfg?.bones != null && cfg.bones.Length >= 3)
            {
                var list = new List<Transform>();
                foreach (var n in cfg.bones)
                {
                    var t = Find(byName, n);
                    if (t == null) { CtLog.Warn($"[Characters] {Id}: arm bone {n} not found; using the humanoid arm"); list = null; break; }
                    list.Add(t);
                }
                chain = list?.ToArray();
            }
            bool human = _animator.isHuman;
            var l = !string.IsNullOrEmpty(cfg?.elbow) ? Find(byName, cfg.elbow) : human ? _animator.GetBoneTransform(lower) : null;
            if (chain == null)
            {
                if (!human) return null;
                var u = _animator.GetBoneTransform(upper);
                var h = _animator.GetBoneTransform(hand);
                if (u == null || l == null || h == null) return null;
                var list = new List<Transform>();
                for (var t = h; t != null; t = t.parent)
                {
                    list.Insert(0, t);
                    if (t == u) break;
                }
                if (list[0] != u || !list.Contains(l)) return null;
                chain = list.ToArray();
            }
            int lowerAt = l != null ? System.Array.IndexOf(chain, l) : -1;
            var arm = new Arm
            {
                Index = index,
                Chain = chain,
                Upper = chain[0],
                Hand = chain[chain.Length - 1],
                Lower = lowerAt > 0 && lowerAt < chain.Length - 1 ? l : chain[chain.Length / 2],
                Rest = new Vector3[chain.Length],
                Stretch = new float[chain.Length],
                ElbowHint = cfg != null ? cfg.elbowHint : new Vector3(0.4f, -0.6f, -0.5f),
                Socket = Find(byName, SocketNames[index]),
                ItemAim = Find(byName, ItemAimNames[index]),
            };
            for (int i = 0; i < chain.Length; i++)
            {
                arm.Rest[i] = chain[i].localPosition;
                arm.Stretch[i] = cfg?.stretchWeights != null && i >= 1 && i - 1 < cfg.stretchWeights.Length ? Mathf.Max(0f, cfg.stretchWeights[i - 1]) : 1f;
            }
            for (int i = 1; i < chain.Length; i++) arm.Reach += (chain[i].position - chain[i - 1].position).magnitude;
            var targets = new List<(Transform, int)>();
            if (cfg?.targets != null)
                foreach (var tc in cfg.targets)
                {
                    if (tc == null || string.IsNullOrEmpty(tc.transform) || string.IsNullOrEmpty(tc.weight)) continue;
                    var t = Find(byName, tc.transform);
                    if (t == null) { CtLog.Warn($"[Characters] {Id}: IK target {tc.transform} not found"); continue; }
                    targets.Add((t, Animator.StringToHash(tc.weight)));
                }
            arm.Targets = targets.ToArray();
            return arm;
        }

        private static bool DependsOn(Arm a, Arm b)
        {
            foreach (var (t, _) in a.Targets)
                if (t.IsChildOf(b.Hand) || (b.Socket != null && t.IsChildOf(b.Socket))) return true;
            return false;
        }

        public static CharacterModel Create(CharacterAsset asset, Transform parent, Vector3 feetLocal, float bodyHeight, bool gameMaterials = true)
        {
            if (asset?.Prefab == null || parent == null) return null;
            GameObject go = null;
            try
            {
                go = Object.Instantiate(asset.Prefab, parent, false);
                go.name = "CT_Character_" + asset.Id;
                float scale = asset.Scale * bodyHeight / Mathf.Max(0.01f, asset.ModelHeight);
                go.transform.localPosition = feetLocal;
                go.transform.localRotation = Quaternion.identity;
                go.transform.localScale = Vector3.one * scale;
                return new CharacterModel(asset, go, gameMaterials);
            }
            catch (System.Exception e)
            {
                CtLog.Warn($"[Characters] {asset.Id}: instantiate failed: {e.Message}");
                if (go != null) Object.Destroy(go);
                return null;
            }
        }

        private void BindParams()
        {
            if (_paramsBound || !_animator.isInitialized) return;
            _paramsBound = true;
            var names = new List<string>();
            foreach (var p in _animator.parameters)
            {
                names.Add(p.name);
                if (string.IsNullOrEmpty(p.name) || !char.IsLetter(p.name[0]) || !System.Enum.TryParse<P>(p.name, false, out var k) || k == P.Count || ParamTypes[(int)k] != p.type) continue;
                _has[(int)k] = true;
                _hash[(int)k] = p.nameHash;
            }
            CtLog.Info($"[Characters] {Id}: animator ready, controller={(_animator.runtimeAnimatorController != null ? _animator.runtimeAnimatorController.name : "none")} params=[{string.Join(", ", names)}]");
        }

        private void SetFloat(P p, float v) { if (_has[(int)p]) _animator.SetFloat(_hash[(int)p], v); }
        private void SetBool(P p, bool v) { if (_has[(int)p]) _animator.SetBool(_hash[(int)p], v); }
        private void SetInt(P p, int v) { if (_has[(int)p]) _animator.SetInteger(_hash[(int)p], v); }
        private void Fire(P p) { if (_has[(int)p]) _animator.SetTrigger(_hash[(int)p]); }

        public void Pose(in CharacterInput s)
        {
            if (Root == null) return;
            BindParams();
            _view = Quaternion.Euler(Mathf.Clamp(s.Pitch, -89f, 89f), s.Yaw, 0f);
            if (_aim != null) _aim.rotation = _view;
            _grip[0].SetPositionAndRotation(s.GripPointL, _view);
            _grip[1].SetPositionAndRotation(s.GripPointR, _view);
            _posed = true;
            if (!_paramsBound) return;

            SetFloat(P.Speed, s.Speed);
            SetFloat(P.PlanarSpeed, s.PlanarSpeed);
            SetFloat(P.VerticalSpeed, s.VerticalSpeed);
            SetFloat(P.MoveX, s.Move.x);
            SetFloat(P.MoveY, s.Move.y);
            SetFloat(P.Pitch, Mathf.Clamp(s.Pitch, -89f, 89f));
            SetBool(P.Grounded, s.Grounded);
            SetBool(P.Crouch, s.Crouch);
            SetBool(P.Sprint, s.Sprint);
            SetBool(P.Swim, s.Swim);
            SetBool(P.Hanging, s.Hanging);
            SetBool(P.Dead, s.Dead);
            SetBool(P.GripL, s.GripL);
            SetBool(P.GripR, s.GripR);
            SetBool(P.HoldL, s.ItemL != 0);
            SetBool(P.HoldR, s.ItemR != 0);
            SetInt(P.ItemL, s.ItemL);
            SetInt(P.ItemR, s.ItemR);
            SetFloat(P.ReachL, ReachOf(0, s.GripPointL));
            SetFloat(P.ReachR, ReachOf(1, s.GripPointR));
            float now = Time.time;
            SetBool(P.ReloadingL, now < _reloadUntil[0]);
            SetBool(P.ReloadingR, now < _reloadUntil[1]);
            if (_has[(int)P.Jump]) _animator.ResetTrigger(_hash[(int)P.Jump]);
            if (s.OnGround) { _jumpArmed = true; _leftGroundAt = -1f; }
            else
            {
                if (_leftGroundAt < 0f) _leftGroundAt = now;
                if (now - _leftGroundAt > JumpWindow) _jumpArmed = false;
                else if (_jumpArmed && !s.Hanging && s.VerticalSpeed > JumpSpeed) { Fire(P.Jump); _jumpArmed = false; }
            }
        }

        private Vector3 Shoulders() => Root.transform.InverseTransformPoint((_arms[0].Upper.position + _arms[1].Upper.position) * 0.5f);

        private float ReachOf(int i, Vector3 point)
        {
            var arm = _arms[i];
            return arm == null || arm.Reach < 1e-4f ? 0f : (point - arm.Upper.position).magnitude / arm.Reach;
        }

        public void Reload(int hand, bool start)
        {
            if (Root == null) return;
            hand = Mathf.Clamp(hand, 0, 1);
            BindParams();
            if (start)
            {
                _reloadUntil[hand] = Time.time + ReloadTimeout;
                Fire(hand == 0 ? P.ReloadL : P.ReloadR);
            }
            else _reloadUntil[hand] = -1f;
        }

        public void Swing(int hand, bool charged)
        {
            if (Root == null) return;
            hand = Mathf.Clamp(hand, 0, 1);
            BindParams();
            Fire(hand == 0 ? P.SwingL : P.SwingR);
            if (charged) Fire(hand == 0 ? P.SwingChargedL : P.SwingChargedR);
        }

        public void Use(int hand)
        {
            if (Root == null) return;
            BindParams();
            Fire(Mathf.Clamp(hand, 0, 1) == 0 ? P.FireL : P.FireR);
        }

        public void LateApply()
        {
            if (Root == null || !_posed || !_paramsBound || !Root.activeInHierarchy) return;
            if (_aimFollow) _aim.position = Root.transform.TransformPoint(_aimRest + Shoulders() - _shouldersRest);
            foreach (int i in _order) PoseArm(_arms[i]);
            _springs?.Tick(Time.deltaTime);
        }

        internal void TickSprings(float dt) => _springs?.Tick(dt);

        internal Renderer[] Renderers => _renderers;

        public float IkWeight(int i, int target)
        {
            if (Root == null || !_paramsBound) return -1f;
            var arm = _arms[Mathf.Clamp(i, 0, 1)];
            if (arm == null || target < 0 || target >= arm.Targets.Length) return -1f;
            return _animator.GetFloat(arm.Targets[target].param);
        }

        private void PoseArm(Arm arm)
        {
            if (arm == null) return;
            for (int k = 1; k < arm.Chain.Length; k++) arm.Chain[k].localPosition = arm.Rest[k];
            float total = 0f;
            Vector3 sum = Vector3.zero;
            foreach (var (t, param) in arm.Targets)
            {
                float w = Mathf.Clamp01(_animator.GetFloat(param));
                if (w <= 0f) continue;
                total += w;
                sum += t.position * w;
            }
            if (total <= 0.001f) return;
            SolveArm(arm, Vector3.Lerp(arm.Hand.position, sum / total, Mathf.Clamp01(total)));
        }

        private void SolveArm(Arm arm, Vector3 target)
        {
            Vector3 a = arm.Upper.position, b = arm.Lower.position, c = arm.Hand.position;
            Vector3 at = target - a;
            float atLen = at.magnitude;
            if (atLen < 1e-4f) return;
            float abLen = (b - a).magnitude, bcLen = (c - b).magnitude;
            if (abLen < 1e-5f || bcLen < 1e-5f) return;

            var bodyRot = Root.transform.rotation;
            float reach = abLen + bcLen;
            var hint = arm.ElbowHint;
            if (arm.Index == 0) hint.x = -hint.x;
            Vector3 hintPos = a + bodyRot * hint * reach;

            Vector3 axis = Vector3.Cross(b - a, c - b);
            if (axis.sqrMagnitude < 1e-8f) axis = Vector3.Cross(hintPos - a, c - b);
            if (axis.sqrMagnitude < 1e-8f) axis = bodyRot * Vector3.right;
            axis.Normalize();
            float oldAngle = TriangleAngle((c - a).magnitude, abLen, bcLen);
            float newAngle = TriangleAngle(atLen, abLen, bcLen);
            arm.Lower.rotation = Quaternion.AngleAxis((oldAngle - newAngle) * Mathf.Rad2Deg, axis) * arm.Lower.rotation;

            c = arm.Hand.position;
            arm.Upper.rotation = Quaternion.FromToRotation(c - a, at) * arm.Upper.rotation;

            b = arm.Lower.position;
            c = arm.Hand.position;
            Vector3 ac = c - a;
            if (ac.sqrMagnitude > 1e-8f)
            {
                Vector3 acN = ac.normalized;
                Vector3 abProj = (b - a) - acN * Vector3.Dot(b - a, acN);
                Vector3 ahProj = (hintPos - a) - acN * Vector3.Dot(hintPos - a, acN);
                if (abProj.sqrMagnitude > reach * reach * 0.001f && ahProj.sqrMagnitude > 1e-8f)
                    arm.Upper.rotation = Quaternion.AngleAxis(Vector3.SignedAngle(abProj, ahProj, acN), acN) * arm.Upper.rotation;
            }

            if (_stretchMode != ArmStretchMode.Elastic) return;
            float chainLen = 0f, weighted = 0f;
            for (int i = 1; i < arm.Chain.Length; i++)
            {
                float seg = (arm.Chain[i].position - arm.Chain[i - 1].position).magnitude;
                chainLen += seg;
                weighted += arm.Stretch[i] * seg;
            }
            if (atLen <= chainLen * 1.001f || weighted < 1e-6f) return;
            float k = (Mathf.Min(atLen, chainLen * _maxStretch) - chainLen) / weighted;
            for (int i = 1; i < arm.Chain.Length; i++) arm.Chain[i].localPosition = arm.Rest[i] * (1f + k * arm.Stretch[i]);
            c = arm.Hand.position;
            arm.Upper.rotation = Quaternion.FromToRotation(c - a, at) * arm.Upper.rotation;
        }

        private static float TriangleAngle(float opposite, float side1, float side2)
        {
            float cos = (side1 * side1 + side2 * side2 - opposite * opposite) / (2f * side1 * side2);
            return Mathf.Acos(Mathf.Clamp(cos, -1f, 1f));
        }

        public void ItemPose(int i, out Vector3 pos, out Quaternion rot)
        {
            var arm = _arms[Mathf.Clamp(i, 0, 1)];
            var at = arm?.Socket != null ? arm.Socket : arm?.Hand;
            pos = at != null ? at.position : Root != null ? Root.transform.position : default;
            rot = arm?.ItemAim != null ? arm.ItemAim.rotation : _socketRotation && arm?.Socket != null ? arm.Socket.rotation : _view;
            if (_forearmRotation && arm?.Lower != null && arm.Hand != null)
            {
                var frame = _aim != null ? _aim.rotation : _view;
                var dir = Quaternion.Inverse(frame) * (arm.Hand.position - arm.Lower.position);
                if (dir.z > 1e-4f || Mathf.Abs(dir.y) > 1e-4f)
                {
                    float pitch = -Mathf.Atan2(dir.y, Mathf.Max(dir.z, 1e-4f)) * Mathf.Rad2Deg;
                    rot = frame * Quaternion.Euler(pitch, 0f, 0f) * Quaternion.Inverse(frame) * rot;
                }
            }
        }

        public bool HandPosition(int i, out Vector3 pos)
        {
            var hand = _arms[Mathf.Clamp(i, 0, 1)]?.Hand;
            pos = hand != null ? hand.position : default;
            return hand != null;
        }

        public void SetRenderersEnabled(bool on)
        {
            if (on == _renderersOn) return;
            _renderersOn = on;
            if (on) _springs?.Reset();
            foreach (var r in _renderers) if (r != null) r.enabled = on;
        }

        public void SetFade(int level) => _fade?.SetLevel(level);

        public void SetTint(Color c)
        {
            if (c == _tint) return;
            _tint = c;
            ApplyBlock();
        }

        private void ApplyBlock()
        {
            _mpb.Clear();
            CharacterMaterials.FreezeGlobals(_mpb);
            if (_tint != Color.white)
            {
                _mpb.SetColor("_Color", _tint);
                _mpb.SetColor("_BaseColor", _tint);
            }
            foreach (var r in _renderers) if (r != null) r.SetPropertyBlock(_mpb);
        }

        public void Destroy()
        {
            if (Root != null) Object.Destroy(Root);
            Root = null;
            _fade?.Destroy();
        }
    }
}
