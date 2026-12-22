[Русский](README_RU.md)

# Character models

Each player is shown to the others as an animated 3D character. The model follows the
player: it walks, climbs with its hands on the real grip points, holds the items from the player's
hands, reloads, swings the hammer and shows gun recoil.

Only the chosen character's id is sent over the network. Other players see your character if they
have the same character installed; otherwise they see Neko, the default character.

## Included characters

| Folder | Name | Rig | Notes |
|---|---|---|---|
| `neko` | Neko | Humanoid | small character with elastic arms; shown when a player has not picked a character |
| `soach` | Soach | Generic | the trader beetle from the game, three-segment arms |
| `miku` | Miku | Humanoid | Mixamo rig with idle, walk, sprint, crouch, jump, air and landing animations |
| `gordon` | Gordon Freeman | Humanoid | Valve biped rig |

## Installing a character

The characters from this folder are installed together with the mod from Thunderstore. To add one by
hand:

1. Copy the character's folder (for example `models/neko`) into the `characters` folder next to
   `ClimbTogether.dll`:
   - r2modman / Thunderstore: `<profile>\BepInEx\plugins\<Author>-ClimbTogether\characters\neko\`
   - manual install: `<game>\BepInEx\plugins\ClimbTogether\characters\neko\`
2. Start the game, open the multiplayer menu (**F7**), go to the **CHARACTERS** tab and pick the
   character. The choice is saved as `Character = neko` in `BepInEx\config\climbtogether.coop.cfg`.

A character folder holds exactly two files: `character.json` and `<id>.ctbundle`.

## Making a new character

### What you need

- **Unity 6000.3.9f1**, the same version the game uses. A bundle built with another version may fail
  to load.
- A model with a skeleton and at least two looping animations: idle and walk (FBX is the easiest).

### 1. Prepare the model

- Meters, Y up, the character faces +Z (Unity's forward), the feet stand at the origin.
- The size does not matter: the mod scales the model to the player's height, multiplied by `scale`
  from `character.json`.
- The arms must be a clean bone chain from the shoulder to the hand. The mod's IK moves the hands
  to climbing grips and held items, and can stretch the arms when a grip is far away.
- Materials: the mod replaces every shader with the game shader `Dark Machine/SHDR_Base` and keeps only
  the main texture (`_MainTex`) and the color (`_Color`). Normal maps, metallic maps and the like are
  dropped. For a crisp pixel look, set the textures to Point filtering without mipmaps.

### 2. Import into Unity

- **Rig**: `Humanoid` when the skeleton fits Unity's humanoid layout. Otherwise use `Generic` with
  *Avatar Definition* = *Create From This Model* (creatures with more legs or extra arm segments).
  The clips must be made for that exact skeleton.
- Turn on *Loop Time* for the idle and walk clips.

### 3. Build the prefab

- The prefab root must have an `Animator` with the controller and a **valid Avatar**. Without it the
  mod refuses the character and shows the default avatar. Turn off *Apply Root Motion*.
- Use only built-in Unity components. Your own scripts cannot be loaded from a bundle into the game.
- Built-in constraints (Aim, LookAt, Rotation, Position, Parent) are allowed, for example an
  `AimConstraint` that turns the head towards a child of `Aim`.
- Add these named transforms (they are found by name anywhere under the prefab):

| Name | Who moves it | Purpose |
|---|---|---|
| `Target_GripL`, `Target_GripR` | the mod, every frame | the point the hand holds onto while climbing; rotation = view. Created if missing |
| `Aim` | the mod rotates it to the view direction; the position is yours, or the shoulders' with `aimFollow` | put hold points, recoil points, look targets etc. under it |
| `Socket_HandL`, `Socket_HandR` | you (usually a child of the hand bone) | where a held item is attached; defaults to the hand bone |
| `ItemAim_L`, `ItemAim_R` | you (for example a child of `Aim`, animated by clips) | if present, the held item takes this rotation; lets a swing tilt the hammer or recoil kick the gun up |

How each item sits in the hand (rotation, grip point, size) is set by the mod itself. The character
only provides the socket and, optionally, `ItemAim_*`.

### 4. Animator controller

The mod contains no animations. Every frame it writes the parameters below into the Animator, and
the controller decides what to play. Declare only the parameters you need, with the given type;
undeclared ones are skipped.

| Name | Type | Meaning |
|---|---|---|
| `Speed` | float | walk speed: 0 when not moving, otherwise the measured speed (at least 1.5 m/s while WASD is held) |
| `PlanarSpeed` | float | measured horizontal speed, m/s |
| `VerticalSpeed` | float | measured vertical speed, m/s |
| `MoveX`, `MoveY` | float | WASD in the player's local axes, -1..1 (X right, Y forward) |
| `Pitch` | float | view pitch in degrees, negative looks up |
| `Grounded` | bool | on the ground (with 0.25 s grace) and not swimming |
| `Crouch`, `Sprint`, `Swim`, `Hanging`, `Dead` | bool | player state |
| `GripL`, `GripR` | bool | that hand holds onto something (climbing) |
| `ReachL`, `ReachR` | float | distance from the shoulder to that hand's grip point, in arm lengths |
| `HoldL`, `HoldR` | bool | an item is in that hand |
| `ItemL`, `ItemR` | int | 0 = empty, otherwise the item id (see `itemIds`) |
| `ReloadingL`, `ReloadingR` | bool | the weapon in that hand is reloading (max 4 s) |
| `ReloadL`, `ReloadR` | trigger | reload started |
| `FireL`, `FireR` | trigger | the gun in that hand fired a shot |
| `SwingL`, `SwingR` | trigger | melee swing (hammer, rapier) |
| `SwingChargedL`, `SwingChargedR` | trigger | fired together with `Swing*` when the swing was charged |
| `Jump` | trigger | took off moving upward; set for one frame only, so a state that cannot take it then never replays the jump later |

A typical setup:

- base layer: a 1D blend tree on `Speed` between idle and walk;
- one layer per arm with an avatar mask that touches no bones (only `Aim/ItemAim_*`): states *free*,
  *grip*, *hold*, *swing*, *recoil*, *reload* that only animate the IK weights below.

### 5. Arm IK

After the Animator and the constraints, the mod runs a two-bone IK with arm stretch. The hand goes to
the weighted average of the arm's targets. The weights are Animator float parameters that your clips
drive: add a float parameter (for example `IK_GripL`) to the controller and an animation curve with
the same name to the clip. The total weight (capped at 1) blends between the animated pose and the IK
pose; all weights at 0 means pure animation.

Example for the left arm (the right one is the same with `R`):

| Target transform | Weight parameter | When the clip raises it |
|---|---|---|
| `Target_GripL` | `IK_GripL` | `GripL` is true (climbing) |
| `HoldPoint_L` (child of `Aim`, at chest height) | `IK_HoldL` | `HoldL` is true (holding an item) |
| `Recoil_L` (child of `Aim`, a bit up and back from the hold point) | `IK_RecoilL` | a short spike on `FireL` |

Without a grip target the hands do not reach for the climbing grips. With the names above the
exporter (step 6) finds the targets by itself.

### 6. Export the character

Copy [`tools/Editor/CharacterExporter.cs`](tools/Editor/CharacterExporter.cs) into your Unity project,
into any folder named `Editor` (for example `Assets/Editor/`). Open
**ClimbTogether > Character Exporter**, drag the prefab in, fill in the name, author and scale and
press **Export bundle and character.json**.

The exporter:

- checks the prefab: Animator with an Avatar and a controller, no scripts, the Unity version, the model
  faces +Z, the left hand is on the left, the feet stand at 0, materials have textures, the mod's
  parameters have the right types;
- finds the IK targets: for every float parameter `IK_<Name>L` / `IK_<Name>R` it looks for a transform
  named `Target_<Name>L`, `<Name>Point_L`, `<Name>_L` or `<Name>L` (the same with `R`);
- measures `modelHeight` and fills in the prefab path, Unity version, size and hash;
- builds `<id>.ctbundle` and writes `character.json` into `Build/<id>/` (the output folder can be
  changed). This folder is the ready character.

**Check** runs the same checks without building. The settings are read back from
`Build/<id>/character.json` (or from a `character.json` next to the prefab), so the next export is one
click. For a Generic rig open **Arms** and list the arm bones from the upper arm to the hand.

Batch mode:

```
Unity.exe -batchmode -quit -projectPath <project> -executeMethod ClimbTogether.CharacterTools.CharacterExporter.ExportBatch -ctPrefab Assets/Hero/hero.prefab -ctOut Build/hero
```

### 7. `character.json` reference

The exporter writes this file. The tables below explain the fields if you want to edit it by hand.

| Field | Required | Meaning |
|---|---|---|
| `format` | yes | `2` |
| `id` | yes | the folder name; letters, digits, `_`, `-`, `.`; up to 48 characters |
| `displayName` | no | the name shown on the card in the CHARACTERS tab |
| `author` | no | who made the model |
| `bundle` | yes | the bundle file name, `<id>.ctbundle` |
| `prefab` | yes | the prefab's asset path in lower case, for example `assets/characters/neko/neko.prefab` |
| `unityVersion` | no | the Unity version the bundle was built with; a mismatch is logged as a warning |
| `modelHeight` | no | the model's height in its own units (feet to the top of the head); default 1.8 |
| `scale` | no | size relative to the player's height, 0.25..3; default 1 |
| `stretchMode` | no | `Elastic` (arms stretch towards far targets) or `None` |
| `maxElasticStretch` | no | how far an arm may stretch, in arm lengths |
| `arms` | yes, for IK | see below |
| `itemIds` | no | `[{ "prefix": "Item_Handgun", "id": 2 }]`, matched against the game's item prefab name, first match wins; drives `ItemL/R` |
| `defaultItemId` | no | `ItemL/R` value for held items no prefix matched; default 1 |
| `itemRotation` | no | `aim` (default) points the item along the view, `socket` uses the socket rotation; `ItemAim_*` overrides both. `forearm` then tilts the result up or down to match the forearm (elbow to hand), so the item follows the arm instead of staying level |
| `aimFollow` | no | `shoulders`: the mod moves `Aim` by how far the shoulders moved from the rest pose each frame, so held items and hold points follow landing, crouching and leaning without animating `Aim` yourself |
| `springs` | no | bone chains the mod swings with simple physics after the animation and the arm IK (hair, tails, ribbons), see below |
| `springColliders` | no | spheres or capsules the spring chains cannot pass through, see below |

`arms.left` and `arms.right`:

| Field | Meaning |
|---|---|
| `bones` | the arm chain from the upper arm to the hand, including twist or in-between bones. Empty = the humanoid upper arm .. hand. Required for a generic rig |
| `elbow` | the bone the IK bends at (one of `bones`). Empty = the humanoid lower arm, or the middle of the chain |
| `stretchWeights` | one per segment: how much of the extra length that segment takes. Empty = uniform; 0 keeps a segment rigid |
| `elbowHint` | where the elbow points, in body space and arm lengths, for the right arm (mirrored for the left) |
| `targets` | `[{ "transform": "Target_GripL", "weight": "IK_GripL" }, ...]` |

If one arm's targets sit under the other hand, that other arm is solved first.

`springs` entries:

| Field | Meaning |
|---|---|
| `bones` | the first bone of each chain; a chain follows the first child down to the last bone. A very short last bone (an `_end` leaf) is dropped so the tip keeps its parent's direction |
| `follow` | optional bone that orients the chain's rest shape instead of its parent, so hair attached to the head keeps hanging when the head looks up or down. `root` uses only the character's facing, so the chain hangs as if standing whatever the chest and head do (best for long hair) |
| `stiffness` | 0..1, how strongly the chain is pulled back to its rest shape each 1/60 s; small values (0.005..0.02) let gravity win |
| `drag` | 0..1, how much of the chain's swing relative to its animated pose is lost each 1/60 s; higher is less fluid |
| `gravity` | multiplier of 9.81 m/s² |
| `radius` | the chain's thickness for collisions, in model units |
| `angleLimit` | optional, degrees: how far each joint may bend away from the rest shape (the first joint from the rest direction, the others from their parent segment). Keeps long chains from curling up on jumps and fast turns; 15..30 suits braids, 0 = no limit |

`springColliders` entries: `bone` (center, or the start of a capsule), optional `tail` (the end of the capsule) and `radius` in model
units. Put them on the hips, chest and legs so long hair rests on the body instead of passing through it.
Chains also never go below the character's feet, so long hair lies on the floor when crouching.

### 8. Check it in the game

1. Install the folder as described above and restart the game.
2. The card in the **CHARACTERS** tab shows the character playing its idle animation.
3. Join a game with a friend (or a second instance over **Local** transport) to see the character
   walk, climb and hold items.
4. If something is wrong, search `BepInEx\LogOutput.log` for lines starting with `[Characters]`:
   - `bad manifest` — `id`, `bundle` or `prefab` is missing or invalid;
   - `prefab ... is not in the bundle` — the `prefab` path does not match the asset path in the bundle;
   - `prefab has no Animator with a valid avatar` — fix the rig import or the Animator on the root;
   - `built with Unity ..., game runs ...` — rebuild with Unity 6000.3.9f1;
   - `arms L=... R=...` — how many bones and IK targets the mod found for each arm.
