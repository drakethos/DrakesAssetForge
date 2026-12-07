using System;
using System.Collections.Generic;
using System.Linq;
using Jotunn.Managers;
using UnityEngine;

namespace DrakesForge.Runtime;

/// <summary>One material slot of a prefab, as it was before Forge changed anything.</summary>
public sealed class ForgePart
{
    internal ForgePart(int slot, string rendererPath, string materialName)
    {
        Slot = slot;
        RendererPath = rendererPath;
        MaterialName = materialName;
    }

    /// <summary>Index across the prefab's mesh renderers (what a recipe's <c>slot</c> means).</summary>
    public int Slot { get; }
    /// <summary>Where the renderer sits under the prefab root ("attach/model").</summary>
    public string RendererPath { get; }
    /// <summary>The vanilla material name (what a recipe's <c>target</c> matches).</summary>
    public string MaterialName { get; }
}

/// <summary>What editors such as Forge Bench may ask Forge Runtime about the player's own game.</summary>
public static class ForgeApi
{
    /// <summary>
    /// Optional: finds a recipe's base prefab before Jotunn does. For a host mod whose own prefabs (made at the main
    /// menu, before ZNetScene exists) Jotunn's prefab cache can't see, so a reskin of them can be built there.
    /// </summary>
    public static Func<string, GameObject?>? ExtraPrefab { get; set; }

    /// <summary>The material slots of a vanilla prefab, in recipe slot order, with their original names.</summary>
    public static IReadOnlyList<ForgePart> PartsOf(string prefabName)
    {
        var prefab = PrefabManager.Instance.GetPrefab(prefabName);
        return prefab == null ? new List<ForgePart>() : PartsOf(prefab);
    }

    public static IReadOnlyList<ForgePart> PartsOf(GameObject prefab)
    {
        var parts = new List<ForgePart>();
        var slot = 0;
        foreach (var renderer in LookApplier.VisualRenderers(prefab))
        {
            foreach (var material in LookBaseline.OriginalMaterials(prefab, renderer))
            {
                if (material != null)
                    parts.Add(new ForgePart(slot, PathOf(renderer.transform, prefab.transform), GameNames.MaterialName(material)));
                slot++;
            }
        }

        return parts;
    }

    /// <summary>The distinct vanilla material names of a prefab that could be borrowed from it.</summary>
    public static IReadOnlyList<string> MaterialsOf(string prefabName) =>
        PartsOf(prefabName).Select(p => p.MaterialName).Distinct().ToList();

    /// <summary>
    /// Loads, or replaces, a pack whose recipes arrive as text instead of files: for example recipes another mod syncs
    /// from a server. Keys are file names (used in messages), values are recipe JSON. A text pack has no files, so
    /// texture/model/sprite paths resolve to nothing; tints, borrowed materials and meshes, parts, fields and fire colours work.
    /// Reskins (including reskins of another mod's prefab) join a running game; new item/piece ids only register when the
    /// pack arrives before vanilla prefabs are available, as with any pack. Loading the same id again with fewer recipes
    /// puts removed reskins back to how they were. Needs the shared Forge Runtime; returns a one-line report.
    /// </summary>
    public static string LoadPackFromText(string packId, IDictionary<string, string> recipes)
    {
        if (string.IsNullOrWhiteSpace(packId))
            throw new System.ArgumentException("packId is required.", nameof(packId));
        var host = ForgeHost.Shared ?? throw new System.InvalidOperationException("The shared Forge Runtime hasn't started.");
        return host.LoadText(packId.Trim(), recipes ?? new Dictionary<string, string>());
    }

    private static string PathOf(Transform t, Transform root)
    {
        var path = "";
        for (; t != null && t != root; t = t.parent)
            path = "/" + t.name + path;
        return path.TrimStart('/');
    }
}
