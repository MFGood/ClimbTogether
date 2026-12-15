using System.Collections.Generic;
using ClimbTogether.Game.Players;
using UnityEngine;

namespace ClimbTogether.UI
{
    internal static class CharacterPreview
    {
        private const float BodyHeight = 1.8f;
        private const float Spacing = 25f;
        private const float DegreesPerSecond = 40f;
        private static readonly Vector3 Origin = new Vector3(0f, -3000f, 0f);

        private sealed class Slot
        {
            public string Id;
            public Transform Pivot;
            public CharacterModel Model;
            public Camera Camera;
            public RenderTexture Texture;
        }

        private static readonly Dictionary<string, Slot> _slots = new Dictionary<string, Slot>();
        private static readonly HashSet<string> _failed = new HashSet<string>();
        private static GameObject _stage;
        private static bool _stageFailed;
        private static int _layer = -1;
        private static bool _active;
        private static UnityEngine.Rendering.SphericalHarmonicsL2 _ambient;

        public static Texture Get(string id, int width, int height)
        {
            if (string.IsNullOrEmpty(id)) return null;
            if (_slots.TryGetValue(id, out var s)) return s.Texture;
            if (_failed.Contains(id)) return null;
            var asset = CharacterLibrary.Get(id);
            if (asset == null) { _failed.Add(id); return null; }
            if (!EnsureStage()) return null;

            s = new Slot { Id = id };
            var pivot = new GameObject("CT_Preview_" + id).transform;
            pivot.SetParent(_stage.transform, false);
            pivot.localPosition = Vector3.right * (_slots.Count * Spacing);
            s.Pivot = pivot;
            s.Model = CharacterModel.Create(asset, pivot, Vector3.zero, BodyHeight, false);
            if (s.Model == null) { Object.Destroy(pivot.gameObject); _failed.Add(id); return null; }
            s.Model.Animator.updateMode = AnimatorUpdateMode.UnscaledTime;
            foreach (var t in s.Model.Root.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = _layer;
            var mpb = new MaterialPropertyBlock();
            foreach (var r in s.Model.Root.GetComponentsInChildren<Renderer>(true))
            {
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = false;
                r.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
                r.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.CustomProvided;
                r.GetPropertyBlock(mpb);
                mpb.CopySHCoefficientArraysFrom(new[] { _ambient });
                mpb.SetFloat("_Glossiness", 0f);
                mpb.SetFloat("_Metallic", 0f);
                r.SetPropertyBlock(mpb);
            }

            s.Texture = new RenderTexture(width, height, 16, RenderTextureFormat.ARGB32) { name = "CT_Preview_" + id, filterMode = FilterMode.Point, antiAliasing = 1 };
            s.Texture.Create();
            float h = BodyHeight * Mathf.Max(0.1f, asset.Scale);
            var cam = new GameObject("CT_PreviewCamera").AddComponent<Camera>();
            cam.transform.SetParent(pivot.parent, false);
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.07f, 0.07f, 0.07f, 1f);
            cam.cullingMask = 1 << _layer;
            cam.fieldOfView = 26f;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 30f;
            cam.allowHDR = false;
            cam.allowMSAA = false;
            cam.targetTexture = s.Texture;
            float dist = h * 0.62f / Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
            var center = pivot.localPosition + Vector3.up * (h * 0.5f);
            cam.transform.localPosition = center + new Vector3(0f, h * 0.12f, dist);
            cam.transform.LookAt(cam.transform.parent.TransformPoint(center));
            cam.enabled = _active;
            s.Camera = cam;
            _slots[id] = s;
            CtLog.Info($"[UI] character preview {id}: {width}x{height}, layer {_layer}");
            return s.Texture;
        }

        public static void SetActive(bool on)
        {
            _active = on;
            if (_stage != null && _stage.activeSelf != on) _stage.SetActive(on);
            foreach (var s in _slots.Values) if (s.Camera != null) s.Camera.enabled = on;
        }

        public static void Tick()
        {
            if (!_active) return;
            float step = Time.unscaledDeltaTime * DegreesPerSecond;
            foreach (var s in _slots.Values) if (s.Pivot != null) s.Pivot.Rotate(0f, step, 0f, Space.Self);
        }

        private static bool EnsureStage()
        {
            if (_stage != null) return true;
            if (_stageFailed) return false;
            _layer = FreeLayer();
            if (_layer < 0) { _stageFailed = true; CtLog.Warn("[UI] no free layer for character previews"); return false; }
            _stage = new GameObject("CT_CharacterPreviewStage");
            Object.DontDestroyOnLoad(_stage);
            _stage.transform.position = Origin;
            AddLight("Key", new Vector3(35f, 205f, 0f), new Color(1f, 0.96f, 0.9f), 1.05f);
            AddLight("Fill", new Vector3(15f, 120f, 0f), new Color(0.75f, 0.82f, 1f), 0.45f);
            AddLight("Rim", new Vector3(20f, 20f, 0f), Color.white, 0.6f);
            _ambient = new UnityEngine.Rendering.SphericalHarmonicsL2();
            _ambient.AddAmbientLight(new Color(0.28f, 0.28f, 0.3f));
            _stage.SetActive(_active);
            return true;
        }

        public static void Shutdown()
        {
            foreach (var s in _slots.Values)
            {
                if (s.Camera != null) s.Camera.targetTexture = null;
                if (s.Texture != null) { s.Texture.Release(); Object.Destroy(s.Texture); }
            }
            _slots.Clear();
            _failed.Clear();
            if (_stage != null) Object.Destroy(_stage);
            _stage = null;
            _stageFailed = false;
            _active = false;
        }

        private static void AddLight(string name, Vector3 euler, Color color, float intensity)
        {
            var light = new GameObject("CT_Preview" + name).AddComponent<Light>();
            light.transform.SetParent(_stage.transform, false);
            light.transform.rotation = Quaternion.Euler(euler);
            light.type = LightType.Directional;
            light.color = color;
            light.intensity = intensity;
            light.cullingMask = 1 << _layer;
            light.shadows = LightShadows.None;
            light.renderMode = LightRenderMode.ForcePixel;
        }

        private static int FreeLayer()
        {
            for (int i = 31; i >= 8; i--)
                if (string.IsNullOrEmpty(LayerMask.LayerToName(i))) return i;
            return -1;
        }

        public static string Describe()
        {
            var sb = new System.Text.StringBuilder($"stage={(_stage != null ? "yes" : "no")} active={_active} layer={_layer}");
            foreach (var s in _slots.Values) sb.Append($" | {s.Id} cam={(s.Camera != null && s.Camera.enabled)} rot={s.Pivot?.localEulerAngles.y:0}");
            return sb.ToString();
        }
    }
}
