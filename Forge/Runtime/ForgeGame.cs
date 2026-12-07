using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using SoftReferenceableAssets;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace DrakesForge.Runtime;

/// <summary>A crafting cost line before it's resolved: item by prefab name (resolved when ObjectDB is ready).</summary>
internal sealed class CostSpec
{
    public CostSpec(string item, int amount, int amountPerLevel, bool recover)
    {
        Item = item;
        Amount = amount;
        AmountPerLevel = amountPerLevel;
        Recover = recover;
    }

    public string Item { get; }
    public int Amount { get; }
    public int AmountPerLevel { get; }
    public bool Recover { get; }
}

/// <summary>How a new item is crafted. No costs = no recipe (the item can't be crafted, like Jotunn did).</summary>
internal sealed class ItemSpec
{
    public string? Station { get; set; }
    public int MinStationLevel { get; set; } = 1;
    public List<CostSpec> Costs { get; } = new();
}

/// <summary>Where a new piece is built. Costs and station replace the base's only when given (like Jotunn did).</summary>
internal sealed class PieceSpec
{
    /// <summary>Piece table object name ("_HammerPieceTable") or the tool's item name ("Hammer").</summary>
    public string Table { get; set; } = GameNames.HammerTable;
    public string? Category { get; set; }
    public string? Station { get; set; }
    public List<CostSpec> Costs { get; } = new();
}

/// <summary>
/// Forge's own bridge to the game: finding prefabs and assets by name, cloning, and registering new items, pieces and
/// creatures with ZNetScene, ObjectDB and the build tools. Replaces what Forge used from Jotunn, with the same timing:
/// <list type="bullet">
/// <item><c>ObjectDB.CopyOtherDB</c> prefix (every main-menu visit): <see cref="VanillaPrefabsAvailable"/>, then new items
/// go into the menu ObjectDB so they show at character select.</item>
/// <item><c>ObjectDB.Awake</c> prefix: items and their recipes; postfix: pieces into their tables, then
/// <see cref="Registered"/> (in the game scene).</item>
/// <item><c>ZNetScene.Awake</c> postfix: every clone becomes a network prefab (so it spawns and saves with the world).</item>
/// <item><c>Player.OnSpawned</c> postfix: the known-recipe list is refreshed so new items and pieces show up.</item>
/// </list>
/// Every step skips what's already registered, so Forge works next to Jotunn (or another copy of Forge) without doubles.
/// Each compiled copy of Forge (the shared runtime, or one embedded in a mod) patches with its own Harmony id.
/// </summary>
internal static class ForgeGame
{
    // Private game fields, through Harmony: a direct access compiles against the publicized assembly but throws in game.
    private static readonly AccessTools.FieldRef<ZNetScene, Dictionary<int, GameObject>> NamedPrefabs =
        AccessTools.FieldRefAccess<ZNetScene, Dictionary<int, GameObject>>("m_namedPrefabs");
    private static readonly AccessTools.FieldRef<ObjectDB, Dictionary<int, GameObject>> ItemByHash =
        AccessTools.FieldRefAccess<ObjectDB, Dictionary<int, GameObject>>("m_itemByHash");
    private static readonly MethodInfo? UpdateKnownRecipes = AccessTools.Method(typeof(Player), "UpdateKnownRecipesList");
    private static readonly FieldInfo? SoftAssetLoader = AccessTools.Field(typeof(SoftReferenceableAssets.Runtime), "s_assetLoader");
    // AssetBundleLoader is internal to Valheim: by name.
    private static readonly MethodInfo? LoaderInitialized =
        AccessTools.PropertyGetter(AccessTools.TypeByName("SoftReferenceableAssets.AssetBundleLoader"), "Initialized");

    /// <summary>Prefab name -> soft-reference id, from Valheim's asset catalog (built once, when it's ready).</summary>
    private static Dictionary<string, AssetID>? _softPrefabs;
    /// <summary>Soft-referenced prefabs Forge loaded: held for good, since clones share their meshes and materials.</summary>
    private static readonly Dictionary<string, GameObject> SoftLoaded = new(StringComparer.Ordinal);

    private static readonly Dictionary<string, GameObject> Clones = new(StringComparer.Ordinal);
    private static readonly List<(GameObject Prefab, ItemSpec? Spec)> Items = new();
    private static readonly List<(GameObject Prefab, PieceSpec Spec)> Pieces = new();
    private static readonly Dictionary<GameObject, Recipe> ItemRecipes = new();
    private static readonly Dictionary<Type, Dictionary<string, Object>> AssetCache = new();
    private static GameObject? _container;
    private static Harmony? _harmony;
    private static ObjectDB? _menuDb;

    /// <summary>Every main-menu visit, before the menu's ObjectDB is copied: vanilla prefabs can be found and cloned.</summary>
    public static event Action? VanillaPrefabsAvailable;

    /// <summary>After items, recipes and pieces were registered with a game-scene ObjectDB.</summary>
    public static event Action? Registered;

    /// <summary>Applies the patches once per copy of Forge. Safe to call again.</summary>
    public static void Init()
    {
        if (_harmony != null)
            return;
        _harmony = new Harmony(typeof(ForgeGame).Assembly.GetName().Name + ".forge-game");
        _harmony.PatchAll(typeof(Patches));
        // Valheim 1.0 only lets the assets it needs at the main menu load there; Forge builds creatures and props from
        // their prefabs at the main menu, so all assets must be loadable (what Jotunn switched on, too). Must run before
        // the asset loader starts, i.e. from a plugin's Awake.
        try
        {
            SoftReferenceableAssets.Runtime.MakeAllAssetsLoadable();
        }
        catch (Exception ex)
        {
            ForgeLog.Source.LogWarning($"Couldn't make all game assets loadable ({ex.Message}); creatures may not build at the main menu.");
        }
        SceneManager.sceneUnloaded += _ =>
        {
            AssetCache.Clear();
            _menuDb = null;
        };
    }

    // Lookups -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// A prefab by name: Forge's own clones, then ZNetScene, then ObjectDB (the game's, or the main menu's), then
    /// Valheim's soft-referenced assets (loaded on demand: creatures aren't loaded at the main menu), then any loaded
    /// object with that name. Same order Jotunn's PrefabManager.GetPrefab used.
    /// </summary>
    public static GameObject? GetPrefab(string name)
    {
        if (string.IsNullOrEmpty(name))
            return null;
        if (Clones.TryGetValue(name, out var clone) && clone != null)
            return clone;
        var hash = name.GetStableHashCode();
        if (ZNetScene.instance != null && NamedPrefabs(ZNetScene.instance) is { } named && named.TryGetValue(hash, out var fromScene) && fromScene != null)
            return fromScene;
        if (ObjectDB.instance != null && ItemByHash(ObjectDB.instance) is { } items && items.TryGetValue(hash, out var fromDb) && fromDb != null)
            return fromDb;
        if (_menuDb != null && _menuDb.m_items.FirstOrDefault(i => i != null && i.name == name) is { } fromMenu)
            return fromMenu;
        // Only a top-level object can be a prefab: a child that happens to share the name ("Boar" inside something else) isn't.
        return FromSoftReference(name) ?? (Find<GameObject>(name) is { } found && found.transform.parent == null ? found : null);
    }

    /// <summary>True once Valheim's soft-reference loader is up (loading earlier breaks it).</summary>
    private static bool SoftReferencesReady()
    {
        try
        {
            return SoftAssetLoader?.GetValue(null) is { } loader && LoaderInitialized != null &&
                   LoaderInitialized.DeclaringType!.IsInstanceOfType(loader) && LoaderInitialized.Invoke(loader, null) is true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// A prefab from Valheim's soft-reference catalog ("Assets/.../Boar.prefab" for "Boar"), loaded and held. Where a
    /// name appears more than once, a location or Deep North prop copy loses to the other (as Jotunn chose).
    /// </summary>
    private static GameObject? FromSoftReference(string name)
    {
        if (SoftLoaded.TryGetValue(name, out var loaded) && loaded != null)
            return loaded;
        if (!SoftReferencesReady())
        {
            ForgeLog.Source.LogDebug($"'{name}': Valheim's asset loader isn't ready yet");
            return null;
        }
        if (_softPrefabs == null)
        {
            ForgeLog.Source.LogDebug("Reading Valheim's soft-referenced asset catalog");
            _softPrefabs = new Dictionary<string, AssetID>(StringComparer.Ordinal);
            var paths = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in SoftReferenceableAssets.Runtime.GetAllAssetPathsInBundleMappedToAssetID())
            {
                if (!kv.Key.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) || kv.Key.StartsWith("Assets/UI/", StringComparison.OrdinalIgnoreCase))
                    continue;
                var key = System.IO.Path.GetFileNameWithoutExtension(kv.Key);
                if (paths.TryGetValue(key, out var old) && !Secondary(old))
                    continue;
                paths[key] = kv.Key;
                _softPrefabs[key] = kv.Value;
            }
        }

        if (!_softPrefabs.TryGetValue(name, out var id))
            return null;
        try
        {
            var reference = new SoftReference<GameObject>(id);
            reference.Load();
            var asset = reference.Asset;
            if (asset != null)
                SoftLoaded[name] = asset;
            return asset;
        }
        catch (Exception ex)
        {
            ForgeLog.Source.LogWarning($"Couldn't load '{name}' from Valheim's assets: {ex.Message}");
            return null;
        }
    }

    private static bool Secondary(string path) =>
        path.StartsWith("Assets/world/Locations", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("Assets/world/Props/DeepNorth", StringComparison.OrdinalIgnoreCase);

    /// <summary>Any loaded asset of type <typeparamref name="T"/> by name (a material to borrow, a station prefab…).</summary>
    public static T? Find<T>(string name) where T : Object
    {
        if (string.IsNullOrEmpty(name))
            return null;
        if (!AssetCache.TryGetValue(typeof(T), out var map))
        {
            map = new Dictionary<string, Object>(StringComparer.Ordinal);
            foreach (var asset in Resources.FindObjectsOfTypeAll(typeof(T)))
                if (asset != null && (!map.TryGetValue(asset.name, out var existing) || Better(asset, existing)))
                    map[asset.name] = asset;
            AssetCache[typeof(T)] = map;
        }

        return map.TryGetValue(name, out var found) && found != null ? (T)found : null;
    }

    /// <summary>Between two loaded objects with one name: a prefab (no parent) over a child, a working shader over the error one.</summary>
    private static bool Better(Object candidate, Object existing)
    {
        if (existing == null)
            return true;
        if (candidate is GameObject c && existing is GameObject e)
            return c.transform.parent == null && e.transform.parent != null;
        if (candidate is Material cm && existing is Material em)
            return IsError(em) && !IsError(cm);
        return false;
    }

    private static bool IsError(Material m) => m.shader == null || m.shader.name == "Hidden/InternalErrorShader";

    /// <summary>
    /// A crafting station by prefab name ("piece_workbench"), also when only the game's recipes reference it.
    /// <paramref name="db"/>: the ObjectDB being set up (during its Awake, ObjectDB.instance isn't it yet).
    /// </summary>
    public static CraftingStation? FindStation(string name, ObjectDB? db = null)
    {
        if (GetPrefab(name)?.GetComponent<CraftingStation>() is { } station)
            return station;
        foreach (var source in new[] { db, ObjectDB.instance, _menuDb })
            if (source != null && source.m_recipes.Select(r => r != null ? r.m_craftingStation : null).FirstOrDefault(s => s != null && s.name == name) is { } found)
                return found;
        return null;
    }

    /// <summary>An item's ItemDrop by prefab name, as a cost can use it; <paramref name="db"/> (being set up) is asked first.</summary>
    public static ItemDrop? FindItem(string name, ObjectDB? db = null)
    {
        if (db != null && db.GetItemPrefab(name) is { } fromDb && fromDb.GetComponent<ItemDrop>() is { } drop)
            return drop;
        return GetPrefab(name)?.GetComponent<ItemDrop>();
    }

    // Cloning and registration ------------------------------------------------------------------------------------

    /// <summary>
    /// A copy of <paramref name="source"/> named <paramref name="name"/>, kept under an inactive holder: no Awake runs
    /// while Forge swaps components, and it never shows in a scene. Null if the name is taken.
    /// </summary>
    public static GameObject? Clone(GameObject source, string name)
    {
        if (GetPrefab(name) is { } taken && taken != source)
            return null;
        var clone = Object.Instantiate(source, Container().transform, false);
        clone.name = name;
        Clones[name] = clone;
        return clone;
    }

    private static GameObject Container()
    {
        if (_container != null)
            return _container;
        _container = new GameObject("DrakesForge_Prefabs");
        _container.SetActive(false);
        Object.DontDestroyOnLoad(_container);
        return _container;
    }

    /// <summary>Makes a clone a network prefab now (if a world is loaded) and on every later ZNetScene.</summary>
    public static void AddPrefab(GameObject prefab)
    {
        Clones[prefab.name] = prefab;
        if (ZNetScene.instance != null)
            RegisterInScene(ZNetScene.instance, prefab);
    }

    /// <summary>A new item: network prefab, ObjectDB item (game and menu), and a recipe when <paramref name="spec"/> has costs.</summary>
    public static void AddItem(GameObject prefab, ItemSpec? spec)
    {
        if (prefab.layer == 0)
            prefab.layer = LayerMask.NameToLayer("item");
        AddPrefab(prefab);
        Items.Add((prefab, spec));
        if (_menuDb != null)
            RegisterItem(_menuDb, prefab);
    }

    /// <summary>A new piece: network prefab and an entry in its tool's piece table.</summary>
    public static void AddPiece(GameObject prefab, PieceSpec spec)
    {
        AddPrefab(prefab);
        Pieces.Add((prefab, spec));
    }

    /// <summary>The recipe Forge made for a new item (null for items without costs).</summary>
    public static Recipe? RecipeOf(GameObject prefab) => ItemRecipes.TryGetValue(prefab, out var recipe) ? recipe : null;

    private static void RegisterInScene(ZNetScene scene, GameObject prefab)
    {
        var named = NamedPrefabs(scene);
        var hash = prefab.name.GetStableHashCode();
        if (named == null || named.ContainsKey(hash))
            return;
        if (prefab.GetComponent<ZNetView>() != null)
            scene.m_prefabs.Add(prefab);
        else
            scene.m_nonNetViewPrefabs.Add(prefab);
        named.Add(hash, prefab);
    }

    private static void RegisterItem(ObjectDB db, GameObject prefab)
    {
        var drop = prefab.GetComponent<ItemDrop>();
        if (drop == null)
            return;
        // A clone keeps the base's drop prefab; drops must spawn the new item, not the vanilla one.
        var dropPrefab = drop.m_itemData.m_dropPrefab;
        if (dropPrefab == null || dropPrefab != prefab && dropPrefab.name != prefab.name)
            drop.m_itemData.m_dropPrefab = prefab;

        var byHash = ItemByHash(db);
        var hash = prefab.name.GetStableHashCode();
        if (byHash != null && byHash.ContainsKey(hash))
            return;
        db.m_items.Add(prefab);
        byHash?.Add(hash, prefab);
    }

    /// <summary>Rebuilds ObjectDB's lookup from its item list, skipping holes and doubles (other mods can leave either).</summary>
    private static void RebuildItemLookup(ObjectDB db)
    {
        var byHash = ItemByHash(db);
        if (byHash == null)
            return;
        byHash.Clear();
        foreach (var item in db.m_items)
        {
            if (item == null)
                continue;
            var hash = item.name.GetStableHashCode();
            if (!byHash.ContainsKey(hash))
                byHash.Add(hash, item);
        }
    }

    private static Piece.Requirement[] Resolve(IEnumerable<CostSpec> costs, string owner, ObjectDB db)
    {
        var result = new List<Piece.Requirement>();
        foreach (var cost in costs)
        {
            var item = FindItem(cost.Item, db);
            if (item == null)
            {
                ForgeLog.Source.LogWarning($"{owner}: no item '{cost.Item}'; left out of the cost");
                continue;
            }

            result.Add(new Piece.Requirement { m_resItem = item, m_amount = cost.Amount, m_amountPerLevel = cost.AmountPerLevel, m_recover = cost.Recover });
        }

        return result.ToArray();
    }

    private static CraftingStation? Station(string? name, string owner, ObjectDB db)
    {
        if (string.IsNullOrEmpty(name))
            return null;
        var station = FindStation(name!, db);
        if (station == null)
            ForgeLog.Source.LogWarning($"{owner}: no crafting station '{name}'");
        return station;
    }

    private static void RegisterRecipes(ObjectDB db)
    {
        foreach (var (prefab, spec) in Items)
        {
            if (prefab == null || spec == null || spec.Costs.Count == 0)
                continue;
            if (!ItemRecipes.TryGetValue(prefab, out var recipe) || recipe == null)
            {
                recipe = ScriptableObject.CreateInstance<Recipe>();
                recipe.name = "Recipe_" + prefab.name;
                recipe.m_amount = 1;
                recipe.m_enabled = true;
                recipe.m_qualityResultAmountMultiplier = 1;
                recipe.m_item = prefab.GetComponent<ItemDrop>();
                recipe.m_craftingStation = Station(spec.Station, prefab.name, db);
                recipe.m_minStationLevel = spec.MinStationLevel;
                recipe.m_resources = Resolve(spec.Costs, prefab.name, db);
                ItemRecipes[prefab] = recipe;
            }

            // Hot reload edits the recipe in place, so the same object goes back in on every world load.
            if (!db.m_recipes.Contains(recipe))
                db.m_recipes.Add(recipe);
        }
    }

    private static readonly HashSet<GameObject> CostsApplied = new();

    private static void RegisterPieces(ObjectDB db)
    {
        foreach (var (prefab, spec) in Pieces)
        {
            var piece = prefab != null ? prefab.GetComponent<Piece>() : null;
            if (piece == null)
                continue;
            var table = FindTable(db, spec.Table);
            if (table == null)
            {
                ForgeLog.Source.LogWarning($"{prefab!.name}: no build tool with piece table '{spec.Table}'");
                continue;
            }

            // Costs and station once (hot reload edits them on the prefab afterwards).
            if (CostsApplied.Add(prefab!))
            {
                if (spec.Costs.Count > 0)
                    piece.m_resources = Resolve(spec.Costs, prefab!.name, db);
                if (!string.IsNullOrEmpty(spec.Station))
                    piece.m_craftingStation = Station(spec.Station, prefab!.name, db);
                if (Category(spec.Category, prefab!.name) is { } category)
                    piece.m_category = category;
            }

            if (!table.m_pieces.Contains(prefab))
                table.m_pieces.Add(prefab);
        }
    }

    /// <summary>A tool's piece table by its object name ("_HammerPieceTable") or the tool's item name ("Hammer").</summary>
    private static PieceTable? FindTable(ObjectDB db, string name)
    {
        foreach (var item in db.m_items)
        {
            var table = item != null ? item.GetComponent<ItemDrop>()?.m_itemData?.m_shared?.m_buildPieces : null;
            if (table != null && (table.name == name || item!.name == name))
                return table;
        }

        return null;
    }

    // Jotunn's friendly names, so recipes written for it keep their tab.
    private static readonly Dictionary<string, string> CategoryAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Building"] = nameof(Piece.PieceCategory.BuildingWorkbench),
        ["HeavyBuild"] = nameof(Piece.PieceCategory.BuildingStonecutter),
        ["Mead"] = "Meads",
    };

    /// <summary>A hammer tab from a recipe's category: Valheim's own names, or Building / HeavyBuild / Mead. Null keeps the base's.</summary>
    internal static Piece.PieceCategory? Category(string? name, string owner)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        var key = name!.Trim();
        if (CategoryAliases.TryGetValue(key, out var alias))
            key = alias;
        if (Enum.TryParse<Piece.PieceCategory>(key, true, out var category) && Enum.IsDefined(typeof(Piece.PieceCategory), category))
            return category;
        ForgeLog.Source.LogWarning($"{owner}: no build tab '{name}' (use {string.Join(", ", Enum.GetNames(typeof(Piece.PieceCategory)))}); keeping the base's tab");
        return null;
    }

    // Patches -----------------------------------------------------------------------------------------------------

    private static bool HasWork => Clones.Count > 0 || Items.Count > 0 || Pieces.Count > 0;

    [HarmonyPatch]
    private static class Patches
    {
        // Lowest priority: other mods' menu hooks have run, like Jotunn's own (Priority.Last).
        [HarmonyPatch(typeof(ObjectDB), nameof(ObjectDB.CopyOtherDB)), HarmonyPrefix, HarmonyPriority(Priority.Last)]
        private static void MenuDb(ObjectDB other)
        {
            _menuDb = other;
            try
            {
                VanillaPrefabsAvailable?.Invoke();
            }
            catch (Exception ex)
            {
                ForgeLog.Source.LogError($"Building packs failed: {ex}");
            }

            RebuildItemLookup(other);
            foreach (var (prefab, _) in Items)
                if (prefab != null)
                    RegisterItem(other, prefab);
        }

        [HarmonyPatch(typeof(ObjectDB), nameof(ObjectDB.Awake)), HarmonyPrefix]
        private static void ItemsAndRecipes(ObjectDB __instance)
        {
            if (Items.Count == 0)
                return;
            RebuildItemLookup(__instance);
            foreach (var (prefab, _) in Items)
                if (prefab != null)
                    RegisterItem(__instance, prefab);
            RegisterRecipes(__instance);
        }

        [HarmonyPatch(typeof(ObjectDB), nameof(ObjectDB.Awake)), HarmonyPostfix, HarmonyPriority(Priority.Low)]
        private static void PiecesAndDone(ObjectDB __instance)
        {
            if (SceneManager.GetActiveScene().name != "main")
                return;
            if (Pieces.Count > 0)
                RegisterPieces(__instance);
            try
            {
                Registered?.Invoke();
            }
            catch (Exception ex)
            {
                ForgeLog.Source.LogError($"After registering: {ex}");
            }
        }

        [HarmonyPatch(typeof(ZNetScene), nameof(ZNetScene.Awake)), HarmonyPostfix]
        private static void NetworkPrefabs(ZNetScene __instance)
        {
            foreach (var prefab in Clones.Values)
                if (prefab != null)
                    RegisterInScene(__instance, prefab);
        }

        [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned)), HarmonyPostfix]
        private static void KnownRecipes(Player __instance)
        {
            if (HasWork && __instance == Player.m_localPlayer)
                UpdateKnownRecipes?.Invoke(__instance, null);
        }
    }
}
