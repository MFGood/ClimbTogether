using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal sealed class FadeMaterials
    {
        private readonly List<(Material mat, int queue)> _mats = new List<(Material, int)>();
        private int _level;

        public FadeMaterials(Renderer[] renderers)
        {
            var copies = new Dictionary<Material, Material>();
            foreach (var r in renderers)
            {
                if (r == null) continue;
                var mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++)
                {
                    var src = mats[i];
                    if (src == null) continue;
                    if (!copies.TryGetValue(src, out var copy))
                    {
                        copies[src] = copy = new Material(src);
                        _mats.Add((copy, src.renderQueue));
                    }
                    mats[i] = copy;
                }
                r.sharedMaterials = mats;
            }
        }

        public void SetLevel(int level)
        {
            if (level == _level) return;
            _level = level;
            foreach (var (mat, queue) in _mats)
                if (mat != null) mat.renderQueue = level > 0 ? ProximityFade.MaskQueue(level) + 1 : queue;
        }

        public void Destroy()
        {
            foreach (var (mat, _) in _mats) if (mat != null) Object.Destroy(mat);
            _mats.Clear();
        }
    }

    internal sealed class ProximityFade
    {
        private const float Near = 0.8f, Far = 1.9f, HideDistance = 1.3f;
        private const int Steps = 64, MaxLevel = 48, BaseQueue = 3900;
        private const string ResourceName = "ClimbTogether.dithermask.ctbundle";
        private static readonly int DropId = Shader.PropertyToID("_Drop");

        private static Shader _shader;
        private static bool _searched;
        private static Mesh _mesh;

        private GameObject _mask;
        private Material _material;

        public int Level { get; private set; }

        public static int MaskQueue(int level) => BaseQueue + level * 2;

        public static bool Available
        {
            get
            {
                if (!_searched) { _searched = true; _shader = LoadShader(); }
                return _shader != null;
            }
        }

        public static bool Hides(float distance) => !Available && distance < HideDistance;

        public void Update(float distance)
        {
            SetLevel(Available ? Mathf.RoundToInt(Mathf.InverseLerp(Far, Near, distance) * MaxLevel) : 0);
        }

        public void Clear() => SetLevel(0);

        public void Destroy()
        {
            if (_mask != null) Object.Destroy(_mask);
            if (_material != null) Object.Destroy(_material);
            _mask = null;
            _material = null;
            Level = 0;
        }

        private void SetLevel(int level)
        {
            if (level > 0 && _mask == null) CreateMask();
            else if (level == Level) return;
            Level = level;
            if (_mask == null) return;
            if (level > 0)
            {
                _material.SetFloat(DropId, level / (float)Steps);
                _material.renderQueue = MaskQueue(level);
            }
            if (_mask.activeSelf != level > 0) _mask.SetActive(level > 0);
        }

        private void CreateMask()
        {
            if (_mesh == null)
            {
                _mesh = new Mesh { name = "CT_DitherMask", hideFlags = HideFlags.HideAndDontSave };
                _mesh.vertices = new[] { new Vector3(-1f, -1f, 0f), new Vector3(-1f, 3f, 0f), new Vector3(3f, -1f, 0f) };
                _mesh.triangles = new[] { 0, 1, 2 };
                _mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 1e6f);
            }
            if (_material == null) _material = new Material(_shader) { name = "CT_DitherMask", hideFlags = HideFlags.HideAndDontSave };
            _mask = new GameObject("CT_DitherMask");
            _mask.AddComponent<MeshFilter>().sharedMesh = _mesh;
            var r = _mask.AddComponent<MeshRenderer>();
            r.sharedMaterial = _material;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
        }

        private static Shader LoadShader()
        {
            AssetBundle bundle = null;
            try
            {
                using (var stream = typeof(ProximityFade).Assembly.GetManifestResourceStream(ResourceName))
                using (var data = new MemoryStream())
                {
                    if (stream == null) throw new FileNotFoundException(ResourceName);
                    stream.CopyTo(data);
                    bundle = AssetBundle.LoadFromMemory(data.ToArray());
                }
                var shaders = bundle != null ? bundle.LoadAllAssets<Shader>() : null;
                var shader = shaders != null && shaders.Length > 0 ? shaders[0] : null;
                if (shader != null && shader.isSupported) return shader;
                CtLog.Warn("[Players] dither shader is not usable here; close players are hidden instead");
            }
            catch (System.Exception e) { CtLog.Warn("[Players] dither shader: " + e.Message + "; close players are hidden instead"); }
            finally { if (bundle != null) bundle.Unload(false); }
            return null;
        }
    }
}
