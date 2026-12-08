using System.Numerics;

namespace DrakesForge.Valheim;

/// <summary>What a vanilla prefab is made of, read without decoding meshes or textures.</summary>
public sealed class PrefabInfo
{
    public required string Name { get; init; }
    /// <summary>Script class names on the root object, in order (ZNetView, Piece, WearNTear, …).</summary>
    public required IReadOnlyList<string> Scripts { get; init; }
    /// <summary>Every serialized setting of each root script, with vanilla values.</summary>
    public IReadOnlyList<ComponentInfo> Components { get; init; } = Array.Empty<ComponentInfo>();
    public required IReadOnlyList<RendererInfo> Renderers { get; init; }
    /// <summary>Lights (fire glow, ward light), in hierarchy order.</summary>
    public IReadOnlyList<EffectInfo> Lights { get; init; } = Array.Empty<EffectInfo>();
    /// <summary>Particle effects (flames, sparks, ward bubble).</summary>
    public IReadOnlyList<EffectInfo> Particles { get; init; } = Array.Empty<EffectInfo>();
    public bool HasIcon { get; init; }
    /// <summary>Build cost of a vanilla piece (null for items: their recipes live in ObjectDB, not the prefab).</summary>
    public PieceCost? PieceCost { get; init; }
    /// <summary>Chest/legs armour: the material Valheim paints onto the player's body when worn (ItemDrop m_armorMaterial).</summary>
    public MaterialInfo? ArmorMaterial { get; init; }
    /// <summary>The item's "attach" child: where a held item sits in the hand. Null if the prefab has none.</summary>
    public AttachPose? Attach { get; init; }
    /// <summary>"_snappoint" children, local to the root, in Unity's axes.</summary>
    public IReadOnlyList<Vector3> SnapPoints { get; init; } = Array.Empty<Vector3>();
    /// <summary>Every collider in the hierarchy (solid and trigger, on or off), for showing collision.</summary>
    public IReadOnlyList<ColliderInfo> Colliders { get; init; } = Array.Empty<ColliderInfo>();
    /// <summary>Every node in hierarchy order (the root first, path ""): skeletons for rigged export.</summary>
    public IReadOnlyList<TransformInfo> Transforms { get; init; } = Array.Empty<TransformInfo>();
    /// <summary>Path of the node with the Animator (creatures: "Visual"), or null when the prefab has none.</summary>
    public string? AnimatorPath { get; init; }
    /// <summary>What its Animator can play, by name. Decode one with <see cref="PreviewLoader.LoadAnimation"/>.</summary>
    public IReadOnlyList<AnimationInfo> Animations { get; init; } = Array.Empty<AnimationInfo>();

    internal AssetRef? Avatar { get; init; }

    internal AssetRef? IconSprite { get; init; }

    /// <summary>Material slots in the order Forge Runtime counts them (renderers in hierarchy order).</summary>
    public IEnumerable<MaterialInfo> MaterialSlots => Renderers.SelectMany(r => r.Materials);
}

/// <summary>One node of a prefab's hierarchy, in Unity's axes. Its parent is the path up to the last '/' ("" is the root).</summary>
public sealed class TransformInfo
{
    public required string Path { get; init; }
    public required Matrix4x4 ToRoot { get; init; }
    public Vector3 LocalPosition { get; init; }
    public Quaternion LocalRotation { get; init; } = Quaternion.Identity;
    public Vector3 LocalScale { get; init; } = Vector3.One;

    public string Name => Path.Length == 0 ? "" : Path[(Path.LastIndexOf('/') + 1)..];
    public string? ParentPath => Path.Length == 0 ? null : Path.Contains('/') ? Path[..Path.LastIndexOf('/')] : "";
}

/// <summary>Local position, rotation and scale of a prefab's "attach" child, in Unity's axes.</summary>
public sealed record AttachPose(System.Numerics.Vector3 Position, System.Numerics.Quaternion Rotation, System.Numerics.Vector3 Scale);

public enum ColliderShape { Box, Sphere, Capsule, Mesh }

/// <summary>
/// One collider, in its node's local space (<see cref="ToRoot"/> takes it to the prefab root). Mesh colliders give their
/// mesh's bounding box as <see cref="Center"/> and <see cref="Size"/>.
/// </summary>
public sealed class ColliderInfo
{
    public required string Path { get; init; }
    public required ColliderShape Shape { get; init; }
    public required Matrix4x4 ToRoot { get; init; }
    public Vector3 Center { get; init; }
    public Vector3 Size { get; init; }
    public float Radius { get; init; }
    public float Height { get; init; }
    /// <summary>Capsule axis: 0 = X, 1 = Y, 2 = Z.</summary>
    public int Direction { get; init; } = 1;
    public bool IsTrigger { get; init; }
    /// <summary>Its object is active and the collider is enabled.</summary>
    public bool Enabled { get; init; }
}

public sealed class PieceCost
{
    /// <summary>Hammer tab as Jotunn names it (Misc, Crafting, Building, HeavyBuild, Furniture, …).</summary>
    public required string Category { get; init; }
    /// <summary>Crafting station prefab name, or null when none is needed.</summary>
    public string? Station { get; init; }
    public required IReadOnlyList<(string Item, int Amount, int PerLevel, bool Recover)> Resources { get; init; }
}

public sealed class EffectInfo
{
    public required string Path { get; init; }
    /// <summary>Light colour, or a particle system's start colour (0-1 RGBA).</summary>
    public required float[] Color { get; init; }
    public float Intensity { get; init; }
    public float Range { get; init; }
}

public sealed class RendererInfo
{
    public required string Path { get; init; }
    public required bool Skinned { get; init; }
    /// <summary>False for lower LOD levels and inactive objects (destroyed/worn variants).</summary>
    public required bool Visible { get; init; }
    /// <summary>Part of the worn look (under attach_skin).</summary>
    public bool Worn { get; init; }
    /// <summary>Drawn when the item is worn.</summary>
    public bool VisibleWorn { get; init; }
    public required Matrix4x4 ToRoot { get; init; }
    public required string MeshName { get; init; }
    public required IReadOnlyList<MaterialInfo> Materials { get; init; }
    /// <summary>Skinned meshes: each bone's node path (null when it lies outside the prefab, as worn armour's do).</summary>
    public IReadOnlyList<string?> Bones { get; init; } = Array.Empty<string?>();
    public string? RootBone { get; init; }

    internal AssetRef? Mesh { get; init; }
}

public sealed class MaterialInfo
{
    public required string Name { get; init; }
    public required string Shader { get; init; }
    /// <summary>_Color, linear 0–1 RGBA (white if the shader has none).</summary>
    public required float[] Color { get; init; }
    public string? MainTextureName { get; init; }
    public IReadOnlyDictionary<string, float> Floats { get; init; } = new Dictionary<string, float>();
    public IReadOnlyList<string> TextureSlots { get; init; } = Array.Empty<string>();
    /// <summary>Texture slot → texture name, for slots that have one.</summary>
    public IReadOnlyDictionary<string, string> Textures { get; init; } = new Dictionary<string, string>();
    /// <summary>Colour properties and their values (_Color, _EmissionColor…).</summary>
    public IReadOnlyDictionary<string, float[]> Colors { get; init; } = new Dictionary<string, float[]>();
    /// <summary>Drawn see-through by its colour and texture alpha in the viewport (a .glb BLEND material).</summary>
    public bool Translucent { get; init; }

    internal IReadOnlyDictionary<string, AssetRef> TextureRefs { get; init; } = new Dictionary<string, AssetRef>();

    internal AssetRef? MainTexture { get; init; }
}

/// <summary>A loaded asset reference inside an <see cref="AssetSession"/>; only valid for that session.</summary>
internal sealed record AssetRef(AssetsTools.NET.Extra.AssetsFileInstance File, long PathId);
