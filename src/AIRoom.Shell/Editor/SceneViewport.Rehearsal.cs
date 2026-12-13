using System.Windows.Media;
using System.Windows.Media.Media3D;
using AIRoom.Core;

namespace AIRoom.Shell.Editor;

public sealed partial class SceneViewport
{
    private readonly Model3DGroup _rehearsalWorld = new();
    private StudioArmPose _armPose;

    // This overlay has no hit-test tags and never changes a scene instance or its bounds.
    public void SetRehearsalArm(StudioArmPose pose)
    {
        _armPose = pose;
        DrawRehearsalArm();
    }

    public void FrameReach(StudioReachInfo reach)
    {
        if (reach == null || _previewCamera != null) return;
        var shoulder = ToPoint(reach.Shoulder);
        var grip = ToPoint(reach.Grip);
        _pivot = shoulder + (grip - shoulder) * .5;
        var axis = shoulder - grip;
        if (axis.X * axis.X + axis.Z * axis.Z > .0001)
            _yaw = System.Math.Atan2(axis.X, axis.Z) * 180 / System.Math.PI + 59;
        _pitch = 19;
        _distance = System.Math.Max(1.55, (grip - shoulder).Length * 2.4);
        _eye = _pivot + OffsetFromAngles(_yaw, _pitch) * _distance;
        UpdateCamera();
    }

    private void DrawRehearsalArm()
    {
        _rehearsalWorld.Children.Clear();
        if (_armPose == null || _previewCamera != null || !_showOverlays) return;
        var shoulder = ToPoint(_armPose.Shoulder);
        var elbow = ToPoint(_armPose.Elbow);
        var wrist = ToPoint(_armPose.Wrist);
        Color arm = Color.FromRgb(45, 188, 169);
        Color joint = Color.FromRgb(218, 255, 249);
        AddLine(_rehearsalWorld, shoulder, elbow, .024, arm, null, false);
        AddLine(_rehearsalWorld, elbow, wrist, .024, arm, null, false);
        var size = new Size3D(.046, .046, .046);
        foreach (var point in new[] { shoulder, elbow, wrist })
            AddUnregisteredBox(_rehearsalWorld, null, point, size, joint);
        AddUnregisteredBox(_rehearsalWorld, null, ToPoint(_armPose.PropGrip),
            new Size3D(.055, .085, .055), Color.FromRgb(224, 158, 54));
    }
}
