using System;
using System.Linq;
using DrakesForge.Format;
using Xunit;

namespace DrakesForge.Format.Tests;

public class GlbWriterTests
{
    private static GlbModel Sample() => new()
    {
        Submeshes = new[]
        {
            new GlbSubmesh
            {
                Name = "tri",
                Positions = new float[] { 0, 0, 1, 1, 0, 1, 0, 1, 1 },
                Normals = new float[] { 0, 0, 1, 0, 0, 1, 0, 0, 1 },
                Uvs = new float[] { 0, 0, 1, 0, 0, 1 },
                Indices = new[] { 0, 1, 2 },
                Material = 0
            },
            new GlbSubmesh
            {
                Name = "quad",
                Positions = new float[] { 0, 0, 0, 2, 0, 0, 2, 2, 0, 0, 2, 0 },
                Indices = new[] { 0, 1, 2, 0, 2, 3 },
                Material = -1
            }
        },
        Materials = new[] { new GlbMaterial { Name = "stone", BaseColor = new[] { 0.5f, 0.25f, 0.125f, 1f }, Blend = true } }
    };

    [Fact]
    public void ReadsBackWhatWasWritten()
    {
        var read = GlbReader.Read(GlbWriter.Write(Sample()));

        Assert.Equal(2, read.Submeshes.Count);
        var tri = read.Submeshes[0];
        Assert.Equal("tri", tri.Name);
        Assert.Equal(new float[] { 0, 0, 1, 1, 0, 1, 0, 1, 1 }, tri.Positions);
        Assert.Equal(new float[] { 0, 0, 1, 0, 0, 1, 0, 0, 1 }, tri.Normals);
        Assert.Equal(new float[] { 0, 0, 1, 0, 0, 1 }, tri.Uvs);
        Assert.Equal(new[] { 0, 1, 2 }, tri.Indices);
        Assert.Equal(0, tri.Material);
        Assert.Equal(new[] { 0, 1, 2, 0, 2, 3 }, read.Submeshes[1].Indices);
        Assert.Equal(-1, read.Submeshes[1].Material);
        Assert.Empty(read.Warnings);
    }

    [Fact]
    public void KeepsMaterialColourBlendAndTexture()
    {
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 };
        var model = Sample();
        model.Materials[0].BaseColorImage = png;
        model.Materials[0].BaseColorMimeType = "image/png";

        var material = GlbReader.Read(GlbWriter.Write(model)).Materials.Single();

        Assert.Equal("stone", material.Name);
        Assert.Equal(new[] { 0.5f, 0.25f, 0.125f, 1f }, material.BaseColor);
        Assert.True(material.Blend);
        Assert.Equal(png, material.BaseColorImage);
    }

    [Fact]
    public void FlipsUnityIntoGltfSpace()
    {
        // Unity (0,0,1) is glTF (0,0,-1); V runs bottom-up in Unity and top-down in glTF.
        var data = GlbWriter.Write(Sample());
        var json = System.Text.Encoding.UTF8.GetString(data, 20, (int)BitConverter.ToUInt32(data, 12));
        Assert.Contains("\"min\":[0,0,-1]", json);
        Assert.Contains("\"max\":[1,1,-1]", json);
    }

    [Fact]
    public void RefusesAModelWithNoGeometry() =>
        Assert.Throws<GlbException>(() => GlbWriter.Write(new GlbModel()));

    [Fact]
    public void RefusesFacesOutsideTheVertices()
    {
        var model = new GlbModel
        {
            Submeshes = new[] { new GlbSubmesh { Positions = new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, Indices = new[] { 0, 1, 3 } } }
        };
        Assert.Throws<GlbException>(() => GlbWriter.Write(model));
    }

    /// <summary>A two-bone rig: root at the origin, "tip" 1 up and turned 90° about Y (a rotation whose Z flip matters).</summary>
    private static GlbModel Rigged()
    {
        var model = Sample();
        var turn = (float)Math.Sqrt(0.5);
        model.Nodes = new[]
        {
            new GlbNode { Name = "Boar" },
            new GlbNode { Name = "Pelvis", Parent = 0, Translation = new[] { 0f, 0.5f, 0.25f } },
            new GlbNode { Name = "Head", Parent = 1, Translation = new[] { 0f, 0.5f, 0.5f }, Rotation = new[] { 0f, turn, 0f, turn }, Scale = new[] { 1f, 2f, 1f } }
        };
        // Bind matrices with a value in every cell, so a wrong flip or a transposed layout shows.
        var matrices = Enumerable.Range(0, 32).Select(i => i * 0.5f - 3f).ToArray();
        model.Skins = new[] { new GlbSkin { Joints = new[] { 1, 2 }, InverseBindMatrices = matrices } };
        model.Submeshes[0].Skin = 0;
        model.Submeshes[0].Joints = new[] { 0, 1, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0 };
        model.Submeshes[0].Weights = new[] { 0.75f, 0.25f, 0, 0, 1, 0, 0, 0, 2, 2, 0, 0 };
        return model;
    }

    [Fact]
    public void RiggedModelKeepsItsSkeletonSkinAndWeights()
    {
        var model = Rigged();
        var read = GlbReader.Read(GlbWriter.Write(model));

        Assert.Empty(read.Warnings);
        Assert.Equal(new[] { "Boar", "Pelvis", "Head" }, read.Nodes.Take(3).Select(n => n.Name));
        Assert.Equal(new[] { -1, 0, 1 }, read.Nodes.Take(3).Select(n => n.Parent));
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(model.Nodes[i].Translation, read.Nodes[i].Translation);
            Assert.Equal(model.Nodes[i].Rotation, read.Nodes[i].Rotation);
            Assert.Equal(model.Nodes[i].Scale, read.Nodes[i].Scale);
        }

        var skin = Assert.Single(read.Skins);
        Assert.Equal(new[] { 1, 2 }, skin.Joints);
        Assert.Equal(model.Skins[0].InverseBindMatrices, skin.InverseBindMatrices);

        var tri = read.Submeshes[0];
        Assert.Equal(0, tri.Skin);
        Assert.Equal(model.Submeshes[0].Joints, tri.Joints);
        // Weights come back normalised (the third vertex's 2 + 2 becomes 0.5 + 0.5).
        Assert.Equal(new[] { 0.75f, 0.25f, 0, 0, 1, 0, 0, 0, 0.5f, 0.5f, 0, 0 }, tri.Weights);
        Assert.Equal(model.Submeshes[0].Positions, tri.Positions);
        Assert.Equal(-1, read.Submeshes[1].Skin);
        Assert.Empty(read.Submeshes[1].Joints);
    }

    [Fact]
    public void RiggedFileFlipsBindMatricesIntoGltfSpace()
    {
        var bytes = GlbWriter.Write(Rigged());
        var json = System.Text.Encoding.UTF8.GetString(bytes, 20, BitConverter.ToInt32(bytes, 12));
        var doc = DrakesForge.Format.Json.JsonValue.Parse(json.TrimEnd(' '));
        // Head's local Z position and its quaternion's x, y flip sign; scale doesn't.
        var head = doc["nodes"]!.Items[2];
        Assert.Equal(-0.5, head["translation"]!.Items[2].AsNumber());
        Assert.Equal(-Math.Sqrt(0.5), head["rotation"]!.Items[1].AsNumber()!.Value, 5);
        Assert.Equal(2.0, head["scale"]!.Items[1].AsNumber());
        Assert.Equal(0, doc["nodes"]!.Items[3]["skin"]!.AsNumber());
        Assert.Null(doc["nodes"]!.Items[4]["skin"]);
    }

    [Fact]
    public void SkinWithAJointOutsideTheFileIsRefused()
    {
        var model = Rigged();
        model.Skins[0].Joints = new[] { 1, 9 };
        Assert.Throws<GlbException>(() => GlbWriter.Write(model));
    }
}
