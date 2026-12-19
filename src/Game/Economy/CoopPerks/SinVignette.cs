using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace ClimbTogether.Game.Economy.CoopPerks
{
    internal static class SinVignette
    {
        public const string Name = "ct_strength";
        public const string Template = "boost";
        public static readonly Color Tint = new Color(1f, 0.55f, 0.2f, 0.09f);

        private static readonly AccessTools.FieldRef<CL_UIManager, Dictionary<string, CL_UIManager.Vignette>> Dict =
            AccessTools.FieldRefAccess<CL_UIManager, Dictionary<string, CL_UIManager.Vignette>>("vignetteDict");

        private static CL_UIManager _ui;
        private static CL_UIManager.Vignette _v;

        public static float Level(float bonus) => bonus <= 0.001f ? 0f : Mathf.Pow(Mathf.Clamp01(bonus / StrengthInNumbers.Cap), 0.7f);

        internal static void Set(float bonus)
        {
            var ui = CL_UIManager.instance;
            if (ui == null) return;
            if ((_ui != ui || _v == null || _v.image == null) && !Attach(ui)) return;
            _v.SetLerpTarget(Level(bonus));
        }

        internal static void Clear()
        {
            if (_v != null && _v.image != null) _v.SetLerpTarget(0f);
        }

        private static bool Attach(CL_UIManager ui)
        {
            _ui = ui;
            _v = null;
            var dict = Dict(ui);
            if (dict == null || ui.vignettes == null) return false;
            if (dict.TryGetValue(Name, out var mine) && mine.image != null) { _v = mine; return true; }
            if (!dict.TryGetValue(Template, out var src) || src.image == null) return false;
            var go = Object.Instantiate(src.image.gameObject, src.image.transform.parent);
            go.name = "CT Strength Vignette";
            go.transform.SetSiblingIndex(src.image.transform.GetSiblingIndex() + 1);
            var img = go.GetComponent<Image>();
            img.color = Color.clear;
            img.raycastTarget = false;
            _v = new CL_UIManager.Vignette { name = Name, image = img, color = Tint, fadeSpeed = 1f };
            _v.SetLerpTarget(0f);
            ui.vignettes.Add(_v);
            dict[Name] = _v;
            return true;
        }

        public static string Describe() => _v == null || _v.image == null ? "vignette not attached" : $"vignette target {_v.image.color.a:0.000} amount {_v.GetAmount():0.000}";
    }
}
