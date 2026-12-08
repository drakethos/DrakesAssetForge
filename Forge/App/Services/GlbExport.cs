using System.Numerics;
using DrakesForge.Format;
using DrakesForge.Valheim;
using StbImageWriteSharp;

namespace DrakesForge.App.Services;

/// <summary>Writes a vanilla prefab's model as a .glb (meshes, material colours and albedo textures) for Blender and friends.</summary>
public static class GlbExport
{
    /// <summary>Full-size albedo textures; the preview's 512 px copies are too soft to edit.</summary>
    public const int TextureSize = 4096;

    public sealed record Result(int Parts, int Triangles, int Materials, int Textures, IReadOnlyList<string> Problems, int Bones = 0);

    /// <summary>
    /// <paramref name="worn"/> exports armour and capes as worn (bind pose) instead of as dropped.
    /// Only the materials the written parts use are included.
    /// </summary>
    public static Result Write(VanillaModel model, string path, bool worn = false)
    {
        var parts = worn && model.WornParts.Count > 0 ? model.WornParts : model.Parts;
        return WriteParts(parts, slot =>
        {
            if (slot < 0 || slot >= model.Materials.Count)
                return new SlotMaterial("default", Vector4.One, null, false);
            var m = model.Materials[slot];
            var c = m.Info.Color.Length >= 4 ? m.Info.Color : new float[] { 1, 1, 1, 1 };
            return new SlotMaterial(m.Info.Name, new Vector4(c[0], c[1], c[2], c[3]), m.Albedo, m.Info.Translucent);
        }, worn ? null : model, path, model.Problems);
    }

    /// <summary>One material slot as written: name, base colour, albedo (or none), see-through.</summary>
    public readonly record struct SlotMaterial(string Name, Vector4 Color, RgbaImage? Albedo, bool Blend);

    /// <summary>
    /// Writes any set of parts (in the viewer's mirrored space, as <see cref="ModelPart"/>s are) with a material per slot.
    /// Parts whose <see cref="ModelPart.Skin"/> points into <paramref name="rig"/>'s skins are written rigged.
    /// </summary>
    public static Result WriteParts(IReadOnlyList<ModelPart> parts, Func<int, SlotMaterial> materialOf, VanillaModel? rig, string path,
        IReadOnlyList<string>? problems = null)
    {
        if (parts.Count == 0)
            throw new InvalidOperationException("There's no model to export.");

        // Re-index materials to the ones in use so the file isn't full of unused slots.
        var slotToMaterial = new Dictionary<int, int>();
        var materials = new List<GlbMaterial>();
        var textureCount = 0;
        var encoded = new Dictionary<RgbaImage, byte[]>();
        foreach (var slot in parts.Select(p => p.MaterialSlot).Distinct().OrderBy(s => s))
        {
            slotToMaterial[slot] = materials.Count;
            var m = materialOf(slot);
            byte[]? png = null;
            if (m.Albedo != null && !encoded.TryGetValue(m.Albedo, out png))
                encoded[m.Albedo] = png = EncodePng(m.Albedo);
            materials.Add(new GlbMaterial
            {
                Name = m.Name,
                BaseColor = new[] { m.Color.X, m.Color.Y, m.Color.Z, m.Color.W },
                BaseColorImage = png,
                BaseColorMimeType = "image/png",
                Blend = m.Blend
            });
            if (png != null)
                textureCount++;
        }

        var rigged = rig != null && parts.Any(p => p.Skin >= 0) ? Skeleton(rig, Path.GetFileNameWithoutExtension(path)) : null;
        var submeshes = parts.Select(p => new GlbSubmesh
        {
            Name = p.Name.Replace('#', '_').Replace('/', '.'),
            // Back to Unity's space: the viewer mirrors X and reverses the winding.
            Positions = MirrorX(p.Positions),
            Normals = MirrorX(p.Normals),
            Uvs = p.Uvs,
            Indices = ReverseWinding(p.Indices),
            Material = slotToMaterial[p.MaterialSlot],
            Skin = rigged != null && p.Skin >= 0 && p.Skin < rigged.Value.SkinOf.Length ? rigged.Value.SkinOf[p.Skin] : -1,
            Joints = p.Joints,
            Weights = p.Weights
        }).ToList();

        var bytes = GlbWriter.Write(new GlbModel
        {
            Submeshes = submeshes,
            Materials = materials,
            Nodes = rigged?.Nodes ?? new List<GlbNode>(),
            Skins = rigged?.Skins ?? new List<GlbSkin>()
        });
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllBytes(path, bytes);
        var bones = rigged?.Skins.SelectMany(k => k.Joints).Distinct().Count() ?? 0;
        return new Result(parts.Count, parts.Sum(p => p.Indices.Length / 3), materials.Count, textureCount, problems ?? Array.Empty<string>(), bones);
    }

    /// <summary>
    /// The bones the rigged parts use, with every node above them up to the prefab root (named <paramref name="rootName"/>),
    /// in the prefab's own names and pose. Renderers sharing one skeleton and bind pose share one skin, so Blender makes
    /// one armature. Null when nothing is rigged.
    /// </summary>
    private static (List<GlbNode> Nodes, List<GlbSkin> Skins, int[] SkinOf)? Skeleton(VanillaModel model, string rootName)
    {
        if (model.Skins.Count == 0 || model.Transforms.Count == 0)
            return null;

        var wanted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var bone in model.Skins.SelectMany(k => k.Bones))
            for (string? p = bone; p != null; p = p.Length == 0 ? null : p.Contains('/') ? p[..p.LastIndexOf('/')] : "")
                if (!wanted.Add(p))
                    break;

        var nodes = new List<GlbNode>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var t in model.Transforms) // parents before children
        {
            if (!wanted.Contains(t.Path) || index.ContainsKey(t.Path))
                continue;
            var root = t.Path.Length == 0;
            index[t.Path] = nodes.Count;
            nodes.Add(new GlbNode
            {
                Name = root ? rootName : t.Name,
                Parent = root ? -1 : index[t.ParentPath!],
                Translation = root ? new[] { 0f, 0f, 0f } : new[] { t.LocalPosition.X, t.LocalPosition.Y, t.LocalPosition.Z },
                Rotation = root ? new[] { 0f, 0f, 0f, 1f } : new[] { t.LocalRotation.X, t.LocalRotation.Y, t.LocalRotation.Z, t.LocalRotation.W },
                Scale = root ? new[] { 1f, 1f, 1f } : new[] { t.LocalScale.X, t.LocalScale.Y, t.LocalScale.Z }
            });
        }

        var skins = new List<GlbSkin>();
        var skinOf = new int[model.Skins.Count];
        for (var i = 0; i < model.Skins.Count; i++)
        {
            var k = model.Skins[i];
            var joints = k.Bones.Select(b => index[b]).ToArray();
            // System.Numerics' row-vector matrices, read row by row, are glTF's column-major column-vector layout.
            var matrices = k.BindPoses.SelectMany(m => new[]
            {
                m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
                m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44
            }).ToArray();
            var same = skins.FindIndex(s => s.Joints.SequenceEqual(joints)
                                            && s.InverseBindMatrices.Zip(matrices, (a, b) => Math.Abs(a - b)).All(d => d < 1e-4f));
            if (same < 0)
            {
                skins.Add(new GlbSkin { Joints = joints, InverseBindMatrices = matrices });
                same = skins.Count - 1;
            }
            skinOf[i] = same;
        }

        return (nodes, skins, skinOf);
    }

    private static byte[] EncodePng(RgbaImage image)
    {
        var rgba = (byte[])image.Bgra.Clone();
        for (var i = 0; i < rgba.Length; i += 4)
            (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);
        using var stream = new MemoryStream();
        new ImageWriter().WritePng(rgba, image.Width, image.Height, ColorComponents.RedGreenBlueAlpha, stream);
        return stream.ToArray();
    }

    private static float[] MirrorX(float[] xyz)
    {
        var r = (float[])xyz.Clone();
        for (var i = 0; i < r.Length; i += 3)
            r[i] = -r[i];
        return r;
    }

    private static int[] ReverseWinding(int[] indices)
    {
        var r = (int[])indices.Clone();
        for (var t = 0; t + 2 < r.Length; t += 3)
            (r[t + 1], r[t + 2]) = (r[t + 2], r[t + 1]);
        return r;
    }
}
