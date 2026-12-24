using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal static class ViewRoots
    {
        public const int SourceBits = 5;
        public const byte Item = 2, Bag = 4, BagMesh = 5, Effects = 6, BagItem = 7;
        public const int MaxBagItems = 25;
        public const byte MainCam = 0, OverlayCam = 1, BagCam = 2;

        private static readonly FieldInfo _effectsRoot = AccessTools.Field(typeof(ENT_Player), "effectsRoot");
        private static readonly FieldInfo _perkIconHolder = AccessTools.Field(typeof(ENT_Player), "perkIconHolder");
        private static readonly FieldInfo _uiInteract = AccessTools.Field(typeof(ENT_Player.Hand), "uiInteract");
        private static readonly FieldInfo _bagRenderer = AccessTools.Field(typeof(Inventory), "bagRenderer");
        private static readonly FieldInfo _showingInventory = AccessTools.Field(typeof(Inventory), "showingInventory");
        private static readonly string[] HudFields =
        {
            "vignetteParent", "damageDirectionIndicators", "uiMeterLayoutRoot", "runInfoRoot", "timer", "ascentTracker", "ascentRateTracker",
            "scoreTracker", "highScoreTracker", "descriptorText", "noHandholdsIcon", "crosshair", "crosshairController",
        };

        public static Camera BagCamera
        {
            get
            {
                var inv = Inventory.instance;
                return inv != null && inv.bagHandler != null ? inv.bagHandler.bagCamera : null;
            }
        }

        public static Camera Cam(ENT_Player p, byte cam)
        {
            var found = cam == OverlayCam ? p.overlayCam : cam == BagCam ? BagCamera : p.cam;
            return found != null ? found : p.overlayCam != null ? p.overlayCam : p.cam;
        }

        public static byte CamFor(ENT_Player p, int layer)
        {
            int bit = 1 << layer;
            if ((p.cam.cullingMask & bit) != 0) return MainCam;
            if (Sees(p.overlayCam, bit)) return OverlayCam;
            return Sees(BagCamera, bit) ? BagCam : MainCam;
        }

        private static bool Sees(Camera cam, int bit) => cam != null && cam.isActiveAndEnabled && (cam.cullingMask & bit) != 0;

        public static bool BagOpen
        {
            get
            {
                var inv = Inventory.instance;
                if (inv == null || inv.bagHandler == null) return false;
                if (_showingInventory != null) return (bool)_showingInventory.GetValue(inv);
                return BagCamera != null && BagCamera.isActiveAndEnabled;
            }
        }

        public static Transform Live(ENT_Player p, int source)
        {
            if (source < Item) return p.hands != null && source < p.hands.Length && p.hands[source] != null ? p.hands[source].handModel : null;
            if (source < Bag)
            {
                var item = p.hands != null && source - Item < p.hands.Length ? p.hands[source - Item]?.GetHandItem() : null;
                return item != null ? item.transform : null;
            }
            var inv = Inventory.instance;
            if (source == Bag) return inv != null && inv.bagHandler != null ? inv.bagHandler.transform : null;
            if (source == BagMesh) return inv != null ? AsTransform(_bagRenderer?.GetValue(inv)) : null;
            return source == Effects ? AsTransform(_effectsRoot?.GetValue(p)) : null;
        }

        public static Transform Except(ENT_Player p, int source)
        {
            if (source < Item) return Live(p, source + Item);
            return source == Bag && Inventory.instance != null ? Inventory.instance.itemRoot : null;
        }

        public static void Hud(ENT_Player p, List<KeyValuePair<string, Transform>> into)
        {
            into.Clear();
            var ui = CL_UIManager.instance;
            if (ui != null)
                foreach (string name in HudFields) Add(into, name, FieldOf(ui, name));
            if (p == null) return;
            Add(into, "perks", _perkIconHolder?.GetValue(p));
            for (int i = 0; p.hands != null && i < p.hands.Length && i < 2; i++)
                if (p.hands[i] != null) Add(into, "interact" + i, _uiInteract?.GetValue(p.hands[i]));
            for (int i = into.Count - 1; i >= 0; i--)
                if (TooWide(ui, into[i].Value) || Nested(into, i)) into.RemoveAt(i);
        }

        private static bool TooWide(CL_UIManager ui, Transform t) =>
            ui != null && (ui.transform.IsChildOf(t)) || t.TryGetComponent<Canvas>(out var canvas) && canvas.isRootCanvas;

        private static bool Nested(List<KeyValuePair<string, Transform>> all, int index)
        {
            var t = all[index].Value;
            for (int i = 0; i < all.Count; i++)
                if (i != index && (all[i].Value == t ? i < index : t.IsChildOf(all[i].Value))) return true;
            return false;
        }

        private static readonly Dictionary<string, FieldInfo> _uiFields = new Dictionary<string, FieldInfo>();

        private static object FieldOf(CL_UIManager ui, string name)
        {
            if (!_uiFields.TryGetValue(name, out var field)) _uiFields[name] = field = typeof(CL_UIManager).GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return field?.GetValue(ui);
        }

        private static void Add(List<KeyValuePair<string, Transform>> into, string name, object value)
        {
            if (value is IList list)
            {
                for (int i = 0; i < list.Count; i++) Add(into, name + i, list[i]);
                return;
            }
            var t = AsTransform(value);
            if (t != null) into.Add(new KeyValuePair<string, Transform>(name, t));
        }

        private static Transform AsTransform(object value)
        {
            if (value is GameObject go) return go != null ? go.transform : null;
            return value is Component c && c != null ? c.transform : null;
        }

        public static bool Decompose(Transform cam, Transform t, out Vector3 pos, out Quaternion rot, out Vector3 scale)
        {
            var world = t.localToWorldMatrix;
            var inv = Quaternion.Inverse(cam.rotation);
            pos = inv * (t.position - cam.position);
            Vector3 x = inv * (Vector3)world.GetColumn(0), y = inv * (Vector3)world.GetColumn(1), z = inv * (Vector3)world.GetColumn(2);
            scale = new Vector3(x.magnitude, y.magnitude, z.magnitude);
            rot = Quaternion.identity;
            if (scale.x < 1e-5f || scale.y < 1e-5f) return false;
            if (scale.z < 1e-5f) z = Vector3.Cross(x, y);
            rot = Quaternion.LookRotation(z, y);
            if (Vector3.Dot(rot * Vector3.right, x) < 0f) scale.x = -scale.x;
            return true;
        }
    }
}
