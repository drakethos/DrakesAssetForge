using System.Collections.Generic;
using DrakesForge.Format.Json;

namespace DrakesForge.Format;

/// <summary>forgepack.json at the root of a pack folder.</summary>
public sealed class ForgePack
{
    public const int CurrentFormat = 1;
    public const string FileName = "forgepack.json";
    public const string ItemsFolder = "items";

    public int Format { get; set; } = CurrentFormat;
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "1.0.0";
    public string Author { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Thunderstore website_url.</summary>
    public string Website { get; set; } = "";
    /// <summary>Loaded by its own mod's embedded Forge (C# mod export); the shared runtime leaves it alone.</summary>
    public bool Embedded { get; set; }
}

public enum RecipeKind
{
    /// <summary>New item cloned from an ItemDrop prefab.</summary>
    Item,
    /// <summary>New build piece cloned from a Piece prefab.</summary>
    Piece,
    /// <summary>Changes the look of an existing vanilla prefab in place. No new id.</summary>
    Reskin,
    /// <summary>New creature (network prefab, saved with the world) cloned from a Character prefab, e.g. a player-like NPC from Player.</summary>
    Creature
}

/// <summary>
/// One item/piece/reskin. Everything vanilla is referenced by name and resolved at load from the
/// player's own install; only files under the pack (textures, models, icons) ship.
/// </summary>
public sealed class ItemRecipe
{
    public string Id { get; set; } = "";
    public RecipeKind Kind { get; set; } = RecipeKind.Item;
    /// <summary>Vanilla prefab cloned (Item/Piece) or modified (Reskin).</summary>
    public string Base { get; set; } = "";
    public string? Name { get; set; }
    public string? Description { get; set; }

    public LookRecipe Look { get; set; } = new();

    /// <summary>Component type name → field path (dots for nested) → value. e.g. WearNTear → m_health → 1200.</summary>
    public Dictionary<string, Dictionary<string, JsonValue>> Fields { get; set; } = new();

    public List<BehaviourRecipe> Behaviours { get; set; } = new();
    public CraftRecipe? Craft { get; set; }
    public SnapRecipe? Snap { get; set; }

    /// <summary>
    /// Component swaps on the root, done before removals: the old type name → a new type that shares a base class with it
    /// (Player → a Humanoid subclass). The fields of the shared base classes are copied, and references to the old
    /// component elsewhere in the prefab are pointed at the new one.
    /// </summary>
    public Dictionary<string, string> ReplaceComponents { get; set; } = new();
    /// <summary>Component type names removed from the root (e.g. PrivateArea for a ward without warding).</summary>
    public List<string> RemoveComponents { get; set; } = new();
    /// <summary>Components added to the root (Rigidbody, BoxCollider, any Valheim script…). Set their fields via <see cref="Fields"/>.</summary>
    public List<ComponentAdd> AddComponents { get; set; } = new();
    /// <summary>Lights and particle effects (fire, ward glow).</summary>
    public EffectsRecipe? Effects { get; set; }

    /// <summary>File the recipe was read from. Not serialized.</summary>
    public string? SourcePath { get; set; }
}

public sealed class LookRecipe
{
    public MeshSource? Mesh { get; set; }
    public List<MaterialOverride> Materials { get; set; } = new();
    /// <summary>Pack-relative PNG. Null keeps the base icon.</summary>
    public string? Icon { get; set; }
    /// <summary>A vanilla prefab whose icon to use (look.iconFrom). Used when Icon is not set.</summary>
    public string? IconPrefab { get; set; }
    /// <summary>A colour multiplied over the icon (look.iconTint, "#RRGGBB"), like ReskinIt's icon tint.</summary>
    public string? IconTint { get; set; }
    /// <summary>Flat images added to the model (signs, banners, decals, or a whole "paper" item).</summary>
    public List<SpriteRecipe> Sprites { get; set; } = new();
    /// <summary>Hide the base's own mesh, e.g. when sprites replace it. Colliders stay.</summary>
    public bool HideMesh { get; set; }
    /// <summary>Renderers of the base model to hide, by their path under the prefab root ("rock_a/mesh"). Hidden meshes are gone from the game and the preview.</summary>
    public List<string> HideMeshes { get; set; } = new();
    /// <summary>Scales the whole placed/dropped model, colliders included (1 = unchanged).</summary>
    public Vec3 Scale { get; set; } = new(1, 1, 1);
    /// <summary>Kitbashing: meshes borrowed from other vanilla prefabs, placed on this one.</summary>
    public List<PartRecipe> Parts { get; set; } = new();
    /// <summary>What the placed/dropped model collides with. Null keeps the base's own colliders.</summary>
    public CollisionRecipe? Collision { get; set; }

    public bool HasScale => Scale.X != 1 || Scale.Y != 1 || Scale.Z != 1;

    /// <summary>Items: how the held item sits, as offsets on the vanilla attach pose (position in the prefab's space, rotation in degrees, scale multiplies).</summary>
    public Vec3 HoldPosition { get; set; }
    public Vec3 HoldRotation { get; set; }
    public Vec3 HoldScale { get; set; } = new Vec3(1, 1, 1);
    public bool HasHold =>
        HoldPosition.X != 0 || HoldPosition.Y != 0 || HoldPosition.Z != 0 ||
        HoldRotation.X != 0 || HoldRotation.Y != 0 || HoldRotation.Z != 0 ||
        HoldScale.X != 1 || HoldScale.Y != 1 || HoldScale.Z != 1;

    public bool IsEmpty => Mesh == null && Materials.Count == 0 && Icon == null && Sprites.Count == 0 && !HideMesh && HideMeshes.Count == 0 && !HasScale && Parts.Count == 0 && !HasHold && IconPrefab == null && IconTint == null && Collision == null;
}

public enum CollisionMode
{
    /// <summary>The base's own colliders.</summary>
    Base,
    /// <summary>One box (<see cref="CollisionRecipe.Center"/>, <see cref="CollisionRecipe.Size"/>) instead of the base's colliders.</summary>
    Box,
    /// <summary>The visible model's own meshes instead of the base's colliders (convex on items, which have physics).</summary>
    Mesh
}

/// <summary>
/// Replaces the base's solid colliders (triggers stay). The box is local to the prefab root, in metres, before
/// look.scale, like snap points; pieces scale it with the model, items (whose scale is on attach) don't.
/// </summary>
public sealed class CollisionRecipe
{
    public CollisionMode Mode { get; set; } = CollisionMode.Base;
    public Vec3 Center { get; set; }
    public Vec3 Size { get; set; } = new(1, 1, 1);
}

/// <summary>
/// A kitbash part: another vanilla prefab's static meshes (highest detail), placed on this model. Borrowed by
/// name like <see cref="MeshSource"/>, so packs stay tiny. Optional <see cref="Child"/> keeps only matching meshes.
/// </summary>
public sealed class PartRecipe
{
    /// <summary>Vanilla prefab to take the meshes from ("TrophySkeleton").</summary>
    public string Prefab { get; set; } = "";
    /// <summary>Only meshes whose object name contains this (case-insensitive); null = all of them.</summary>
    public string? Child { get; set; }
    /// <summary>Local to the prefab root, in metres.</summary>
    public Vec3 Position { get; set; }
    /// <summary>Euler angles in degrees, Unity order (Z, then X, then Y).</summary>
    public Vec3 Rotation { get; set; }
    public Vec3 Scale { get; set; } = new(1, 1, 1);
    /// <summary>Material overrides for this part only (target = the part's material names).</summary>
    public List<MaterialOverride> Materials { get; set; } = new();
}

/// <summary>
/// A flat image: a quad of <see cref="Width"/> × <see cref="Height"/> metres, pivot at its bottom centre, facing +Z (forward)
/// before <see cref="Rotation"/>. Transparent pixels (alpha below half) are cut out.
/// </summary>
public sealed class SpriteRecipe
{
    /// <summary>Pack-relative PNG.</summary>
    public string File { get; set; } = "";
    public float Width { get; set; } = 1f;
    public float Height { get; set; } = 1f;
    /// <summary>Local to the prefab root, in metres.</summary>
    public Vec3 Position { get; set; }
    /// <summary>Euler angles in degrees, Unity order (Z, then X, then Y).</summary>
    public Vec3 Rotation { get; set; }
    /// <summary>Visible from both sides; the back shows the image mirrored back, so text reads correctly.</summary>
    public bool DoubleSided { get; set; } = true;
}

/// <summary>Replace the base's visible mesh with another vanilla prefab's or a pack model file.</summary>
public sealed class MeshSource
{
    public string? Prefab { get; set; }
    /// <summary>Pack-relative .glb.</summary>
    public string? File { get; set; }
}

/// <summary>
/// Changes material slots. Matches by original material <see cref="Target"/> name, or flattened
/// <see cref="Slot"/> index (renderers in hierarchy order). Neither set = every slot.
/// </summary>
public sealed class MaterialOverride
{
    /// <summary>
    /// Target for chest/leg armour's body material (ItemDrop m_armorMaterial, shader Custom/Player): the look
    /// painted onto the player when worn. Its textures are _ChestTex, _LegsTex, _ChestBumpMap, _ChestMetal, …
    /// </summary>
    public const string ArmorTarget = "@armor";

    public string? Target { get; set; }
    public int? Slot { get; set; }

    /// <summary>Borrow the material from this vanilla prefab (first material, or <see cref="FromMaterial"/>).</summary>
    public string? FromPrefab { get; set; }
    /// <summary>Borrow a material by name (alone, or narrowed to <see cref="FromPrefab"/>).</summary>
    public string? FromMaterial { get; set; }

    public string? Shader { get; set; }
    /// <summary>#RRGGBB or #RRGGBBAA applied to _Color.</summary>
    public string? Tint { get; set; }
    /// <summary>Shader property → pack-relative PNG.</summary>
    public Dictionary<string, string> Textures { get; set; } = new();
    public Dictionary<string, float> Floats { get; set; } = new();
    public Dictionary<string, string> Colors { get; set; } = new();
}

/// <summary>A Forge-provided component configured from data (glow, …).</summary>
public sealed class ComponentAdd
{
    /// <summary>Type name: a Unity component (Rigidbody, BoxCollider, Light…) or a Valheim script (Container, Vagon…).</summary>
    public string Type { get; set; } = "";
}

/// <summary>Every Light and ParticleSystem in the prefab (fire, braziers, ward glow), except Forge's own glow.</summary>
public sealed class EffectsRecipe
{
    /// <summary>#RRGGBB for every light.</summary>
    public string? LightColor { get; set; }
    /// <summary>Multiplies each light's intensity.</summary>
    public float? LightIntensity { get; set; }
    /// <summary>Multiplies each light's range.</summary>
    public float? LightRange { get; set; }
    /// <summary>#RRGGBB recolouring every particle effect (keeps their fade/alpha).</summary>
    public string? FlameTint { get; set; }

    public bool IsEmpty => LightColor == null && LightIntensity == null && LightRange == null && FlameTint == null;
}

public sealed class BehaviourRecipe
{
    public string Type { get; set; } = "";
    public Dictionary<string, JsonValue> Settings { get; set; } = new();
}

public sealed class CraftRecipe
{
    /// <summary>Crafting station: workbench, forge, stonecutter, artisan, blackforge, galdr, cauldron, or a prefab name.</summary>
    public string? Station { get; set; }
    public int StationLevel { get; set; } = 1;
    /// <summary>Pieces only: Hammer, Hoe, Cultivator, or a piece table prefab.</summary>
    public string? Tool { get; set; }
    /// <summary>Pieces only: hammer tab (Building, Furniture, Crafting, Misc, or a custom name).</summary>
    public string? Category { get; set; }
    public List<Requirement> Requirements { get; set; } = new();
}

public sealed class Requirement
{
    public string Item { get; set; } = "";
    public int Amount { get; set; } = 1;
    public int AmountPerLevel { get; set; }
    public bool Recover { get; set; } = true;
}

public enum SnapMode
{
    /// <summary>Use the base's snap points.</summary>
    Keep,
    /// <summary>Remove the base's and use <see cref="SnapRecipe.Points"/>.</summary>
    Replace,
    /// <summary>Base's plus <see cref="SnapRecipe.Points"/>.</summary>
    Add
}

public sealed class SnapRecipe
{
    public SnapMode Mode { get; set; } = SnapMode.Keep;
    public List<Vec3> Points { get; set; } = new();
}

public struct Vec3
{
    public float X;
    public float Y;
    public float Z;

    public Vec3(float x, float y, float z)
    {
        X = x;
        Y = y;
        Z = z;
    }
}
