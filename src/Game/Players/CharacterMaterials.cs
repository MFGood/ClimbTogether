using System.Collections.Generic;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal static class CharacterMaterials
    {
        public const string GameShaderName = "Dark Machine/SHDR_Base";

        private static readonly (string name, float value)[] Frozen =
        {
            ("_Wiggle", 0f), ("_WiggleSpeed", 0f), ("_WorldWiggleModifier", 0f), ("_Shimmer", 0f), ("_ROUNDMULT", 500f),
            ("_Shading", 0.9f), ("_Bright", 0f), ("_DitherAmount", 0.2f), ("_CorruptDistance", 1f), ("_IgnoreFog", 0f),
        };

        private static readonly Dictionary<Material, Material> _converted = new Dictionary<Material, Material>();
        private static Shader _shader;
        private static bool _globalsLogged;

        public static Shader GameShader
        {
            get
            {
                if (_shader != null) return _shader;
                _shader = Shader.Find(GameShaderName);
                if (_shader == null)
                    foreach (var s in Resources.FindObjectsOfTypeAll<Shader>())
                        if (s != null && s.name == GameShaderName) { _shader = s; break; }
                if (_shader == null) CtLog.Warn("[Characters] game shader " + GameShaderName + " not found; models keep their own shaders");
                return _shader;
            }
        }

        public static void Apply(Renderer[] renderers)
        {
            var shader = GameShader;
            if (shader == null) return;
            foreach (var r in renderers)
            {
                if (r == null) continue;
                var mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++) mats[i] = Convert(mats[i], shader);
                r.sharedMaterials = mats;
            }
            LogGlobalsOnce();
        }

        private static Material Convert(Material src, Shader shader)
        {
            if (src == null || src.shader == shader) return src;
            if (_converted.TryGetValue(src, out var m) && m != null) return m;
            m = new Material(shader) { name = src.name + " (CT)" };
            if (src.HasProperty("_MainTex") && m.HasProperty("_MainTex"))
            {
                m.mainTexture = src.mainTexture;
                m.mainTextureScale = src.mainTextureScale;
                m.mainTextureOffset = src.mainTextureOffset;
            }
            if (src.HasProperty("_Color") && m.HasProperty("_Color")) m.color = src.color;
            bool emits = src.IsKeywordEnabled("_EMISSION") && src.HasProperty("_EmissionColor");
            if (m.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor", emits ? src.GetColor("_EmissionColor") : Color.black);
            if (m.HasProperty("_Emission")) m.SetTexture("_Emission", emits && src.HasProperty("_EmissionMap") ? src.GetTexture("_EmissionMap") : null);
            foreach (var (name, value) in Frozen)
                if (m.HasProperty(name)) m.SetFloat(name, value);
            _converted[src] = m;
            return m;
        }

        public static void FreezeGlobals(MaterialPropertyBlock mpb)
        {
            mpb.SetFloat("_USEJITTER", 0f);
        }

        private static void LogGlobalsOnce()
        {
            if (_globalsLogged) return;
            _globalsLogged = true;
            var m = _converted.Count > 0 ? First() : null;
            CtLog.Info($"[Characters] game shader globals: _USEJITTER={Shader.GetGlobalFloat("_USEJITTER")} _ROUND={Shader.GetGlobalInt("_ROUND")} " +
                $"_WORLDWIGGLE={Shader.GetGlobalVector("_WORLDWIGGLE")} _WORLDWARP={Shader.GetGlobalVector("_WORLDWARP")}" +
                (m != null && m.HasProperty("_ROUNDMULT") ? $" model _ROUNDMULT={m.GetFloat("_ROUNDMULT")} _Shading={m.GetFloat("_Shading")} _Bright={m.GetFloat("_Bright")}" : ""));
        }

        private static Material First()
        {
            foreach (var v in _converted.Values) if (v != null) return v;
            return null;
        }
    }
}
