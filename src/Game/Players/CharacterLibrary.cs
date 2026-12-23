using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    public enum ArmStretchMode { Elastic, None }

    [Serializable]
    public sealed class CharacterIkTarget
    {
        public string transform;
        public string weight;
    }

    [Serializable]
    public sealed class CharacterArm
    {
        public string[] bones;
        public string elbow;
        public float[] stretchWeights;
        public Vector3 elbowHint = new Vector3(0.4f, -0.6f, -0.5f);
        public CharacterIkTarget[] targets;
    }

    [Serializable]
    public sealed class CharacterArms
    {
        public CharacterArm left;
        public CharacterArm right;
    }

    [Serializable]
    public sealed class CharacterItemId
    {
        public string prefix;
        public int id;
    }

    [Serializable]
    public sealed class CharacterSpring
    {
        public string[] bones;
        public string follow;
        public float stiffness = 0.05f;
        public float drag = 0.1f;
        public float gravity = 1f;
        public float radius;
        public float angleLimit;
    }

    [Serializable]
    public sealed class CharacterSpringCollider
    {
        public string bone;
        public string tail;
        public float radius;
    }

    [Serializable]
    public sealed class CharacterManifest
    {
        public int format;
        public string id;
        public string displayName;
        public string author;
        public string bundle;
        public string prefab;
        public string unityVersion;
        public string sha256;
        public long size;
        public float modelHeight;
        public string stretchMode;
        public float maxElasticStretch;
        public float scale;
        public CharacterArms arms;
        public CharacterItemId[] itemIds;
        public int defaultItemId = 1;
        public string itemRotation = "aim";
        public string aimFollow;
        public CharacterSpring[] springs;
        public CharacterSpringCollider[] springColliders;
    }

    internal sealed class CharacterAsset
    {
        public string Id;
        public string DisplayName;
        public GameObject Prefab;
        public float ModelHeight;
        public ArmStretchMode StretchMode;
        public float MaxElasticStretch;
        public float Scale = 1f;
        public CharacterManifest Manifest;

        public int ItemId(string prefab)
        {
            if (string.IsNullOrEmpty(prefab)) return 0;
            if (Manifest?.itemIds != null)
                foreach (var m in Manifest.itemIds)
                    if (m != null && !string.IsNullOrEmpty(m.prefix) && prefab.StartsWith(m.prefix, StringComparison.Ordinal)) return m.id;
            return Manifest != null ? Manifest.defaultItemId : 1;
        }
    }

    internal static class CharacterLibrary
    {
        public const int SupportedFormat = 2;
        public const string DefaultId = "neko";
        public const int MaxIdLength = 48;

        private sealed class Entry
        {
            public CharacterManifest Manifest;
            public string Dir;
            public AssetBundle Bundle;
            public CharacterAsset Asset;
            public bool Failed;
            public bool Received;
        }

        private static readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _missingLogged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static bool _scanned;

        public static string Root
        {
            get
            {
                string dll = typeof(CharacterLibrary).Assembly.Location;
                return Path.Combine(string.IsNullOrEmpty(dll) ? "." : Path.GetDirectoryName(dll), "characters");
            }
        }

        public static IEnumerable<string> Ids { get { EnsureScanned(); return _entries.Keys; } }

        public static bool IsValidId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > MaxIdLength || id.Contains("..") || id == ".") return false;
            foreach (char c in id)
                if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-' || c == '.')) return false;
            return true;
        }

        private static bool IsSafeBundle(string dir, string bundle)
        {
            if (string.IsNullOrEmpty(bundle) || bundle == "." || bundle == ".." || Path.GetFileName(bundle) != bundle) return false;
            if (bundle.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            string root = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(Path.Combine(dir, bundle)).StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }

        public static void EnsureScanned()
        {
            if (_scanned) return;
            _scanned = true;
            string root = Root;
            if (!Directory.Exists(root))
            {
                CtLog.Info("[Characters] no characters folder at " + root);
                return;
            }
            foreach (var dir in Directory.GetDirectories(root))
            {
                string json = Path.Combine(dir, "character.json");
                if (!File.Exists(json)) continue;
                try
                {
                    var m = Newtonsoft.Json.JsonConvert.DeserializeObject<CharacterManifest>(File.ReadAllText(json));
                    if (m == null || !IsValidId(m.id) || !IsSafeBundle(dir, m.bundle) || string.IsNullOrEmpty(m.prefab))
                    {
                        CtLog.Warn("[Characters] bad manifest " + json);
                        continue;
                    }
                    if (m.format > SupportedFormat)
                    {
                        CtLog.Warn($"[Characters] {m.id}: format {m.format} is newer than supported {SupportedFormat}; update ClimbTogether");
                        continue;
                    }
                    if (_entries.ContainsKey(m.id))
                    {
                        CtLog.Warn($"[Characters] {m.id}: duplicate id in {dir}, ignored");
                        continue;
                    }
                    if (!string.IsNullOrEmpty(m.unityVersion) && m.unityVersion != Application.unityVersion)
                        CtLog.Warn($"[Characters] {m.id}: built with Unity {m.unityVersion}, game runs {Application.unityVersion}; it may fail to load");
                    _entries[m.id] = new Entry { Manifest = m, Dir = dir };
                }
                catch (Exception e) { CtLog.Warn($"[Characters] reading {json}: {e.Message}"); }
            }
            CtLog.Info($"[Characters] found {_entries.Count}: {string.Join(", ", _entries.Keys)}");
        }

        public static string DirOf(string id, out string bundle)
        {
            bundle = null;
            EnsureScanned();
            if (string.IsNullOrEmpty(id) || !_entries.TryGetValue(id, out var e) || e.Received || e.Failed) return null;
            bundle = e.Manifest.bundle;
            return e.Dir;
        }

        public static bool AddReceived(string dir, string id)
        {
            EnsureScanned();
            if (!IsValidId(id) || _entries.ContainsKey(id)) return false;
            string json = Path.Combine(dir, "character.json");
            if (!File.Exists(json)) { CtLog.Warn("[Characters] received " + id + " has no character.json"); return false; }
            try
            {
                var m = Newtonsoft.Json.JsonConvert.DeserializeObject<CharacterManifest>(File.ReadAllText(json));
                if (m == null || m.id != id || !IsSafeBundle(dir, m.bundle) || string.IsNullOrEmpty(m.prefab) || !File.Exists(Path.Combine(dir, m.bundle)))
                {
                    CtLog.Warn("[Characters] received " + id + " has a bad manifest");
                    return false;
                }
                if (m.format > SupportedFormat) { CtLog.Warn($"[Characters] received {id}: format {m.format} is newer than supported {SupportedFormat}"); return false; }
                foreach (var f in Directory.GetFiles(dir))
                {
                    string name = Path.GetFileName(f);
                    if (name != "character.json" && name != m.bundle) { CtLog.Warn($"[Characters] received {id} has an unexpected file {name}"); return false; }
                }
                _entries[id] = new Entry { Manifest = m, Dir = dir, Received = true };
                _missingLogged.Remove(id);
                return true;
            }
            catch (Exception e) { CtLog.Warn($"[Characters] received {id}: {e.Message}"); return false; }
        }

        public static void RemoveReceived()
        {
            var gone = new List<string>();
            foreach (var kv in _entries) if (kv.Value.Received) gone.Add(kv.Key);
            foreach (string id in gone)
            {
                var e = _entries[id];
                if (e.Bundle != null) { try { e.Bundle.Unload(true); } catch { } }
                _entries.Remove(id);
            }
        }

        public static bool Has(string id)
        {
            EnsureScanned();
            return !string.IsNullOrEmpty(id) && _entries.TryGetValue(id, out var e) && !e.Failed;
        }

        public static CharacterAsset Get(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            EnsureScanned();
            if (!_entries.TryGetValue(id, out var e))
            {
                if (_missingLogged.Count < 256 && _missingLogged.Add(id)) CtLog.Info($"[Characters] {id} is not installed; showing the default avatar");
                return null;
            }
            if (e.Asset != null) return e.Asset;
            if (e.Failed) return null;
            try
            {
                var m = e.Manifest;
                e.Bundle = AssetBundle.LoadFromFile(Path.Combine(e.Dir, m.bundle));
                if (e.Bundle == null) throw new Exception("AssetBundle.LoadFromFile returned null");
                var prefab = e.Bundle.LoadAsset<GameObject>(m.prefab);
                if (prefab == null) throw new Exception("prefab " + m.prefab + " is not in the bundle");
                var animator = prefab.GetComponent<Animator>();
                if (animator == null || animator.avatar == null || !animator.avatar.isValid) throw new Exception("prefab has no Animator with a valid avatar");
                e.Asset = new CharacterAsset
                {
                    Id = m.id,
                    DisplayName = string.IsNullOrEmpty(m.displayName) ? m.id : m.displayName,
                    Prefab = prefab,
                    ModelHeight = m.modelHeight > 0.01f ? m.modelHeight : 1.8f,
                    StretchMode = Enum.TryParse<ArmStretchMode>(m.stretchMode, true, out var mode) ? mode : ArmStretchMode.Elastic,
                    MaxElasticStretch = m.maxElasticStretch > 1f ? m.maxElasticStretch : 16f,
                    Manifest = m,
                    Scale = m.scale > 0.01f ? Mathf.Clamp(m.scale, 0.25f, 3f) : 1f,
                };
                CtLog.Info($"[Characters] loaded {m.id} ({e.Asset.DisplayName}, height {e.Asset.ModelHeight:0.00}, scale {e.Asset.Scale:0.##}, {e.Asset.StretchMode})");
                return e.Asset;
            }
            catch (Exception ex)
            {
                e.Failed = true;
                if (e.Bundle != null) { e.Bundle.Unload(true); e.Bundle = null; }
                CtLog.Warn($"[Characters] {id}: failed to load, showing the default avatar: {ex.Message}");
                return null;
            }
        }
    }
}
