using UnityEngine;

namespace DrakesForge.Runtime;

/// <summary>Friendly recipe names → Valheim prefab names, plus helpers for matching Unity object names.</summary>
internal static class GameNames
{
    /// <summary>Child objects Forge adds to a prefab. Restore and instance sync find them by these names.</summary>
    public const string VisualChild = "forge_visual";
    /// <summary>Valheim's held-item child on an ItemDrop prefab: where the item sits in the hand.</summary>
    public const string AttachChild = "attach";
    public const string GlowChild = "forge_glow";
    public const string SpritesChild = "forge_sprites";
    public const string PartsChild = "forge_parts";
    public const string CollisionChild = "forge_collision";
    /// <summary>Rigged model parts, under the prefab's Animator (see Skinning.Holder).</summary>
    public const string SkinChild = "forge_skin";

    // Valheim's prefab names for stations and build tools (the values Jotunn's CraftingStations / PieceTables used).
    public const string HammerTable = "_HammerPieceTable";
    public const string HoeTable = "_HoePieceTable";
    public const string CultivatorTable = "_CultivatorPieceTable";
    public const string FeasterTable = "_FeasterPieceTable";

    public static string? Station(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        switch (name!.Trim().ToLowerInvariant())
        {
            case "none": return null;
            case "workbench": return "piece_workbench";
            case "forge": return "forge";
            case "stonecutter": return "piece_stonecutter";
            case "cauldron": return "piece_cauldron";
            case "artisan":
            case "artisantable": return "piece_artisanstation";
            case "blackforge": return "blackforge";
            case "galdr":
            case "galdrtable": return "piece_magetable";
            case "meadketill": return "piece_MeadCauldron";
            case "preptable":
            case "foodpreparationtable": return "piece_preptable";
            default: return name;
        }
    }

    public static string PieceTable(string? name)
    {
        switch (name?.Trim().ToLowerInvariant())
        {
            case null:
            case "":
            case "hammer": return HammerTable;
            case "hoe": return HoeTable;
            case "cultivator": return CultivatorTable;
            case "servingtray":
            case "feaster": return FeasterTable;
            default: return name!;
        }
    }

    /// <summary>"iron_grate(Clone)" or "iron_grate (1)" → "iron_grate".</summary>
    public static string PrefabName(string objectName)
    {
        var cut = objectName.IndexOf('(');
        return (cut < 0 ? objectName : objectName.Substring(0, cut)).Trim();
    }

    /// <summary>"bronze (Instance)" → "bronze".</summary>
    public static string MaterialName(Material material) =>
        material.name.Replace(" (Instance)", "").Trim();
}
