using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DrakesForge.Format;
using DrakesForge.Valheim;
using StbImageSharp;

namespace DrakesForge.App.Services;

/// <summary>Turns a pack's .glb into the model the viewport and <c>render</c> draw, like a vanilla prefab's.</summary>
public static class GlbPreview
{
    /// <summary>The model at <paramref name="path"/>, or null with <paramref name="error"/> saying why it can't be shown.</summary>
    public static VanillaModel? Load(string path, out string? error)
    {
        try
        {
            var model = GlbReader.Read(File.ReadAllBytes(path));
            error = model.Warnings.Count > 0 ? string.Join(" ", model.Warnings) : null;
            return FromModel(model);
        }
        catch (Exception ex) when (ex is GlbException or IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return null;
        }
    }

    public static VanillaModel FromModel(GlbModel model)
    {
        var materials = model.Materials.Select((m, i) => new ModelMaterial
        {
            Info = new MaterialInfo { Name = m.Name ?? $"glb material {i}", Shader = "glb", Color = m.BaseColor, Translucent = m.Blend },
            Albedo = Decode(m.BaseColorImage)
        }).ToList();

        // Submeshes without a material share one default slot at the end.
        var defaultSlot = materials.Count;
        materials.Add(new ModelMaterial { Info = new MaterialInfo { Name = "glb default", Shader = "glb", Color = new float[] { 1, 1, 1, 1 } } });

        // GlbReader gives Unity space; the viewport (like MeshDecoder.ToPart for vanilla) wants X mirrored and the
        // winding reversed. Without this, fitted collision boxes and snap points land mirrored in game.
        var parts = model.Submeshes.Select((sub, i) =>
        {
            var normals = sub.Normals.Length == sub.Positions.Length ? sub.Normals : SmoothNormals(sub.Positions, sub.Indices);
            return new ModelPart
            {
                Name = $"glb{i}_{sub.Name ?? "mesh"}",
                Positions = MirrorX(sub.Positions),
                Normals = MirrorX(normals),
                Uvs = sub.Uvs.Length == sub.Positions.Length / 3 * 2 ? sub.Uvs : new float[sub.Positions.Length / 3 * 2],
                Indices = ReverseWinding(sub.Indices),
                MaterialSlot = sub.Material >= 0 && sub.Material < model.Materials.Count ? sub.Material : defaultSlot,
                Skin = sub.Skin,
                Joints = sub.Joints,
                Weights = sub.Weights
            };
        }).ToList();

        // Rigged files: bones by name (the editor poses them on the base creature's skeleton). The inverse bind matrices
        // are column-major with column vectors, which read row by row is System.Numerics' row-vector form.
        var skins = model.Skins.Select((skin, i) => new ModelSkin
        {
            RendererPath = $"glb skin {i}",
            Bones = skin.Joints.Select(j => model.Nodes[j].Name ?? $"node {j}").ToList(),
            BindPoses = Enumerable.Range(0, skin.Joints.Length).Select(j =>
            {
                var a = skin.InverseBindMatrices;
                var o = j * 16;
                return new System.Numerics.Matrix4x4(a[o], a[o + 1], a[o + 2], a[o + 3], a[o + 4], a[o + 5], a[o + 6], a[o + 7],
                    a[o + 8], a[o + 9], a[o + 10], a[o + 11], a[o + 12], a[o + 13], a[o + 14], a[o + 15]);
            }).ToList()
        }).ToList();

        return new VanillaModel
        {
            Parts = parts,
            Skins = skins,
            Materials = materials,
            Problems = model.Warnings.ToList()
        };
    }

    /// <summary>Decodes an embedded PNG/JPG to the BGRA the software renderer uses. Null if there's no image or it can't be read.</summary>
    private static RgbaImage? Decode(byte[]? bytes)
    {
        if (bytes == null)
            return null;
        try
        {
            using var stream = new MemoryStream(bytes);
            var image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
            var bgra = new byte[image.Data.Length];
            for (var i = 0; i < bgra.Length; i += 4)
            {
                bgra[i] = image.Data[i + 2];
                bgra[i + 1] = image.Data[i + 1];
                bgra[i + 2] = image.Data[i];
                bgra[i + 3] = image.Data[i + 3];
            }
            return new RgbaImage { Width = image.Width, Height = image.Height, Bgra = bgra };
        }
        catch (Exception)
        {
            // A texture that won't decode just isn't shown; the model still is.
            return null;
        }
    }

    private static float[] MirrorX(float[] xyz)
    {
        var mirrored = (float[])xyz.Clone();
        for (var i = 0; i < mirrored.Length; i += 3)
            mirrored[i] = -mirrored[i];
        return mirrored;
    }

    private static int[] ReverseWinding(int[] indices)
    {
        var reversed = (int[])indices.Clone();
        for (var t = 0; t + 2 < reversed.Length; t += 3)
            (reversed[t + 1], reversed[t + 2]) = (reversed[t + 2], reversed[t + 1]);
        return reversed;
    }

    /// <summary>Per-vertex normals averaged from the faces that use each vertex (for files without normals).</summary>
    private static float[] SmoothNormals(float[] positions, int[] indices)
    {
        var normals = new float[positions.Length];
        for (var t = 0; t + 2 < indices.Length; t += 3)
        {
            var a = indices[t] * 3;
            var b = indices[t + 1] * 3;
            var c = indices[t + 2] * 3;
            var ux = positions[b] - positions[a];
            var uy = positions[b + 1] - positions[a + 1];
            var uz = positions[b + 2] - positions[a + 2];
            var vx = positions[c] - positions[a];
            var vy = positions[c + 1] - positions[a + 1];
            var vz = positions[c + 2] - positions[a + 2];
            var n = new[] { uy * vz - uz * vy, uz * vx - ux * vz, ux * vy - uy * vx };
            foreach (var v in new[] { a, b, c })
                for (var k = 0; k < 3; k++)
                    normals[v + k] += n[k];
        }
        for (var i = 0; i + 2 < normals.Length; i += 3)
        {
            var length = (float)Math.Sqrt(normals[i] * normals[i] + normals[i + 1] * normals[i + 1] + normals[i + 2] * normals[i + 2]);
            if (length > 0)
            {
                normals[i] /= length;
                normals[i + 1] /= length;
                normals[i + 2] /= length;
            }
        }
        return normals;
    }
}
