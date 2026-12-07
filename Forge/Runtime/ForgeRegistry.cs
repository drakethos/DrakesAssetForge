using System;
using System.Collections.Generic;
using System.Linq;
using DrakesForge.Format;
using UnityEngine;

namespace DrakesForge.Runtime;

internal sealed class ForgeEntry
{
    public ForgeEntry(ItemRecipe recipe, LoadedPack pack, GameObject prefab)
    {
        Recipe = recipe;
        Pack = pack;
        Prefab = prefab;
        // Structural changes first: the baseline is "the item as built", so hot reload never tries to undo them.
        ComponentChanges.Apply(prefab, recipe, StructuralWarnings);
        Baseline = LookBaseline.Capture(prefab);
    }

    /// <summary>Problems from removing/adding components when the item was built.</summary>
    public List<string> StructuralWarnings { get; } = new();

    public ItemRecipe Recipe { get; set; }
    public LoadedPack Pack { get; set; }
    public GameObject Prefab { get; }
    /// <summary>The prefab as it was before Forge touched it; hot reload resets to this first.</summary>
    public LookBaseline Baseline { get; }
}

/// <summary>Builds recipes into new items/pieces/creatures (or edits vanilla prefabs for reskins) and re-applies them on reload.</summary>
internal sealed class ForgeRegistry
{
    private readonly Dictionary<string, ForgeEntry> _entries = new(StringComparer.Ordinal);
    private readonly TextureCache _textures = new();
    private readonly Action<ForgeBuiltContext>? _onBuilt;

    public ForgeRegistry(Action<ForgeBuiltContext>? onBuilt = null) => _onBuilt = onBuilt;

    /// <summary>Runs the owning mod's hook; a throwing hook is reported, never breaks the build.</summary>
    private void Built(ForgeEntry entry, bool isReload, List<string> warnings)
    {
        if (_onBuilt == null)
            return;
        try
        {
            _onBuilt(new ForgeBuiltContext(entry.Recipe, entry.Prefab, entry.Pack, isReload));
        }
        catch (Exception ex)
        {
            warnings.Add($"OnBuilt hook threw: {ex}");
        }
    }

    // Every recipe id in the loaded packs, and display name -> id, so costs can name items from any pack.
    private readonly HashSet<string> _packIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _packNames = new(StringComparer.OrdinalIgnoreCase);
    private bool _sanitizeHooked;

    public void RegisterAll(IEnumerable<LoadedPack> packs)
    {
        var counts = new Dictionary<RecipeKind, int>();
        var all = packs.ToList();
        foreach (var recipe in all.SelectMany(p => p.Recipes))
        {
            _packIds.Add(recipe.Id);
            if (recipe.Name != null && recipe.Kind != RecipeKind.Piece && !_packNames.ContainsKey(recipe.Name))
                _packNames[recipe.Name] = recipe.Id;
        }

        if (!_sanitizeHooked)
        {
            // Last line of defence: an empty requirement (another mod's, or a cost that didn't resolve) crashes
            // Piece.DropResources when the piece is removed. Drop those once everything is registered.
            _sanitizeHooked = true;
            ForgeGame.Registered += SanitizeRequirements;
        }

        foreach (var pack in all)
        {
            foreach (var recipe in pack.Recipes)
            {
                if (_entries.TryGetValue(recipe.Id, out var existing))
                {
                    ForgeLog.Source.LogWarning($"{recipe.Id}: already defined by pack {existing.Pack.Manifest.Id}; skipping the copy in {pack.Manifest.Id}.");
                    continue;
                }

                try
                {
                    if (Register(pack, recipe))
                        counts[recipe.Kind] = counts.TryGetValue(recipe.Kind, out var n) ? n + 1 : 1;
                }
                catch (Exception ex)
                {
                    ForgeLog.Source.LogError($"{recipe.Id}: failed to build: {ex}");
                }
            }
        }

        var summary = string.Join(", ", counts.Select(c => $"{c.Value} {c.Key.ToString().ToLowerInvariant()}(s)"));
        ForgeLog.Source.LogInfo(summary.Length == 0 ? "Forge: nothing to build." : $"Forge built {summary}.");
    }

    public void Reload(LoadedPack pack)
    {
        _textures.Clear();
        InstanceSync.BeginBatch();
        try
        {
            ReloadEntries(pack);
        }
        finally
        {
            InstanceSync.EndBatch();
        }
    }

    private void ReloadEntries(LoadedPack pack)
    {
        var added = 0;
        foreach (var recipe in pack.Recipes)
        {
            // The prefab this entry was built on is gone (a host mod replaced its clone, e.g. on the next world load):
            // forget it and build the reskin on the prefab that has the name now.
            if (_entries.TryGetValue(recipe.Id, out var dead) && dead.Prefab == null)
                _entries.Remove(recipe.Id);

            if (!_entries.TryGetValue(recipe.Id, out var entry))
            {
                // A reskin needs no new id, so it can join a running game (this is how in-game editors add one).
                if (recipe.Kind == RecipeKind.Reskin)
                {
                    try
                    {
                        if (Register(pack, recipe) && _entries.TryGetValue(recipe.Id, out var fresh))
                        {
                            if (fresh.Prefab != null)
                                InstanceSync.Sync(fresh.Prefab);
                            ForgeLog.Source.LogDebug($"{recipe.Id}: reskin added to the running game");
                            added++;
                        }
                    }
                    catch (Exception ex)
                    {
                        ForgeLog.Source.LogError($"{recipe.Id}: live add failed: {ex}");
                    }

                    continue;
                }

                ForgeLog.Source.LogWarning($"{recipe.Id}: new since launch. Restart the game to register it.");
                continue;
            }

            if (!string.Equals(entry.Pack.Root, pack.Root, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!entry.Recipe.RemoveComponents.SequenceEqual(recipe.RemoveComponents) ||
                !entry.Recipe.AddComponents.Select(a => a.Type).SequenceEqual(recipe.AddComponents.Select(a => a.Type)))
                ForgeLog.Source.LogWarning($"{recipe.Id}: added/removed components changed. Restart the game for that part; the rest reloads now.");
            if (entry.Recipe.Kind != recipe.Kind || entry.Recipe.Base != recipe.Base)
            {
                ForgeLog.Source.LogWarning($"{recipe.Id}: kind or base changed. Restart the game to rebuild it.");
                continue;
            }

            try
            {
                entry.Recipe = recipe;
                entry.Pack = pack;
                entry.Baseline.Restore(entry.Prefab);
                var warnings = Apply(entry);
                if (recipe.Kind != RecipeKind.Reskin)
                    CraftUpdater.Apply(entry, warnings, ResolveItem);
                Built(entry, true, warnings);
                var synced = InstanceSync.Sync(entry.Prefab);
                Report(entry, warnings, $"reloaded, {synced} placed/dropped instance(s) updated");
            }
            catch (Exception ex)
            {
                ForgeLog.Source.LogError($"{recipe.Id}: reload failed: {ex}");
            }
        }

        if (added > 0)
            ForgeLog.Source.LogInfo($"{pack.Manifest.Id}: {added} reskin(s) added to the running game");

        // A reskin whose file was deleted: put the vanilla item back (new ids can't be removed live, those wait for a restart).
        var present = new HashSet<string>(pack.Recipes.Select(r => r.Id), StringComparer.OrdinalIgnoreCase);
        foreach (var gone in _entries.Values.ToList())
        {
            if (gone.Recipe.Kind != RecipeKind.Reskin || present.Contains(gone.Recipe.Id) ||
                !string.Equals(gone.Pack.Root, pack.Root, StringComparison.OrdinalIgnoreCase))
                continue;
            if (gone.Prefab == null)
            {
                _entries.Remove(gone.Recipe.Id); // its prefab no longer exists: nothing to put back
                continue;
            }

            try
            {
                gone.Baseline.Restore(gone.Prefab);
                _entries.Remove(gone.Recipe.Id);
                InstanceSync.Sync(gone.Prefab);
                ForgeLog.Source.LogInfo($"{gone.Recipe.Id}: reskin removed, back to vanilla");
            }
            catch (Exception ex)
            {
                ForgeLog.Source.LogError($"{gone.Recipe.Id}: revert failed: {ex}");
            }
        }
    }

    private bool Register(LoadedPack pack, ItemRecipe recipe)
    {
        var basePrefab = ForgeApi.ExtraPrefab?.Invoke(recipe.Base) ?? ForgeGame.GetPrefab(recipe.Base);
        if (basePrefab == null)
        {
            ForgeLog.Source.LogWarning($"{recipe.Id}: base prefab '{recipe.Base}' isn't in this Valheim version.");
            return false;
        }

        ForgeEntry entry;
        switch (recipe.Kind)
        {
            case RecipeKind.Item:
            {
                if (basePrefab.GetComponent<ItemDrop>() == null)
                {
                    ForgeLog.Source.LogWarning($"{recipe.Id}: '{recipe.Base}' is not an item (no ItemDrop). Use kind \"piece\"?");
                    return false;
                }

                if (Clone(recipe, basePrefab) is not { } clone)
                    return false;
                var spec = new ItemSpec { Station = GameNames.Station(recipe.Craft?.Station), MinStationLevel = recipe.Craft?.StationLevel ?? 1 };
                spec.Costs.AddRange(Costs(recipe));
                entry = new ForgeEntry(recipe, pack, clone);
                Report(entry, ApplyAndBuild(entry), $"item from {recipe.Base}");
                ForgeGame.AddItem(clone, spec);
                break;
            }
            case RecipeKind.Piece:
            {
                if (basePrefab.GetComponent<Piece>() == null)
                {
                    ForgeLog.Source.LogWarning($"{recipe.Id}: '{recipe.Base}' is not a build piece (no Piece). Use kind \"item\"?");
                    return false;
                }

                if (Clone(recipe, basePrefab) is not { } clone)
                    return false;
                var spec = new PieceSpec
                {
                    Table = GameNames.PieceTable(recipe.Craft?.Tool),
                    Category = recipe.Craft?.Category,
                    Station = GameNames.Station(recipe.Craft?.Station)
                };
                spec.Costs.AddRange(Costs(recipe));
                entry = new ForgeEntry(recipe, pack, clone);
                Report(entry, ApplyAndBuild(entry), $"piece from {recipe.Base}");
                ForgeGame.AddPiece(clone, spec);
                break;
            }
            case RecipeKind.Creature:
            {
                if (basePrefab.GetComponent<Character>() == null)
                {
                    ForgeLog.Source.LogWarning($"{recipe.Id}: '{recipe.Base}' is not a creature (no Character).");
                    return false;
                }

                // Cloned under an inactive parent, so no Awake runs while components are swapped; AddPrefab puts the
                // clone in every ZNetScene, which is what makes it a network object that saves with the world.
                if (Clone(recipe, basePrefab) is not { } clone)
                    return false;
                entry = new ForgeEntry(recipe, pack, clone);
                Report(entry, ApplyAndBuild(entry), $"creature from {recipe.Base}");
                ForgeGame.AddPrefab(clone);
                break;
            }
            default:
                entry = new ForgeEntry(recipe, pack, basePrefab);
                Report(entry, ApplyAndBuild(entry), "reskin");
                break;
        }

        _entries[recipe.Id] = entry;
        return true;
    }

    private List<string> ApplyAndBuild(ForgeEntry entry)
    {
        var warnings = Apply(entry);
        warnings.InsertRange(0, entry.StructuralWarnings);
        Built(entry, false, warnings);
        return warnings;
    }

    /// <summary>Everything that lives on the prefab itself. Safe to call again after <see cref="LookBaseline.Restore"/>.</summary>
    private List<string> Apply(ForgeEntry entry)
    {
        var warnings = new List<string>();
        var recipe = entry.Recipe;
        var prefab = entry.Prefab;

        LookApplier.Apply(prefab, recipe.Look, entry.Pack, _textures, warnings);
        ApplyNameAndDescription(prefab, recipe);
        FieldSetter.Apply(prefab, recipe.Fields, warnings);
        if (recipe.Snap != null)
        {
            if (prefab.GetComponent<Piece>() == null)
                warnings.Add("snap points only work on pieces");
            else
                SnapPoints.Apply(prefab, recipe.Snap);
        }

        Effects.Apply(prefab, recipe.Effects, warnings);
        Behaviours.Apply(prefab, recipe.Behaviours, warnings);
        return warnings;
    }

    private static void ApplyNameAndDescription(GameObject prefab, ItemRecipe recipe)
    {
        if (recipe.Name == null && recipe.Description == null)
            return;

        if (prefab.GetComponent<ItemDrop>() is { } drop)
        {
            if (recipe.Name != null)
                drop.m_itemData.m_shared.m_name = recipe.Name;
            if (recipe.Description != null)
                drop.m_itemData.m_shared.m_description = recipe.Description;
        }

        if (prefab.GetComponent<ItemDrop>() == null && prefab.GetComponent<Piece>() == null && prefab.GetComponent<Character>() is { } character && recipe.Name != null)
            character.m_name = recipe.Name;

        if (prefab.GetComponent<Piece>() is { } piece)
        {
            if (recipe.Name != null)
                piece.m_name = recipe.Name;
            if (recipe.Description != null)
                piece.m_description = recipe.Description;
        }
    }

    private static GameObject? Clone(ItemRecipe recipe, GameObject basePrefab)
    {
        var clone = ForgeGame.Clone(basePrefab, recipe.Id);
        if (clone == null)
            ForgeLog.Source.LogWarning($"{recipe.Id}: the name is already taken by another prefab (vanilla or another mod); pick another id.");
        return clone;
    }

    /// <summary>The recipe's costs by item prefab name; names that match nothing are left out (with a warning).</summary>
    private List<CostSpec> Costs(ItemRecipe recipe)
    {
        var result = new List<CostSpec>();
        foreach (var r in recipe.Craft?.Requirements ?? new List<Requirement>())
        {
            var item = ResolveItem(r.Item, out var note);
            if (note != null)
                ForgeLog.Source.LogWarning($"{recipe.Id}: craft: {note}");
            if (item != null)
                result.Add(new CostSpec(item, r.Amount, r.AmountPerLevel, r.Recover));
        }

        return result;
    }

    /// <summary>
    /// A cost's item as a prefab name: a Valheim/mod item prefab, an item from a loaded pack, or (forgiving) a pack
    /// item's display name. Null when nothing matches, so the cost is left out instead of becoming an empty
    /// requirement (which crashes Piece.DropResources when the piece is removed).
    /// </summary>
    internal string? ResolveItem(string name, out string? note)
    {
        note = null;
        name = name.Trim();
        if (name.Length == 0)
            return null;
        if (_packIds.Contains(name) || ForgeGame.FindItem(name) != null)
            return name;
        if (_packNames.TryGetValue(name, out var id))
        {
            note = $"'{name}' is a display name; using the item id '{id}' (write the id in the recipe)";
            return id;
        }

        note = $"no item '{name}' (use its prefab name, e.g. Wood, Bronze, or an item id from your pack); left out of the cost";
        return null;
    }

    private void SanitizeRequirements()
    {
        // Group the game's recipes by item name once. Scanning every recipe per entry read each recipe item's name
        // (a native call that allocates) entries x recipes times: ~0.37 s at world load for a 400-look pack.
        var recipesByItem = new Dictionary<string, List<Recipe>>();
        if (ObjectDB.instance != null)
        {
            foreach (var r in ObjectDB.instance.m_recipes)
            {
                if (r == null || r.m_item == null)
                    continue;
                var name = r.m_item.name;
                if (!recipesByItem.TryGetValue(name, out var list))
                    recipesByItem[name] = list = new List<Recipe>(1);
                list.Add(r);
            }
        }

        foreach (var entry in _entries.Values)
        {
            if (entry.Prefab.GetComponent<Piece>() is { } piece && piece.m_resources != null && piece.m_resources.Any(r => r == null || r.m_resItem == null))
            {
                piece.m_resources = piece.m_resources.Where(r => r != null && r.m_resItem != null).ToArray();
                ForgeLog.Source.LogWarning($"{entry.Recipe.Id}: removed cost entries whose item doesn't exist");
            }

            if (!recipesByItem.TryGetValue(entry.Prefab.name, out var forItem))
                continue;
            foreach (var recipe in forItem)
                if (recipe.m_resources != null && recipe.m_resources.Any(r => r == null || r.m_resItem == null))
                {
                    recipe.m_resources = recipe.m_resources.Where(r => r != null && r.m_resItem != null).ToArray();
                    ForgeLog.Source.LogWarning($"{entry.Recipe.Id}: removed recipe cost entries whose item doesn't exist");
                }
        }
    }

    private static void Report(ForgeEntry entry, List<string> warnings, string what)
    {
        var log = ForgeLog.Source;
        if (warnings.Count == 0)
        {
            log.LogInfo($"  {entry.Recipe.Id}: {what}");
            return;
        }

        log.LogWarning($"  {entry.Recipe.Id}: {what}, {warnings.Count} problem(s):");
        foreach (var w in warnings.Distinct())
            log.LogWarning($"    - {w}");
    }
}
