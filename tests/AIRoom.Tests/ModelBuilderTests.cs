using System;
using System.Linq;
using AIRoom.Workbench;

namespace AIRoom.Tests;

public class ModelBuilderTests
{
    [Spec("E-MODEL-01", "primitive parts produce real GLB geometry in editor coordinates and sRGB colours")]
    public void Build()
    {
        ModelPart[] parts =
        [
            new() { Name = "block", Shape = "box", Size = [2, 1, .25f], Center = [1, 2, 3],
                RotEulerDeg = [0, 90, 0], Color = "#8080ff" },
            new() { Name = "round", Shape = "cylinder", Size = [1, 1, 1], Color = "#00ff00" },
            new() { Name = "ellipsoid", Shape = "sphere", Size = [1, 3, 2], Color = "#00ff00" }
        ];
        byte[] glb = ModelBuilder.Build(parts);
        Assert.True(glb.AsSpan().StartsWith("glTF"u8));
        Assert.SequenceEqual(glb, ModelBuilder.Build(parts));
        var model = LayoutModel.Decode(glb);
        Assert.Null(model.Issue);
        Assert.Equal(3, model.Nodes.Count);
        var bounds = model.Bounds("block");
        Assert.True(Math.Abs(bounds.Min[0] - .875f) < 1e-5 && Math.Abs(bounds.Max[2] - 4) < 1e-5);
        var mesh = model.Parts("block").Single().Mesh;
        Assert.Equal(36, mesh.Indices.Length);
        Assert.True(Math.Abs(mesh.BaseColor.X - .21586) < .0001);
        Assert.Equal(1f, mesh.BaseColor.Z);
        Assert.True(Math.Abs(model.Bounds("ellipsoid").Max[1] - 1.5f) < 1e-5);
        Assert.True(Math.Abs(model.Bounds("round").Min[0] + .5f) < 1e-5);
        Assert.True(model.Parts(null).All(p => p.Mesh.Indices.Length >= 36));
    }

    [Spec("E-MODEL-02", "invalid dimensions, duplicates and unknown primitives fail without a partial asset")]
    public void Invalid()
    {
        var ok = new ModelPart { Name = "p", Shape = "box", Size = [1, 2, 3], Color = "#103050" };
        Assert.Throws<ArgumentException>(() => ModelBuilder.Build(null));
        Assert.Throws<ArgumentException>(() => ModelBuilder.Build([]));
        Assert.Throws<ArgumentException>(() => ModelBuilder.Build([ok, ok]));
        Assert.Throws<ArgumentException>(() => ModelBuilder.Build([ok, null]));
        foreach (var invalid in new[] { ok with { Name = "../x" }, ok with { Shape = "file" },
            ok with { Size = [0, 1, 1] }, ok with { Center = [1] }, ok with { Color = "red" },
            ok with { RotEulerDeg = [0, float.NaN, 0] } })
            Assert.Throws<ArgumentException>(() => ModelBuilder.Build([invalid]));
    }
}
