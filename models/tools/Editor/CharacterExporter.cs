using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace ClimbTogether.CharacterTools
{
    [Serializable]
    public sealed class IkTarget
    {
        public string transform;
        public string weight;
    }

    [Serializable]
    public sealed class Arm
    {
        public string[] bones = new string[0];
        public string elbow = "";
        public float[] stretchWeights = new float[0];
        public Vector3 elbowHint = new Vector3(0.4f, -0.6f, -0.5f);
        public IkTarget[] targets = new IkTarget[0];
    }

    [Serializable]
    public sealed class Arms
    {
        public Arm left = new Arm();
        public Arm right = new Arm();
    }

    [Serializable]
    public sealed class ItemId
    {
        public string prefix;
        public int id;
    }

    [Serializable]
    public sealed class Spring
    {
        public string[] bones = new string[0];
        public string follow = "";
        public float stiffness = 0.05f;
        public float drag = 0.1f;
        public float gravity = 1f;
        public float radius;
        public float angleLimit;
    }

    [Serializable]
    public sealed class SpringCollider
    {
        public string bone = "";
        public string tail = "";
        public float radius;
    }

    [Serializable]
    public sealed class Manifest
    {
        public int format = 2;
        public string id = "";
        public string displayName = "";
        public string author = "";
        public string bundle = "";
        public string prefab = "";
        public string unityVersion = "";
        public string sha256 = "";
        public long size;
        public float modelHeight;
        public string stretchMode = "Elastic";
        public float maxElasticStretch = 16f;
        public float scale = 1f;
        public Arms arms = new Arms();
        public ItemId[] itemIds = new ItemId[0];
        public int defaultItemId = 1;
        public string itemRotation = "aim";
        public string aimFollow = "";
        public Spring[] springs = new Spring[0];
        public SpringCollider[] springColliders = new SpringCollider[0];
    }

    public readonly struct Note
    {
        public readonly MessageType Type;
        public readonly string Text;
        public Note(MessageType type, string text) { Type = type; Text = text; }
    }

    public static class CharacterExporter
    {
        public const string GameUnityVersion = "6000.3.9f1";
        public const string Extension = ".ctbundle";
        public static readonly string[] StretchModes = { "Elastic", "None" };
        public static readonly string[] ItemRotations = { "aim", "socket", "forearm" };

        private static readonly Dictionary<string, AnimatorControllerParameterType> Known = BuildKnown();

        private static Dictionary<string, AnimatorControllerParameterType> BuildKnown()
        {
            var d = new Dictionary<string, AnimatorControllerParameterType>();
            foreach (var n in new[] { "Speed", "PlanarSpeed", "VerticalSpeed", "MoveX", "MoveY", "Pitch", "ReachL", "ReachR" }) d[n] = AnimatorControllerParameterType.Float;
            foreach (var n in new[] { "Grounded", "Crouch", "Sprint", "Swim", "Hanging", "Dead", "GripL", "GripR", "HoldL", "HoldR", "ReloadingL", "ReloadingR" }) d[n] = AnimatorControllerParameterType.Bool;
            foreach (var n in new[] { "ItemL", "ItemR" }) d[n] = AnimatorControllerParameterType.Int;
            foreach (var n in new[] { "ReloadL", "ReloadR", "FireL", "FireR", "SwingL", "SwingR", "SwingChargedL", "SwingChargedR", "Jump" }) d[n] = AnimatorControllerParameterType.Trigger;
            return d;
        }

        public static string DefaultId(GameObject prefab)
        {
            var id = Regex.Replace(prefab != null ? prefab.name.ToLowerInvariant() : "character", "[^a-z0-9_.-]", "_");
            return id.Length > 48 ? id.Substring(0, 48) : id;
        }

        public static string DefaultOutput(string id) => Path.Combine("Build", id);

        public static Manifest LoadSettings(GameObject prefab, string outDir)
        {
            var m = new Manifest();
            var path = AssetDatabase.GetAssetPath(prefab);
            var candidates = new List<string>();
            if (!string.IsNullOrEmpty(outDir)) candidates.Add(Path.Combine(outDir, "character.json"));
            if (!string.IsNullOrEmpty(path)) candidates.Add(Path.Combine(Path.GetDirectoryName(path) ?? "", "character.json"));
            var found = candidates.FirstOrDefault(File.Exists);
            if (found != null)
            {
                try { JsonUtility.FromJsonOverwrite(File.ReadAllText(found), m); }
                catch (Exception e) { Debug.LogWarning("[CT-Export] cannot read " + found + ": " + e.Message); }
            }
            if (string.IsNullOrEmpty(m.id)) m.id = DefaultId(prefab);
            if (string.IsNullOrEmpty(m.displayName)) m.displayName = prefab != null ? prefab.name : m.id;
            m.arms ??= new Arms();
            m.arms.left ??= new Arm();
            m.arms.right ??= new Arm();
            m.itemIds ??= new ItemId[0];
            if (!StretchModes.Contains(m.stretchMode)) m.stretchMode = StretchModes[0];
            if (!ItemRotations.Contains(m.itemRotation)) m.itemRotation = ItemRotations[0];
            if (m.scale <= 0.01f) m.scale = 1f;
            return m;
        }

        public static bool Check(GameObject prefab, Manifest m, List<Note> notes)
        {
            notes.Clear();
            bool ok = true;
            void Error(string t) { notes.Add(new Note(MessageType.Error, t)); ok = false; }
            void Warn(string t) => notes.Add(new Note(MessageType.Warning, t));
            void Info(string t) => notes.Add(new Note(MessageType.Info, t));

            if (prefab == null) { Error("Pick a prefab."); return false; }
            var path = AssetDatabase.GetAssetPath(prefab);
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) { Error("The object must be a prefab asset from the Project window."); return false; }
            if (!Regex.IsMatch(m.id ?? "", "^[A-Za-z0-9_.-]{1,48}$") || m.id == "." || m.id.Contains("..")) Error("id may contain only letters, digits, _ - . (no \"..\") and be up to 48 characters.");
            if (Application.unityVersion != GameUnityVersion) Warn($"This is Unity {Application.unityVersion}; the game runs {GameUnityVersion}. The bundle may fail to load.");

            var animator = prefab.GetComponent<Animator>();
            if (animator == null) { Error("The prefab root needs an Animator."); return false; }
            if (animator.avatar == null || !animator.avatar.isValid) Error("The Animator needs a valid Avatar (model import > Rig > Avatar Definition).");
            if (animator.applyRootMotion) Warn("Apply Root Motion is on; the mod moves the character itself, turn it off.");
            var controller = Controller(animator);
            if (controller == null) Error("The Animator needs an Animator Controller.");

            var scripts = prefab.GetComponentsInChildren<MonoBehaviour>(true)
                .Where(c => c == null || !c.GetType().Assembly.GetName().Name.StartsWith("UnityEngine", StringComparison.Ordinal)).ToArray();
            if (scripts.Length > 0) Error("Scripts cannot be loaded by the game, remove them: " + string.Join(", ", scripts.Select(c => c == null ? "missing script" : c.GetType().Name)));

            bool human = animator.avatar != null && animator.avatar.isHuman;
            Info(human ? "Rig: Humanoid." : "Rig: Generic.");

            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            try
            {
                go.transform.position = Vector3.zero;
                go.transform.rotation = Quaternion.identity;
                var byName = new Dictionary<string, Transform>();
                foreach (var t in go.GetComponentsInChildren<Transform>(true))
                    if (!byName.ContainsKey(t.name)) byName[t.name] = t;
                var a = go.GetComponent<Animator>();

                var renderers = go.GetComponentsInChildren<Renderer>(true);
                if (renderers.Length == 0) { Error("The prefab has no renderers."); }
                else
                {
                    var b = renderers[0].bounds;
                    foreach (var r in renderers) b.Encapsulate(r.bounds);
                    m.modelHeight = b.max.y;
                    Info($"Model height {b.max.y:0.00} (the mod scales it to the player's height, times scale {m.scale:0.##}).");
                    if (Mathf.Abs(b.min.y) > 0.05f * Mathf.Max(0.01f, b.size.y)) Warn($"The mesh bounds reach down to y = {b.min.y:0.00}; the feet should stand at 0. Skinned mesh bounds can be loose, so check the model in the scene.");
                    foreach (var r in renderers)
                        foreach (var mat in r.sharedMaterials)
                            if (mat != null && (!mat.HasProperty("_MainTex") || mat.mainTexture == null)) Warn($"Material {mat.name} on {r.name} has no main texture; it will be drawn with its color only.");
                }

                if (human && a.avatar != null && a.avatar.isValid)
                {
                    var foot = a.GetBoneTransform(HumanBodyBones.LeftFoot);
                    var toes = a.GetBoneTransform(HumanBodyBones.LeftToes);
                    if (foot != null && toes != null && toes.position.z < foot.position.z) Warn("The toes point to -Z: the model faces backwards. It must face +Z.");
                }

                CheckArm(m.arms.left, "left", human, a, byName, HumanBodyBones.LeftHand, Error, Warn);
                CheckArm(m.arms.right, "right", human, a, byName, HumanBodyBones.RightHand, Error, Warn);
                var hl = Hand(m.arms.left, human, a, byName, HumanBodyBones.LeftHand);
                var hr = Hand(m.arms.right, human, a, byName, HumanBodyBones.RightHand);
                if (hl != null && hr != null && hl.position.x > hr.position.x) Warn("The left hand is on +X: left and right are swapped, or the model faces backwards.");

                if (!byName.ContainsKey("Aim")) Info("No Aim transform: nothing in the prefab follows the view direction.");
                foreach (var s in new[] { "L", "R" })
                    if (!byName.ContainsKey("Socket_Hand" + s)) Info($"No Socket_Hand{s}: items attach to the hand bone.");

                if (controller != null)
                {
                    var declared = controller.parameters.ToDictionary(p => p.name, p => p.type);
                    foreach (var p in controller.parameters)
                        if (Known.TryGetValue(p.name, out var type) && type != p.type) Warn($"Parameter {p.name} must be {type}, it is {p.type}; the mod will skip it.");
                    var used = declared.Keys.Where(Known.ContainsKey).ToArray();
                    Info(used.Length > 0 ? "Parameters the mod will drive: " + string.Join(", ", used) : "The controller declares none of the mod's parameters.");
                    if (!declared.ContainsKey("Speed")) Warn("No Speed parameter: the character will not switch to walking.");
                    var clips = controller.animationClips.Distinct().ToArray();
                    if (clips.Length == 0) Warn("The controller has no animation clips.");
                    else Info("Clips: " + string.Join(", ", clips.Select(c => $"{c.name} {c.length:0.00}s{(c.isLooping ? " loop" : "")}")));

                    m.arms.left.targets = Targets(m.arms.left, controller, byName, "L", Warn);
                    m.arms.right.targets = Targets(m.arms.right, controller, byName, "R", Warn);
                    foreach (var (arm, s) in new[] { (m.arms.left, "L"), (m.arms.right, "R") })
                    {
                        if (arm.targets.Length > 0) Info($"IK targets {s}: " + string.Join(", ", arm.targets.Select(t => $"{t.transform} ({t.weight})")));
                        if (!arm.targets.Any(t => t.weight == "IK_Grip" + s)) Warn($"No IK_Grip{s} float parameter: the {(s == "L" ? "left" : "right")} hand will not reach for climbing grips.");
                    }
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }

            m.prefab = path.ToLowerInvariant();
            m.bundle = m.id.ToLowerInvariant() + Extension;
            return ok;
        }

        public static bool Export(GameObject prefab, Manifest m, string outDir, List<Note> notes)
        {
            if (!Check(prefab, m, notes)) return false;
            if (string.IsNullOrWhiteSpace(outDir))
            {
                notes.Add(new Note(MessageType.Error, "Pick an output folder."));
                return false;
            }
            var staging = Path.Combine("Temp", "ClimbTogetherExport");
            Directory.CreateDirectory(staging);
            var build = new AssetBundleBuild { assetBundleName = m.bundle, assetNames = new[] { AssetDatabase.GetAssetPath(prefab) } };
            var result = BuildPipeline.BuildAssetBundles(staging, new[] { build },
                BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode,
                BuildTarget.StandaloneWindows64);
            if (result == null)
            {
                notes.Add(new Note(MessageType.Error, "Building the bundle failed, see the Console."));
                return false;
            }
            Directory.CreateDirectory(outDir);
            var dst = Path.Combine(outDir, m.bundle);
            File.Copy(Path.Combine(staging, m.bundle), dst, true);
            var bytes = File.ReadAllBytes(dst);
            using (var sha = SHA256.Create()) m.sha256 = string.Concat(sha.ComputeHash(bytes).Select(b => b.ToString("x2")));
            m.size = bytes.LongLength;
            m.format = 2;
            m.unityVersion = Application.unityVersion;
            File.WriteAllText(Path.Combine(outDir, "character.json"), JsonUtility.ToJson(m, true));
            notes.Add(new Note(MessageType.Info, $"Exported {m.bundle} ({bytes.LongLength / 1024} KiB) and character.json to {Path.GetFullPath(outDir)}. Copy this folder into BepInEx/plugins/<mod folder>/characters/."));
            return true;
        }

        public static void ExportBatch()
        {
            var args = Environment.GetCommandLineArgs();
            string Arg(string key) { int i = Array.IndexOf(args, key); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Arg("-ctPrefab") ?? "");
            var m = LoadSettings(prefab, Arg("-ctOut"));
            var outDir = Arg("-ctOut") ?? DefaultOutput(m.id);
            var notes = new List<Note>();
            bool ok;
            try { ok = Export(prefab, m, outDir, notes); }
            catch (Exception e) { Debug.LogException(e); ok = false; }
            foreach (var n in notes) Debug.Log($"[CT-Export] {n.Type}: {n.Text}");
            EditorApplication.Exit(ok ? 0 : 1);
        }

        public static AnimatorController Controller(Animator animator)
        {
            var rac = animator != null ? animator.runtimeAnimatorController : null;
            while (rac is AnimatorOverrideController o) rac = o.runtimeAnimatorController;
            return rac as AnimatorController;
        }

        private static Transform Hand(Arm arm, bool human, Animator a, Dictionary<string, Transform> byName, HumanBodyBones bone)
        {
            if (arm.bones != null && arm.bones.Length > 0) return byName.TryGetValue(arm.bones[arm.bones.Length - 1], out var t) ? t : null;
            return human ? a.GetBoneTransform(bone) : null;
        }

        private static void CheckArm(Arm arm, string side, bool human, Animator a, Dictionary<string, Transform> byName, HumanBodyBones hand, Action<string> error, Action<string> warn)
        {
            var bones = arm.bones ?? new string[0];
            if (bones.Length == 0)
            {
                if (!human) error($"Generic rig: list the {side} arm bones from the upper arm to the hand.");
                return;
            }
            if (bones.Length < 3) error($"The {side} arm needs at least three bones: upper arm, forearm and hand.");
            foreach (var b in bones)
                if (!byName.ContainsKey(b)) error($"The {side} arm bone {b} is not in the prefab.");
            for (int i = 1; i < bones.Length; i++)
                if (byName.TryGetValue(bones[i], out var t) && byName.TryGetValue(bones[i - 1], out var p) && (t == p || !t.IsChildOf(p)))
                    error($"The {side} arm bone {bones[i]} is not under {bones[i - 1]}.");
            if (!string.IsNullOrEmpty(arm.elbow))
            {
                int at = Array.IndexOf(bones, arm.elbow);
                if (at < 0) error($"The {side} elbow {arm.elbow} is not one of the arm bones.");
                else if (at == 0 || at == bones.Length - 1) error($"The {side} elbow {arm.elbow} must be between the first and the last arm bone.");
            }
            if (arm.stretchWeights != null && arm.stretchWeights.Length > 0 && arm.stretchWeights.Length != bones.Length - 1)
                warn($"The {side} arm has {bones.Length - 1} segments but {arm.stretchWeights.Length} stretch weights.");
        }

        private static IkTarget[] Targets(Arm arm, AnimatorController controller, Dictionary<string, Transform> byName, string side, Action<string> warn)
        {
            var result = new List<IkTarget>();
            var floats = new HashSet<string>(controller.parameters.Where(p => p.type == AnimatorControllerParameterType.Float).Select(p => p.name));
            foreach (var t in arm.targets ?? new IkTarget[0])
                if (t != null && floats.Contains(t.weight) && (byName.ContainsKey(t.transform) || t.transform == "Target_Grip" + side))
                    result.Add(t);
            foreach (var w in floats)
            {
                if (!w.StartsWith("IK_", StringComparison.Ordinal) || !w.EndsWith(side, StringComparison.Ordinal) || w.Length <= 4) continue;
                if (result.Any(t => t.weight == w)) continue;
                var name = w.Substring(3, w.Length - 4).TrimEnd('_');
                var candidates = new[] { $"Target_{name}{side}", $"Target_{name}_{side}", $"{name}Point_{side}", $"{name}Point{side}", $"{name}_{side}", $"{name}{side}" };
                var found = candidates.FirstOrDefault(byName.ContainsKey);
                if (found == null && name == "Grip") found = "Target_Grip" + side;
                if (found == null) { warn($"Parameter {w} has no target transform (tried {string.Join(", ", candidates)})."); continue; }
                result.Add(new IkTarget { transform = found, weight = w });
            }
            return result.ToArray();
        }

        public static string[] SplitNames(string text) =>
            (text ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();

        public static float[] SplitFloats(string text) =>
            SplitNames(text).Select(s => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : 1f).ToArray();

        public static string ItemsToText(ItemId[] items) =>
            string.Join("\n", (items ?? new ItemId[0]).Where(i => i != null).Select(i => $"{i.prefix} = {i.id}"));

        public static ItemId[] TextToItems(string text)
        {
            var list = new List<ItemId>();
            foreach (var line in (text ?? "").Split('\n'))
            {
                var parts = line.Split('=');
                if (parts.Length != 2 || !int.TryParse(parts[1].Trim(), out var id) || parts[0].Trim().Length == 0) continue;
                list.Add(new ItemId { prefix = parts[0].Trim(), id = id });
            }
            return list.ToArray();
        }
    }

    public sealed class CharacterExporterWindow : EditorWindow
    {
        private GameObject _prefab;
        private Manifest _m;
        private string _out;
        private string _items;
        private readonly List<Note> _notes = new List<Note>();
        private Vector2 _scroll;
        private bool _armsOpen;

        [MenuItem("ClimbTogether/Character Exporter")]
        private static void Open()
        {
            var w = GetWindow<CharacterExporterWindow>("Character Exporter");
            if (Selection.activeObject is GameObject g && PrefabUtility.IsPartOfPrefabAsset(g)) w.Load(g);
        }

        private void Load(GameObject prefab)
        {
            _prefab = prefab;
            _notes.Clear();
            if (prefab == null) { _m = null; return; }
            _m = CharacterExporter.LoadSettings(prefab, CharacterExporter.DefaultOutput(CharacterExporter.DefaultId(prefab)));
            _out = CharacterExporter.DefaultOutput(_m.id);
            _items = CharacterExporter.ItemsToText(_m.itemIds);
        }

        private void OnGUI()
        {
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            var picked = (GameObject)EditorGUILayout.ObjectField("Prefab", _prefab, typeof(GameObject), false);
            if (picked != _prefab) Load(picked);
            if (_m == null)
            {
                EditorGUILayout.HelpBox("Drag the character prefab here. Its root needs an Animator with an Avatar and a controller.", MessageType.Info);
                EditorGUILayout.EndScrollView();
                return;
            }

            EditorGUILayout.Space();
            _m.id = EditorGUILayout.TextField("Id", _m.id);
            _m.displayName = EditorGUILayout.TextField("Display name", _m.displayName);
            _m.author = EditorGUILayout.TextField("Author", _m.author);
            _m.scale = EditorGUILayout.Slider("Scale", _m.scale, 0.25f, 3f);
            _m.stretchMode = CharacterExporter.StretchModes[Mathf.Max(0, EditorGUILayout.Popup("Arm stretch", Array.IndexOf(CharacterExporter.StretchModes, _m.stretchMode), CharacterExporter.StretchModes))];
            if (_m.stretchMode == "Elastic") _m.maxElasticStretch = EditorGUILayout.FloatField("Max stretch (arm lengths)", _m.maxElasticStretch);
            _m.itemRotation = CharacterExporter.ItemRotations[Mathf.Max(0, EditorGUILayout.Popup("Item rotation", Array.IndexOf(CharacterExporter.ItemRotations, _m.itemRotation), CharacterExporter.ItemRotations))];

            EditorGUILayout.LabelField("Item ids (prefix = id, one per line)");
            _items = EditorGUILayout.TextArea(_items, GUILayout.MinHeight(40));
            _m.itemIds = CharacterExporter.TextToItems(_items);
            _m.defaultItemId = EditorGUILayout.IntField("Default item id", _m.defaultItemId);

            _armsOpen = EditorGUILayout.Foldout(_armsOpen, "Arms (leave bones empty for a Humanoid rig)", true);
            if (_armsOpen)
            {
                ArmGui("Left", _m.arms.left);
                ArmGui("Right", _m.arms.right);
            }

            EditorGUILayout.Space();
            EditorGUILayout.BeginHorizontal();
            _out = EditorGUILayout.TextField("Output folder", _out);
            if (GUILayout.Button("...", GUILayout.Width(30)))
            {
                var dir = EditorUtility.OpenFolderPanel("Output folder", _out, "");
                if (!string.IsNullOrEmpty(dir)) _out = dir;
            }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Check", GUILayout.Height(28))) CharacterExporter.Check(_prefab, _m, _notes);
            if (GUILayout.Button("Export bundle and character.json", GUILayout.Height(28)))
            {
                CharacterExporter.Export(_prefab, _m, _out, _notes);
                GUIUtility.ExitGUI();
            }
            EditorGUILayout.EndHorizontal();

            foreach (var n in _notes) EditorGUILayout.HelpBox(n.Text, n.Type);
            EditorGUILayout.EndScrollView();
        }

        private static void ArmGui(string label, Arm arm)
        {
            EditorGUILayout.LabelField(label, EditorStyles.boldLabel);
            EditorGUI.indentLevel++;
            arm.bones = CharacterExporter.SplitNames(EditorGUILayout.DelayedTextField("Bones (upper arm .. hand)", string.Join(", ", arm.bones ?? new string[0])));
            arm.elbow = EditorGUILayout.TextField("Elbow bone", arm.elbow ?? "");
            arm.stretchWeights = CharacterExporter.SplitFloats(EditorGUILayout.DelayedTextField("Stretch weights", string.Join(", ", (arm.stretchWeights ?? new float[0]).Select(f => f.ToString(CultureInfo.InvariantCulture)))));
            arm.elbowHint = EditorGUILayout.Vector3Field("Elbow hint", arm.elbowHint);
            EditorGUI.indentLevel--;
        }
    }
}
