using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal static class HeldItemPoses
    {
        internal struct Pose
        {
            public Quaternion Rotation;
            public Vector3 Grip;
            public float Scale;
        }

        internal sealed class Entry
        {
            public string Forward = "+Z", Up = "+Y";
            public Vector3 Tweak;
            public Vector3 Grip;
            public float Scale = 1f;

            public Entry Clone() => (Entry)MemberwiseClone();

            public Pose ToPose(bool left = false) => new Pose
            {
                Rotation = Quaternion.Euler(Tweak.x, left ? -Tweak.y : Tweak.y, left ? -Tweak.z : Tweak.z) * Quaternion.Inverse(Quaternion.LookRotation(Axis(Forward), Axis(Up))),
                Grip = left ? new Vector3(-Grip.x, Grip.y, Grip.z) : Grip,
                Scale = Scale > 0.001f ? Scale : 1f,
            };

            public string ToLine(string prefab) => string.Join(" ", prefab, Forward, Up, F(Tweak.x), F(Tweak.y), F(Tweak.z), F(Grip.x), F(Grip.y), F(Grip.z), F(Scale));

            public static bool TryParse(string line, out string prefab, out Entry entry)
            {
                prefab = null;
                entry = null;
                if (string.IsNullOrEmpty(line)) return false;
                var f = line.Split(new[] { ' ', '\t' }, System.StringSplitOptions.RemoveEmptyEntries);
                if (f.Length < 9 || Axis(f[1]) == Vector3.zero || Axis(f[2]) == Vector3.zero || Axis(f[1]) == Axis(f[2]) || Axis(f[1]) == -Axis(f[2])) return false;
                var n = new float[7];
                for (int i = 0; i < n.Length; i++)
                {
                    if (i == 6 && f.Length <= 9) { n[i] = 1f; break; }
                    if (!Num(f[3 + i], out n[i])) return false;
                }
                prefab = f[0];
                entry = new Entry
                {
                    Forward = f[1],
                    Up = f[2],
                    Tweak = new Vector3(n[0], n[1], n[2]),
                    Grip = new Vector3(n[3], n[4], n[5]),
                    Scale = n[6],
                };
                return true;
            }
        }

        private static readonly string[] Table =
        {
            "A_NullItem_Piton +Y +Z 0 0 0 1.5 -0.4 0 1",
            "Denizen_Rat +Y +Z 0 0 0 0 0 0 1",
            "Denizen_Roach_Flying_Ruby -Y -Z 0 0 0 0.5 -0.3 0 0.75",
            "Denizen_Roach_Gold +Z +Y 0 0 0 0.65 -0.4 -1.5 0.75",
            "Denizen_Roach_Gold_Navmesh -Z +Y 0 0 0 0.45 -0.4 0 1",
            "Denizen_Roach_Lemon -Z +Y 0 0 0 0.4 -0.4 0 1",
            "Denizen_Roach_Platinum -Z +Y 0 0 0 0.4 -0.4 0 1",
            "Denizen_Roach_Platinum_Navmesh -Z +Y 0 0 0 0.5 -0.4 0 1",
            "Denizen_Roach_Woolly +Z +Y 0 0 0 0.65 -0.4 -1.5 0.75",
            "Denizen_SlugGrub +Y -X 0 0 0 0 -0.4 -1.5 0.5",
            "Denizen_SlugGrub_Christmas +Y +Z 0 0 0 0.4 0.1 -1.5 0.5",
            "Denizen_SlugGrub_Sam +Y -X 0 0 0 0 -0.4 -1.5 0.5",
            "Denizen_Spider -Z +Y 0 0 0 0 0 0 1",
            "Item_10mm_Ammo +Y +Z 0 0 -15 0 -0.3 -1.5 0.5",
            "Item_Artifact_CraftCube +Z +Y 0 0 0 0.6 0.1 -1.5 0.75",
            "Item_Artifact_CraftCube_Dev +Z +Y 0 0 0 0 -0.9 0 1",
            "Item_Artifact_EVAGlove +Z +Y 15 5 0 0.25 0.3 -0.2 1",
            "Item_Artifact_Rapier +Y -Z 45 0 0 0.75 -0.2 -0.8 1",
            "Item_Artifact_Rebar_Return +Z +Y 0 0 0 0 -0.5 -0.85 1",
            "Item_Artifact_Remote -X +Y 0 -75 0 0.25 -0.05 -1.1 1",
            "Item_Artifact_Scissors -X +Z 0 0 15 0.9 -0.15 -0.6 0.75",
            "Item_Artifact_Timepiece -Y +Z 0 0 30 0.35 -0.3 -1.5 1",
            "Item_Artifact_Translocator -Y +Z 10 0 0 0.35 -0.45 -0.9 0.6",
            "Item_AutoPiton -Y -Z 15 0 30 0.45 -0.2 -1.2 1",
            "Item_BanHammer -X +Z 10 0 0 0.9 -0.3 -1.5 0.65",
            "Item_Bandage +Y +X 0 0 0 0.4 0 -1.5 0.7",
            "Item_BarnacleHook +Y +Z 25 0 0 0.35 -0.3 -0.9 0.7",
            "Item_BarnacleHook_Infinite +Y +Z 30 0 0 0.2 -0.6 -1.1 0.6",
            "Item_Beans +Z +Y 15 0 0 0.8 0 -1.4 0.75",
            "Item_Beans_Eaten -Z +Y -30 0 30 0.7 -0.1 -0.4 0.75",
            "Item_Beans_Periphery +Z +Y 15 0 0 1.05 0 -0.95 0.75",
            "Item_BlinkEye +Y +Z 0 0 0 0.6 0.4 -1 0.8",
            "Item_BlinkEye_Marionette +Y +Z 0 0 0 0.6 0.25 -1 0.8",
            "Item_CandyCauldron +Z +Y 0 0 0 0.5 -0.25 -1.4 0.65",
            "Item_CandyCauldron_Empty +Z +Y -15 0 15 0.5 -0.3 0 1",
            "Item_Cleaver +X +Z 35 0 0 1.1 -0.35 -1.05 0.8",
            "Item_ClimbingPick -X +Z 20 0 0 1.5 -0.15 -0.9 0.65",
            "Item_Cocoa_Empty -Z +Y -30 0 15 0.8 0 0 1",
            "Item_Cocoa_Full -Z +Y 0 0 0 0.8 0 0 1",
            "Item_Component_Handwheel +Y +Z 20 10 45 0.5 -0.2 -0.8 0.5",
            "Item_Crossbow -Z +X 0 0 0 0.2 -0.3 -0.95 1",
            "Item_Cryogun +Y +Z 0 0 0 0.55 -0.2 -0.95 1",
            "Item_EntityScanner -X -Z 10 0 0 0 -0.3 -0.95 0.8",
            "Item_Flaregun +Y -Z 0 0 0 0 0 -1 1",
            "Item_Flaregun_Ammo +Y +Z 0 0 0 0.6 -0.45 -1.5 1",
            "Item_Flashgun -Z +X 0 0 0 0 -0.3 -0.9 1",
            "Item_Flashlight +Y -Z 5 0 0 0.6 -0.25 -0.95 1",
            "Item_Floppy_Lost -Y +Z 0 0 -15 0.3 -0.6 -1.5 0.75",
            "Item_Floppy_T1 -Y +Z 0 0 -15 0.3 -0.6 -1.5 0.75",
            "Item_Floppy_T1_Notes +Y -Z 0 0 -15 0.3 -0.6 -1.5 0.75",
            "Item_Floppy_T1_RandomItem -Y +Z 0 0 -15 0.3 -0.6 -1.5 0.75",
            "Item_Floppy_T2 -Y +Z 15 0 -15 0.3 -0.6 -1.5 0.75",
            "Item_Floppy_T3 -Y +Z 0 0 -15 0.3 -0.6 -1.5 0.75",
            "Item_Floppy_Test -Y +Z 0 0 -15 0.3 -0.6 -1.5 0.75",
            "Item_Floppy_Variant -Y +Z 0 0 -15 0.3 -0.7 -1.5 0.75",
            "Item_Food_Bar +Y +Z 10 0 0 1 -0.4 -1.5 0.6",
            "Item_Food_Cookie +Y +Z 15 0 0 0.4 -0.5 -1.5 0.65",
            "Item_Food_Fruit +Y -X 10 0 0 0.4 -0.3 -1.5 0.75",
            "Item_Food_Meat +Y +X 20 0 0 0.3 -0.35 -1.5 0.75",
            "Item_GrapplePiton -Y -Z 15 0 30 0.6 -0.25 -1.5 0.75",
            "Item_Grenade_Piton +Y -Z 5 0 0 0.5 -0.1 -1.35 0.75",
            "Item_Grenade_Piton_Primed +Y -Z 0 0 0 0 -0.1 -1.35 0.75",
            "Item_Hammer -X +Z 20 0 0 1.5 -0.15 -0.9 0.65",
            "Item_Hammer_Cosmetic_Wrench -X +Z 20 0 0 1.4 -0.4 -0.4 1",
            "hammer-wrench -X +Z 20 0 0 1.983 -0.402 -0.738 0.65",
            "hammer-wrench-red -X +Z 20 0 0 1.983 -0.402 -0.738 0.65",
            "Item_Handgun +Z +X 0 165 0 0.8 -0.2 -1 1",
            "Item_Handgun_Debug +Z +X 0 165 0 0.8 -0.2 -1 1",
            "Item_Injector +Y +Z 25 0 -30 0 0.15 -0.8 1",
            "Item_Inoculator +Y +Z 30 0 -30 0 0.15 -0.8 1",
            "Item_Machinegun -Y +X 0 90 0 0.6 -0.6 -0.6 0.75",
            "Item_Milk +Z +Y 0 0 0 1.2 -0.4 -0.8 0.8",
            "Item_Milk_Empty +Z +Y 0 0 0 0.85 -0.25 -1.3 1",
            "Item_Milk_Rho +Z +Y 0 0 0 1.2 -0.35 -1 1",
            "Item_Note_01 -Y -Z 0 0 0 0.6 -0.9 0 1",
            "Item_Note_02_Bloody -Y -Z 0 0 0 0.6 -0.9 0 1",
            "Item_Note_03_Torn -Y -Z 0 0 0 0.6 -0.9 0 1",
            "Item_Other_Key_01 +Y +Z 5 45 15 0 -0.3 -1.5 0.75",
            "Item_Pillbottle +Y +Z 0 -20 15 0.6 -0.3 -1.5 0.75",
            "Item_Pipewrench -X +Z 20 0 0 0.7 -0.2 -0.8 0.8",
            "Item_Piton +Y +Z 0 20 -15 0.35 -0.1 -1.5 0.75",
            "Item_Piton_Bone +Y +Z 15 0 -15 0.15 -0.15 -1.5 1",
            "Item_Piton_Holiday +Y +Z 0 0 -15 0.55 -0.35 0 0.75",
            "Item_Powercell -Z +Y 45 30 0 0.6 -0.35 -0.1 0.85",
            "Item_Radio -Y +Z 15 0 -15 0 -0.4 -1.15 1",
            "Item_Rebar +Y -Z 30 0 -15 0.1 -0.5 -0.65 1",
            "Item_RebarRope +Y -Z 30 0 -15 -0.35 -0.6 -0.8 1",
            "Item_RebarRope_Holiday +Y -Z 0 0 -15 -0.4 -0.7 -0.8 1",
            "Item_Rebar_Bone +Y -Z 20 -10 -5 0.15 -0.25 -0.6 1",
            "Item_Rebar_Explosive +Y -Z 20 -10 -5 0.15 -0.4 -0.65 1",
            "Item_Rebar_Holiday +Y -Z 0 0 -15 -0.6 -0.6 0 1",
            "Item_RhoStone +Y +Z 0 0 0 0.45 -0.2 -0.4 0.9",
            "Item_Rope +Y +Z 0 0 -45 -0.3 -0.5 0 1",
            "Item_Rubble +X +Y 0 -40 0 0.5 0.75 -0.9 1",
            "Item_Temp +X +Y 0 0 -15 0 -1 0 1",
            "Item_Trinket_Base +X +Y 0 0 -15 0 -1 0 1",
            "Item_Trinket_Beta -Y -Z 0 0 0 0.5 -0.3 0 1",
            "Item_Trinket_CalmingBuddy -Y +Z 0 0 0 0 -0.4 0 1",
            "Item_Trinket_Carabiner +Y +Z 0 0 -15 0 -0.5 0 1",
            "Item_Trinket_Chalk +Y +Z 0 0 0 -0.3 -0.5 0 1",
            "Item_Trinket_ClimbingShoes -X +Y 0 0 45 -0.35 0 0 1",
            "Item_Trinket_EmployeeID +Y +Z 0 180 0 0.5 -0.6 0 1",
            "Item_Trinket_Headlamp -Z +Y 0 30 0 0 -0.3 0 1",
            "Item_Trinket_Helmet +Y +Z 0 0 0 0.35 0.15 -0.3 1",
            "Item_Trinket_MassDamper -Y +Z 0 0 0 0.6 -0.2 0 1",
            "Item_Trinket_MoonRock +X +Z 0 0 15 0.3 -0.3 0 1",
            "Item_Trinket_Nugget +X +Y 0 0 0 0.4 -0.3 0 1",
            "Item_Trinket_PhotoOfHome -Y +Z 0 0 0 0.6 -0.6 0 1",
            "Item_Trinket_Pouch -Y -Z 0 0 0 0 0 0 1",
            "Item_Trinket_PulsePump -Y +Z 20 0 -15 0 -0.1 -0.65 1",
            "Item_Wine +Z +Y 0 0 0 0.65 -0.2 -1.2 0.7",
            "Item_Wine_Empty +Z +Y 0 0 0 0.5 -0.2 -1.5 0.75",
        };

        private static Dictionary<string, Entry> _entries;
        private static readonly Dictionary<string, Entry> _overrides = new Dictionary<string, Entry>();

        public static bool TryGet(string prefab, bool left, out Pose pose)
        {
            if (TryGetEntry(prefab, out var e)) { pose = e.ToPose(left); return true; }
            pose = default;
            return false;
        }

        public static bool TryGetEntry(string prefab, out Entry entry)
        {
            if (_entries == null) Parse();
            entry = null;
            if (prefab == null) return false;
            return _overrides.TryGetValue(prefab, out entry) || _entries.TryGetValue(prefab, out entry);
        }

        public static bool TryGetBuiltIn(string prefab, out Entry entry)
        {
            if (_entries == null) Parse();
            entry = null;
            return prefab != null && _entries.TryGetValue(prefab, out entry);
        }

        public static void Override(string prefab, Entry entry)
        {
            if (string.IsNullOrEmpty(prefab)) return;
            if (entry == null) _overrides.Remove(prefab); else _overrides[prefab] = entry.Clone();
        }

        private static void Parse()
        {
            _entries = new Dictionary<string, Entry>();
            foreach (var line in Table)
                if (Entry.TryParse(line, out var prefab, out var e)) _entries[prefab] = e;
        }

        private static bool Num(string s, out float v) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);

        private static string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        internal static Vector3 Axis(string s)
        {
            switch (s)
            {
                case "+X": return Vector3.right;
                case "-X": return Vector3.left;
                case "+Y": return Vector3.up;
                case "-Y": return Vector3.down;
                case "+Z": return Vector3.forward;
                case "-Z": return Vector3.back;
            }
            return Vector3.zero;
        }
    }
}
