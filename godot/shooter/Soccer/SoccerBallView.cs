using Godot;
using Drycastle.Shooter.Weapons;
using Drycastle.ShooterCore.Soccer;

namespace Drycastle.Shooter.Soccer;

/// <summary>
/// The Soccer event's ball on the client: a sphere of the server's radius with the classic black and white look (<c>soccer_ball.gdshader</c>), turning by how far it moved
/// (it rolls: the top goes the way the ball goes). It does not turn while a keeper holds it, and is not turned by a jump of the entity (a reset to the centre spot).
/// </summary>
public sealed partial class SoccerBallView : Node3D
{
    /// <summary>The radius (metres) the match plays with (<see cref="SoccerConfig.BallRadiusM"/>).</summary>
    public const float RadiusM = 0.11f;
    public const string ShaderPath = "res://shaders/soccer_ball.gdshader";
    /// <summary>A step longer than this in one frame is a teleport (the ball went back to the centre spot), not a roll.</summary>
    const float TeleportM = 3f;

    readonly MeshInstance3D? _mesh;
    Basis _orient = Basis.Identity;
    Vector3 _last;
    bool _placed;
    int _frames;

    public SoccerBallView()
    {
        if (!ShotFx.Enabled) return;
        var shader = GD.Load<Shader>(ShaderPath);
        _mesh = new MeshInstance3D
        {
            Name = "Ball",
            Mesh = new SphereMesh { Radius = RadiusM, Height = RadiusM * 2, RadialSegments = 24, Rings = 12 },
            MaterialOverride = shader == null ? new StandardMaterial3D { AlbedoColor = new Color(0.92f, 0.92f, 0.9f) } : new ShaderMaterial { Shader = shader },
        };
        AddChild(_mesh);
    }

    /// <summary>The ball's centre this frame; <paramref name="held"/>: in a keeper's hands, so it does not turn.</summary>
    public void Place(Vector3 centre, bool held)
    {
        GlobalPosition = centre;
        var step = centre - _last;
        _last = centre;
        if (!_placed) { _placed = true; return; }
        step.Y = 0;
        var d = step.Length();
        if (held || d < 1e-4f || d > TeleportM || _mesh == null) return;
        _orient = new Basis(Vector3.Up.Cross(step / d), d / RadiusM) * _orient;
        if (++_frames % 64 == 0) _orient = _orient.Orthonormalized(); // a long roll adds up float error
        _mesh.Basis = _orient;
    }
}
