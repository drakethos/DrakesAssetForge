using System;
using System.Collections.Generic;
using System.Linq;
using DrakesForge.Format;
using UnityEngine;

namespace DrakesForge.Runtime;

/// <summary>
/// Rigged model files (look.mesh.file with a skin): each skinned submesh becomes a SkinnedMeshRenderer bound, by bone
/// name, to the prefab's own skeleton. The game's animations then move it like the mesh it replaces. Bones the file has
/// and the prefab doesn't follow their nearest parent that it does have.
/// </summary>
internal static class Skinning
{
    /// <summary>
    /// Where rigged parts hang: next to the replaced body, under its Animator, so animator culling still sees a renderer
    /// to keep animating for. Their own transform doesn't matter: skinned vertices follow the bones.
    /// </summary>
    public static Transform Holder(GameObject prefab)
    {
        var animator = prefab.GetComponentInChildren<Animator>(true);
        return animator != null ? animator.transform : prefab.transform;
    }

    /// <summary>The prefab's bones by name, skipping what Forge added. Names used twice are reported as ambiguous.</summary>
    private static Dictionary<string, Transform> Bones(GameObject prefab, HashSet<string> ambiguous)
    {
        var bones = new Dictionary<string, Transform>(StringComparer.Ordinal);
        foreach (var t in prefab.GetComponentsInChildren<Transform>(true))
        {
            if (IsForgeMade(t, prefab.transform))
                continue;
            if (bones.ContainsKey(t.name))
                ambiguous.Add(t.name);
            else
                bones[t.name] = t;
        }
        return bones;
    }

    private static bool IsForgeMade(Transform t, Transform root)
    {
        for (; t != null && t != root; t = t.parent)
            if (t.name.StartsWith("forge_", StringComparison.Ordinal))
                return true;
        return false;
    }

    /// <summary>
    /// Builds the model's skinned submeshes under <see cref="GameNames.SkinChild"/>. Returns the submeshes it couldn't
    /// rig (no skin, or none of their bones on the prefab): the caller draws those as still meshes.
    /// </summary>
    public static HashSet<int> Build(GameObject prefab, GlbModel model, IReadOnlyList<Material> materials, Material fallback,
        SkinnedMeshRenderer? replaced, string file, List<string> warnings)
    {
        var unrigged = new HashSet<int>();
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        var bones = Bones(prefab, ambiguous);
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        var resolved = new Dictionary<int, Transform[]?>();
        GameObject? holder = null;

        for (var i = 0; i < model.Submeshes.Count; i++)
        {
            var sub = model.Submeshes[i];
            if (sub.Skin < 0 || sub.Skin >= model.Skins.Count)
            {
                unrigged.Add(i);
                continue;
            }

            if (!resolved.TryGetValue(sub.Skin, out var skinBones))
                resolved[sub.Skin] = skinBones = Resolve(model, model.Skins[sub.Skin], bones, missing, replaced);
            if (skinBones == null)
            {
                unrigged.Add(i);
                continue;
            }

            if (holder == null)
            {
                holder = new GameObject(GameNames.SkinChild);
                holder.transform.SetParent(Holder(prefab), false);
            }

            var part = new GameObject($"glb{i}_{sub.Name ?? "mesh"}");
            part.transform.SetParent(holder.transform, false);
            var skin = model.Skins[sub.Skin];
            var mesh = MeshOf(sub, part.name);
            mesh.boneWeights = Weights(sub);
            mesh.bindposes = BindPoses(skin);

            var renderer = part.AddComponent<SkinnedMeshRenderer>();
            renderer.sharedMesh = mesh;
            renderer.bones = skinBones;
            renderer.rootBone = replaced != null && replaced.rootBone != null ? replaced.rootBone : skinBones[0];
            renderer.sharedMaterial = sub.Material >= 0 && sub.Material < materials.Count ? materials[sub.Material] : fallback;
            renderer.localBounds = LocalBounds(mesh, skin, skinBones, renderer.rootBone, replaced);
            if (replaced != null)
            {
                renderer.quality = replaced.quality;
                renderer.shadowCastingMode = replaced.shadowCastingMode;
                renderer.receiveShadows = replaced.receiveShadows;
            }
        }

        if (missing.Count > 0)
            warnings.Add($"look.mesh.file '{file}': bones not on {prefab.name}, their vertices follow the nearest parent bone: {string.Join(", ", missing.Take(12).ToArray())}{(missing.Count > 12 ? $" (+{missing.Count - 12} more)" : "")}");
        var used = model.Skins.SelectMany(s => s.Joints).Select(j => model.Nodes[j].Name).Where(n => n != null && ambiguous.Contains(n)).Distinct().ToList();
        if (used.Count > 0)
            warnings.Add($"look.mesh.file '{file}': {prefab.name} has more than one bone named {string.Join(", ", used.ToArray())}; the first is used");
        if (model.Skins.Count > 0 && resolved.Values.Any(v => v == null))
            warnings.Add($"look.mesh.file '{file}': none of the model's bones are on {prefab.name}, so it's shown as a still model");
        return unrigged;
    }

    /// <summary>The prefab's transform for each joint, or null when not one joint (or a parent of one) is found.</summary>
    private static Transform[]? Resolve(GlbModel model, GlbSkin skin, Dictionary<string, Transform> bones, SortedSet<string> missing, SkinnedMeshRenderer? replaced)
    {
        var result = new Transform[skin.Joints.Length];
        var found = 0;
        var fallback = replaced != null && replaced.rootBone != null ? replaced.rootBone : null;
        for (var j = 0; j < skin.Joints.Length; j++)
        {
            Transform? bone = null;
            for (var n = skin.Joints[j]; n >= 0 && bone == null; n = model.Nodes[n].Parent)
            {
                var name = model.Nodes[n].Name;
                if (name != null && bones.TryGetValue(name, out var t))
                    bone = t;
                else if (n == skin.Joints[j])
                    missing.Add(name ?? $"node {n}");
                else
                    continue;
                if (bone != null && n == skin.Joints[j])
                    found++;
            }

            result[j] = bone ?? fallback!;
        }

        return found == 0 || result.Any(b => b == null) ? null : result;
    }

    private static Mesh MeshOf(GlbSubmesh sub, string name)
    {
        var mesh = new Mesh { name = name, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
        var vertices = new Vector3[sub.Positions.Length / 3];
        for (var v = 0; v < vertices.Length; v++)
            vertices[v] = new Vector3(sub.Positions[v * 3], sub.Positions[v * 3 + 1], sub.Positions[v * 3 + 2]);
        mesh.vertices = vertices;
        if (sub.Normals.Length == sub.Positions.Length)
        {
            var normals = new Vector3[vertices.Length];
            for (var v = 0; v < normals.Length; v++)
                normals[v] = new Vector3(sub.Normals[v * 3], sub.Normals[v * 3 + 1], sub.Normals[v * 3 + 2]);
            mesh.normals = normals;
        }
        if (sub.Uvs.Length == vertices.Length * 2)
        {
            var uvs = new Vector2[vertices.Length];
            for (var v = 0; v < uvs.Length; v++)
                uvs[v] = new Vector2(sub.Uvs[v * 2], sub.Uvs[v * 2 + 1]);
            mesh.uv = uvs;
        }
        mesh.triangles = sub.Indices;
        if (sub.Normals.Length != sub.Positions.Length)
            mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    /// <summary>Unity's BoneWeight, heaviest first.</summary>
    private static BoneWeight[] Weights(GlbSubmesh sub)
    {
        var result = new BoneWeight[sub.Positions.Length / 3];
        var pairs = new (int joint, float weight)[4];
        for (var v = 0; v < result.Length; v++)
        {
            for (var k = 0; k < 4; k++)
                pairs[k] = (sub.Joints[v * 4 + k], sub.Weights[v * 4 + k]);
            Array.Sort(pairs, (a, b) => b.weight.CompareTo(a.weight));
            result[v] = new BoneWeight
            {
                boneIndex0 = pairs[0].joint, weight0 = pairs[0].weight,
                boneIndex1 = pairs[1].joint, weight1 = pairs[1].weight,
                boneIndex2 = pairs[2].joint, weight2 = pairs[2].weight,
                boneIndex3 = pairs[3].joint, weight3 = pairs[3].weight
            };
        }
        return result;
    }

    /// <summary>The file's inverse bind matrices (column-major, like Unity's Matrix4x4 constructor takes them).</summary>
    private static Matrix4x4[] BindPoses(GlbSkin skin)
    {
        var a = skin.InverseBindMatrices;
        var result = new Matrix4x4[skin.Joints.Length];
        for (var j = 0; j < result.Length; j++)
        {
            var o = j * 16;
            result[j] = new Matrix4x4(
                new Vector4(a[o], a[o + 1], a[o + 2], a[o + 3]),
                new Vector4(a[o + 4], a[o + 5], a[o + 6], a[o + 7]),
                new Vector4(a[o + 8], a[o + 9], a[o + 10], a[o + 11]),
                new Vector4(a[o + 12], a[o + 13], a[o + 14], a[o + 15]));
        }
        return result;
    }

    /// <summary>
    /// Culling bounds in the root bone's space: the mesh at bind time, plus the replaced body's own bounds (which leave
    /// room for how far its animations reach).
    /// </summary>
    private static Bounds LocalBounds(Mesh mesh, GlbSkin skin, Transform[] bones, Transform rootBone, SkinnedMeshRenderer? replaced)
    {
        var index = Array.IndexOf(bones, rootBone);
        Matrix4x4 toRootBone;
        if (index >= 0)
            toRootBone = BindPoses(skin)[index];
        else
            toRootBone = rootBone.worldToLocalMatrix * bones[0].localToWorldMatrix * BindPoses(skin)[0];

        var b = mesh.bounds;
        var result = new Bounds(toRootBone.MultiplyPoint3x4(b.center), Vector3.zero);
        for (var c = 0; c < 8; c++)
            result.Encapsulate(toRootBone.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents, new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1))));
        if (replaced != null && replaced.rootBone == rootBone)
            result.Encapsulate(replaced.localBounds);
        return result;
    }

    /// <summary>
    /// After instance sync copied the skin child from the prefab: point its renderers at the instance's bones (a copy
    /// still points at the prefab's), matched by path from the root.
    /// </summary>
    public static void Rebind(GameObject prefab, GameObject instance)
    {
        var copy = Holder(instance).Find(GameNames.SkinChild);
        if (copy == null)
            return;
        foreach (var renderer in copy.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            renderer.bones = renderer.bones.Select(b => Map(b, prefab.transform, instance.transform)).ToArray();
            renderer.rootBone = Map(renderer.rootBone, prefab.transform, instance.transform);
        }
    }

    private static Transform Map(Transform bone, Transform fromRoot, Transform toRoot)
    {
        if (bone == null)
            return bone!;
        var path = new List<string>();
        for (var t = bone; t != null && t != fromRoot; t = t.parent)
            path.Add(t.name);
        var result = toRoot;
        for (var i = path.Count - 1; i >= 0 && result != null; i--)
            result = result.Find(path[i]);
        return result != null ? result : bone;
    }
}
