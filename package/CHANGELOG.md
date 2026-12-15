# Changelog

## 1.1.0

## Player Models
Instead of a placeholder character, players can now choose an animated character model. Currently available options include:
- Neko Arc
- The merchant cockroach from the Bazaar

## Fixes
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
