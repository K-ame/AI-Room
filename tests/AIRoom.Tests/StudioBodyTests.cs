using System;
using System.Linq;
using System.Numerics;
using AIRoom.Core;

namespace AIRoom.Tests;

public class StudioBodyTests
{
    private static StudioTarget Cup(RoomDefinition room, SceneDefinition scene) =>
        World.CreateStudio(room, scene, "arm", new ManualClock(Fx.T0))
            .ObserveStudio().Targets.Single(t => t.Verb == "drink");

    private static void Close(Vector3 expected, float[] actual) =>
        Assert.True((expected - new Vector3(actual)).Length() < .00005f, $"expected {expected}, got {new Vector3(actual)}");

    [Spec("STUDIO-15", "a seated body follows authored yaw or the position of its facing target")]
    public void Facing()
    {
        var room = StudioTests.Room();
        var scene = StudioTests.Scene();
        var anchor = room.Objects.Single(x => x.Id == "desk_chair").Anchors.Single();
        var pos = new Vector3(anchor.Pos);
        var pc = scene.Instances.Single(x => x.Id == "desk_pc");
        var table = scene.Instances.Single(x => x.Id == pc.Parent);
        var forward = new Vector3(pc.Pos) + new Vector3(table.Pos) - pos;
        forward.Y = 0;
        forward = Vector3.Normalize(forward);
        var right = Vector3.Cross(Vector3.UnitY, forward);
        Close(pos + Vector3.UnitY * .6f + right * .17f + forward * .04f, Cup(room, scene).Reach.Shoulder);
        anchor.Facing = new FacingDef { Yaw = 90 };
        Close(pos + new Vector3(.04f, .6f, -.17f), Cup(room, scene).Reach.Shoulder);
    }

    [Spec("STUDIO-16", "world grip follows scale and Y then X then Z rotation before the parent transform")]
    public void SceneTransforms()
    {
        var scene = StudioTests.Scene();
        var cup = scene.Instances.Single(x => x.Id == "cup_01");
        var table = scene.Instances.Single(x => x.Id == cup.Parent);
        cup.Scale = new[] { 1f, 2f, 1f };
        cup.RotEulerDeg = new[] { 90f, 90f, 0f };
        table.RotEulerDeg = new[] { 90f, 90f, 90f };
        // Grip (0,.16,0) becomes (0,0,.16) on the cup. The parent's Y-X-Z maps (x,y,z) to (-x,z,y).
        var local = new Vector3(cup.Pos) + new Vector3(0, 0, .16f);
        var target = Cup(StudioTests.Room(), scene);
        Close(new Vector3(table.Pos) + new Vector3(-local.X, local.Z, local.Y), target.Reach.Grip);
        Assert.True(target.Reach.DistanceM > target.Reach.MaxReachM);
        Assert.Equal("too_far", target.Reach.Failure);
        Assert.Equal("unreachable", target.Status);
    }

    [Spec("STUDIO-17", "hidden ancestors remove work, gaze and drinking options together")]
    public void Visibility()
    {
        var scene = StudioTests.Scene();
        scene.Instances.Single(x => x.Id == "desk_main").Visible = false;
        scene.Instances.Single(x => x.Id == "window_01").Visible = false;
        var view = World.CreateStudio(StudioTests.Room(), scene, "hidden", new ManualClock(Fx.T0)).ObserveStudio();
        Assert.Equal("rest", view.Targets.Single().Verb);
        Assert.False(view.Options.Any(x => x.Verb == "work"));
    }

    [Spec("STUDIO-18", "a proposed world-space displacement puts a distant cup through a fresh reach test")]
    public void MoveIntoReach()
    {
        var scene = StudioTests.Scene();
        var cup = scene.Instances.Single(x => x.Id == "cup_01");
        cup.Pos[2] -= .9f;
        var room = StudioTests.Room();
        var metrics = Cup(room, scene).Reach;
        Assert.Equal("too_far", metrics.Failure);
        Assert.NotNull(metrics.SuggestedWorldDelta);
        Assert.True(Math.Abs(metrics.MaxReachM - .57) < 1e-6);
        for (int i = 0; i < 3; i++) cup.Pos[i] += metrics.SuggestedWorldDelta[i];
        Assert.Null(Cup(room, scene).Reach.Failure);
    }
}
