# Changelog

## Unreleased
- Spectating: press **Space** to switch between the third person camera and the teammate's first person view, with their hands, held items, open bag, HUD, particles, camera movement and field of view. The key can be changed in the **KEY BINDINGS** tab.

## 1.2.0
Updated for winter update

### Co-op perks
New perks that only appear in multiplayer runs with at least two players:
- **Leg Up**: teammates hanging from you drain grip half as fast, jump 50% higher off your hand and no longer drag you down.
- **Strength in Numbers**: +10% speed, climb speed, jump height and stamina regen for you and everyone nearby for each living teammate close to you, up to +45%. A vignette shows when it is active.
- **Survivor's Guilt**: big movement and stamina bonuses while every teammate is dead, and respawning the team costs half.
- **Spooky Action**: hold drop while aiming at a teammate within 30 m, even through walls, to teleport to them; crouch to pull them to you instead.
- **Entangled Pouch** (trinket): a pouch shared by everyone who carries one. 5 slots, +2 for each other carrier.
- The host can turn co-op perks off with the **Co-op perks** run setting or the `CoopPerks` config option.

### Players
- New character: **Miku**, with twin tails that swing with physics.
- Players' characters fall as ragdolls when they die.
- The game pauses for everyone when a player disconnects and waits for them to reconnect. The host can press P to continue; the absent player then rejoins dead and spectates.

### Synchronization
- During a run every player uses the host's facility upgrades, item unlocks and experience, so everyone gets the same items, perks and breakroom modules.
- Items lost on death go into one shared Recovery Locker pool; buying it gives the pool back once for the team.
- Equipment lockers are personal and no longer duplicate items for other players.
- Lightning strikes are timed by the host and hit the same way for everyone.
- Woolly hoppers leap into bags and get thrown the same way on every side.
- The pseudopod and the Rat King's slam and spin-up effects are now synchronized, and rat lings no longer get stuck when their target leaves.
- Items from dead creatures arrive dead on other players' side.
- A printer uses one charge per recipe instead of one per player.
- Vending machine stock is synced as soon as it is rolled.
- Deathwalls are synchronized for every player, however far they are.

### Fixes
- Hostile creatures switch to a closer player instead of chasing one player across the map, and stop chasing dead players.
- Personal perks such as Piton Enthusiast no longer spawn ghost pitons for other players.
- Perks that speed up the mass only work while their owner is alive.
- Perks that slow down time are turned off in multiplayer, so time runs at the same speed for everyone.
- Disks under Anomalous Bonds are converted correctly on death.
- Disk saves keep working in continued runs.
- Respawning no longer wipes the pockets of revived players.
- A dead player is let go by whatever was pulling them.
- Gantry turret shocks hit every player in range, not only the host.
- Clients can pick up items in private chambers the host is not in.
- Absent players no longer keep old levels loaded in long runs, and device states of forgotten levels are dropped.
- Flying creatures and colliders no longer break the physics when their state goes bad.

## 1.1.0

### Player Models
Instead of a placeholder character, players can now choose an animated character model. Currently available options include:
- Neko Arc
- The merchant cockroach from the Bazaar

### Fixes
- Hadal Diver: Players being pulled toward the Diver no longer take fall damage upon impact and will now land correctly on top of it.
- The following elements are now synchronized across all players:
  - Items in vending machines, drones on overhead cranes, and the battery handle; 
  - Re-dropped items, the "Mother" entity's pull effect, and the lifting of heavy objects; 
  - The service elevator and the laboratory branch.
- Hunters will now complete their kill animation on the player they were pursuing.
- The selected perk card is now retained when the pool of available "cockroach" characters changes.
- Removed redundant teleports that occurred while riding the Diver.
- Branch areas are now removed only when all players have left them.
- Nest doors remain open for players who are lagging behind.
- Proximity triggers, door-closing mechanisms, and levers now function correctly for each individual player.
- When a player respawns, their "death location" marker is reset.
