# Changelog

## 0.5.0

Packs made for this version need only BepInEx. Data packs from the app pin Forge Runtime 0.5.0.

- **No more Jotunn.** Forge Runtime registers its items, pieces and creatures with the game itself (ObjectDB, ZNetScene, the build tools' piece tables), with the same timing as before, so packs need only BepInEx. It still runs fine next to Jotunn: nothing is registered twice. Hammer tabs: Valheim's own tab names plus `Building`, `HeavyBuild` and `Mead` as before; an unknown tab name now keeps the base piece's tab (with a warning) instead of making a new tab.
- Fix: a model file (`look.mesh.file`) or borrowed mesh (`look.mesh.prefab`) on items whose `attach` is turned (spears, swords) showed backwards and shifted in game. It now sits at the prefab root's pose, as the app shows it.
- **Rigged model files.** A `look.mesh.file` `.glb` with a skin (an armature in Blender) is bound to the prefab's own skeleton by bone name, so the game's animations move it: re-shape a boar in Blender on its own rig and it walks, runs and attacks with it. Bones the file has and the prefab lacks follow their nearest parent that it has (with a warning); a model with none of the prefab's bones is shown still. Live creatures pick up a reloaded rig on hot reload. Death ragdolls still show the vanilla body.
- `"kind": "creature"`: a new creature cloned from any Character prefab (a player-like NPC from `Player`). It is registered as a network prefab, so it syncs and saves with the world like any creature. Used by DrakesCombatTrainer's Training Bjorn.
- `components.replace`: `{ "Player": "MyHumanoid" }` swaps a component for a type that shares a base class with it (from any loaded mod). The shared base classes' fields are copied (speeds, eye, effects…), references to the old component elsewhere in the prefab are re-pointed, and the swap runs before `remove`.
- `fields` take prefab references by name (`"m_unarmedWeapon": "PlayerUnarmed"`; a component-typed field gets that prefab's component), plus arrays and lists (`"m_defaultItems": ["SwordBronze", "ShieldWood"]`).
- Fix: `components.add` / `replace` now find a mod's own component types wherever its assembly loads (before, only when it happened to be the last assembly scanned).
- `ForgeApi.LoadPackFromText(packId, recipes)`: load or replace a pack whose recipes arrive as text (for example synced from a server by another mod). Reskins join a running game; loading the same id with fewer recipes reverts the removed reskins. Embedded copies get the same through `ForgeHost.LoadText`. Used by DrakesOmniConfig's looks.

## 0.4.0

- `look.mesh.file`: a pack's own static `.glb` replaces the base mesh. Each submesh gets its base colour texture; rigged models use their rest pose. Warnings are logged, and the base mesh stays if the file can't be read.
- `look.hold`: offsets on an item's held pose (position, rotation in degrees, scale). Applies to the item's attach child, so held and dropped items both follow it; placed and dropped copies sync on hot reload.
- Fix: the model file and borrowed meshes sit under the item's visual root, so held items show them.
- Fix: a material override on a model file matches its slot by name (`glb default`, or the file's material name), so textures and tints apply.

## 0.3.0

- Fix: costs naming a missing item no longer leave an empty requirement (which crashed removing the piece): a pack item's display name is mapped to its id, anything unknown is left out with a warning, and empty entries are stripped after registration.
- `look.parts` (kitbashing): other vanilla prefabs' meshes placed on the model, each with position, rotation, scale, an optional mesh-name filter and its own material overrides. On items they sit under `attach`, so they show held and dropped.
- `look.scale`: scales the whole model (items: the held/dropped visual; pieces: the root, collision included).
- Fix: `hideMesh` now hides only the model's own meshes, never parts or sprites.

## 0.2.1

- Packaging release: version aligned with Drakes Asset Forge 0.2.1. No functional changes since 0.2.0.

## 0.2.0

- `look.sprites`: flat images (alpha cut out, one or two sided) placed on the prefab; `look.hideMesh` hides the model's own mesh.
- `effects`: recolour every light and particle effect (fire, ward glow), scale light brightness and reach.
- `components`: `remove` scripts (a ward without warding) and `add` Unity components or Valheim scripts.
- Colours accept a strength, `#RRGGBB*k`, for HDR emission; setting `_EmissionColor` turns emission on.

## 0.1.0

- First release: loads Forge packs (items, build pieces, reskins) from BepInEx/plugins and the Forge app's push folder.
- Looks: borrow meshes and materials from any vanilla prefab, tint, gloss/metallic, textures (incl. normal maps), icons.
- Armour body material (`@armor`): retexture what chest and leg armour paints onto the player.
- Any component field, Forge behaviours (glow), costs, crafting stations, hammer tabs, snap points.
- Hot reload of installed and pushed packs while the game runs.
- Embeddable: C# mod exports compile Forge in; their packs are skipped here so nothing registers twice.
