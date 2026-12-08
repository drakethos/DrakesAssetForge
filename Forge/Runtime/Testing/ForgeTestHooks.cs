#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DrakesForge.Runtime.Testing;

/// <summary>
/// DrakesTestLab finds methods marked with an attribute named <c>TestHookAttribute</c> by name, with no reference to it.
/// Debug builds only: these never ship.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class TestHookAttribute : Attribute
{
    public TestHookAttribute(string name) => Name = name;
    public string Name { get; }
}

internal static class ForgeTestHooks
{
    /// <summary>
    /// What a built prefab draws: "glbParts=N;tris=N;textured=N;vanilla=N". Counts renderers on the prefab that are
    /// enabled (glb parts are the ones whose mesh is named glb*, vanilla is any other enabled mesh renderer).
    /// </summary>
    [TestHook("forge.drawReport")]
    private static string DrawReport(string prefab)
    {
        var go = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(prefab) : null;
        if (go == null && ObjectDB.instance != null)
            go = ObjectDB.instance.GetItemPrefab(prefab);
        if (go == null)
        {
            // What the game sees in the default push folder, to tell "pack missing" from "pack failed to build".
            var push = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DrakesAssetForge", "Push");
            var seen = System.IO.Directory.Exists(push)
                ? string.Join(", ", System.IO.Directory.GetDirectories(push).Select(d => System.IO.Path.GetFileName(d) + (System.IO.File.Exists(System.IO.Path.Combine(d, "forgepack.json")) ? "" : "(no manifest)")).ToArray())
                : "(no push folder)";
            throw new InvalidOperationException($"prefab '{prefab}' isn't registered; push folder holds: {seen}");
        }

        int glb = 0, tris = 0, textured = 0, vanilla = 0;
        foreach (var r in LookApplier.VisualRenderers(go).Where(r => r.enabled))
        {
            var mesh = r is MeshRenderer ? r.GetComponent<MeshFilter>()?.sharedMesh : (r as SkinnedMeshRenderer)?.sharedMesh;
            if (mesh != null && mesh.name.StartsWith("glb", StringComparison.Ordinal))
            {
                glb++;
                tris += mesh.triangles.Length / 3;
                if (r.sharedMaterial != null && r.sharedMaterial.HasProperty("_MainTex") && r.sharedMaterial.GetTexture("_MainTex") != null)
                    textured++;
            }
            else
            {
                vanilla++;
            }
        }

        return $"glbParts={glb};tris={tris};textured={textured};vanilla={vanilla}";
    }

    /// <summary>
    /// Everything the game knows about a Forge-made prefab, as "key=value;…" (keys sorted, stable for "contains" checks):
    /// zns (in ZNetScene's lookup), db (times in ObjectDB.m_items), recipes (ObjectDB recipes making it), station, lvl,
    /// costs (item:amount, recipe or piece), table + inTable (times in that piece table), tab, drop (self = drops itself),
    /// layer, name. Missing parts are left out, so "contains" can test both presence and absence.
    /// </summary>
    [TestHook("forge.registration")]
    private static string Registration(string prefab)
    {
        var info = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var hash = prefab.GetStableHashCode();
        var scene = ZNetScene.instance;
        var inScene = scene != null ? scene.GetPrefab(hash) : null;
        info["zns"] = inScene != null ? "1" : "0";

        var db = ObjectDB.instance;
        var go = inScene ?? (db != null ? db.GetItemPrefab(prefab) : null) ?? ForgeGame.GetPrefab(prefab);
        if (go == null)
            return "missing";
        info["layer"] = LayerMask.LayerToName(go.layer);

        if (db != null)
        {
            info["db"] = db.m_items.Count(i => i != null && i.name == prefab).ToString();
            var recipes = db.m_recipes.Where(r => r != null && r.m_item != null && r.m_item.name == prefab).ToList();
            info["recipes"] = recipes.Count.ToString();
            if (recipes.FirstOrDefault() is { } recipe)
            {
                info["station"] = recipe.m_craftingStation != null ? recipe.m_craftingStation.name : "none";
                info["lvl"] = recipe.m_minStationLevel.ToString();
                info["costs"] = Costs(recipe.m_resources);
            }
        }

        if (go.GetComponent<ItemDrop>() is { } drop)
        {
            info["name"] = drop.m_itemData.m_shared.m_name;
            var dp = drop.m_itemData.m_dropPrefab;
            info["drop"] = dp == null ? "none" : dp == go ? "self" : dp.name;
        }

        if (go.GetComponent<Piece>() is { } piece)
        {
            info["name"] = piece.m_name;
            info["tab"] = piece.m_category.ToString();
            info["station"] = piece.m_craftingStation != null ? piece.m_craftingStation.name : "none";
            info["costs"] = Costs(piece.m_resources);
            if (db != null)
                foreach (var tool in db.m_items)
                {
                    var table = tool != null ? tool.GetComponent<ItemDrop>()?.m_itemData.m_shared.m_buildPieces : null;
                    var n = table != null ? table.m_pieces.Count(p => p == go) : 0;
                    if (n == 0)
                        continue;
                    info["table"] = table!.name;
                    info["inTable"] = n.ToString();
                }
        }

        if (go.GetComponent<Character>() is { } character && go.GetComponent<ItemDrop>() == null)
            info["name"] = character.m_name;

        return string.Join(";", info.Select(kv => kv.Key + "=" + kv.Value).ToArray());
    }

    private static string Costs(Piece.Requirement[]? requirements) =>
        requirements == null || requirements.Length == 0
            ? "none"
            : string.Join(",", requirements.Select(r => (r?.m_resItem != null ? r.m_resItem.name : "NULL") + ":" + (r?.m_amount ?? 0)).ToArray());

    private static readonly Dictionary<int, Vector3[]> LastPose = new();

    /// <summary>
    /// A spawned rigged creature (the nearest instance of the prefab to the player), as "key=value;…" (sorted):
    /// skinned (Forge skinned parts drawing), bones (their bone slots), bound (slots on this instance's own skeleton),
    /// vanillaOn (vanilla renderers still drawing), size (posed size / the hidden vanilla body's posed size, 2 decimals),
    /// moved (yes/no since the last call for this instance, or first). Call twice with a wait between to see animation.
    /// </summary>
    [TestHook("forge.skinReport")]
    private static string SkinReport(string prefab)
    {
        var player = Player.m_localPlayer;
        var instance = UnityEngine.Object.FindObjectsByType<ZNetView>(FindObjectsSortMode.None)
            .Where(v => v != null && GameNames.PrefabName(v.gameObject.name) == prefab)
            .OrderBy(v => player != null ? Vector3.Distance(v.transform.position, player.transform.position) : 0f)
            .Select(v => v.gameObject)
            .FirstOrDefault() ?? throw new InvalidOperationException($"no '{prefab}' in the world (spawn one first)");

        var holder = Skinning.Holder(instance).Find(GameNames.SkinChild);
        var ours = holder != null ? holder.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.enabled).ToList() : new List<SkinnedMeshRenderer>();
        var vanilla = LookApplier.VisualRenderers(instance).Where(r => holder == null || !r.transform.IsChildOf(holder)).ToList();
        var bones = ours.SelectMany(r => r.bones).ToList();
        var info = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["skinned"] = ours.Count.ToString(),
            ["bones"] = bones.Count.ToString(),
            ["bound"] = bones.Count(b => b != null && b.IsChildOf(instance.transform) && (holder == null || !b.IsChildOf(holder))).ToString(),
            ["vanillaOn"] = vanilla.Count(r => r.enabled).ToString()
        };

        var pose = ours.SelectMany(Baked).ToArray();
        var body = vanilla.OfType<SkinnedMeshRenderer>().OrderByDescending(r => r.sharedMesh != null ? r.sharedMesh.vertexCount : 0).FirstOrDefault();
        if (pose.Length > 0 && body != null)
            info["size"] = (Size(pose) / Mathf.Max(Size(Baked(body)), 1e-4f)).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

        var id = instance.GetInstanceID();
        if (!LastPose.TryGetValue(id, out var last) || last.Length != pose.Length)
            info["moved"] = "first";
        else
        {
            var most = 0f;
            for (var i = 0; i < pose.Length; i++)
                most = Mathf.Max(most, (pose[i] - last[i]).magnitude);
            info["moved"] = most > 0.002f ? "yes" : "no";
        }
        LastPose[id] = pose;
        return string.Join(";", info.Select(kv => kv.Key + "=" + kv.Value).ToArray());
    }

    /// <summary>The renderer's vertices as posed right now, relative to the creature (so walking doesn't count as moving).</summary>
    private static Vector3[] Baked(SkinnedMeshRenderer r)
    {
        var mesh = new Mesh();
        try
        {
            r.BakeMesh(mesh, true);
            var root = r.transform.root;
            return mesh.vertices.Select(v => root.InverseTransformPoint(r.transform.TransformPoint(v))).ToArray();
        }
        finally
        {
            UnityEngine.Object.Destroy(mesh);
        }
    }

    /// <summary>The longest side of the points' box.</summary>
    private static float Size(Vector3[] points)
    {
        if (points.Length == 0)
            return 0;
        var b = new Bounds(points[0], Vector3.zero);
        foreach (var p in points)
            b.Encapsulate(p);
        return Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));
    }

    /// <summary>
    /// Writes a file inside the push folder (hot reload test): "file" is relative to the push folder
    /// ("ForgeRuntimeTest/items/forge_test_sword.json"), "text" its new content. Returns the full path written.
    /// </summary>
    [TestHook("forge.writePushFile")]
    private static string WritePushFile(string file, string text)
    {
        var push = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DrakesAssetForge", "Push");
        var path = System.IO.Path.GetFullPath(System.IO.Path.Combine(push, file));
        if (!path.StartsWith(System.IO.Path.GetFullPath(push), StringComparison.Ordinal))
            throw new InvalidOperationException("file must stay inside the push folder");
        System.IO.File.WriteAllText(path, text);
        return path;
    }
}
#endif
