using Godot;
using Drycastle.ShooterCore.Soccer;

namespace Drycastle.Shooter.Soccer;

/// <summary>
/// The scoreboard of the Soccer event: two posts and a screen in the middle of one touchline of the pitch, a few metres out and turned to the centre spot, showing
/// <see cref="ScoreboardFace"/> (drawn into a <see cref="SubViewport"/> on a <see cref="QuadMesh"/>, as the intel screen is). Client only; built when a match is
/// announced and freed when it ends. Costless away from the pitch: beyond <see cref="ViewRangeM"/> of the camera the board is hidden and the viewport does not render.
/// Within range it draws again only when what it shows changed (a goal, the clock's second), for a few frames (the layout settles a frame or two after a text change).
/// </summary>
public sealed partial class Scoreboard : Node3D
{
    /// <summary>Metres from the touchline to the posts, and the board's size, and how high the posts stand.</summary>
    public const float OutM = 4f, WidthM = 4.4f, HeightM = 1.5f, PostM = 2.5f, CentreHeightM = 1.7f;
    public const float ViewRangeM = 160f;
    const float FrameM = 0.07f, DepthM = 0.06f, PostWidthM = 0.12f;

    readonly ScoreboardFace _face;
    readonly Node3D _rig;
    readonly SubViewport _vp;
    bool _near;
    int _renders;

    /// <summary>The board for <paramref name="pitch"/>, on the touchline of its +y side, facing the centre spot.</summary>
    public Scoreboard(Pitch pitch, SoccerKits kits)
    {
        Name = "SoccerScoreboard";
        var ground = pitch.Centre.Y;
        var at = pitch.ToWorld(new System.Numerics.Vector2(0, pitch.HalfWidth + OutM), ground);
        var face = new Vector3(pitch.Centre.X - at.X, 0, pitch.Centre.Z - at.Z).Normalized(); // the way the screen looks: to the centre spot
        Position = new Vector3(at.X, ground, at.Z);

        var steel = new StandardMaterial3D { AlbedoColor = new Color(0.10f, 0.115f, 0.10f), Roughness = 0.75f, Metallic = 0.4f };
        var posts = new Node3D { Name = "Posts", Basis = Basis.LookingAt(-face, Vector3.Up) };
        AddChild(posts);
        foreach (var side in new[] { -1f, 1f })
            posts.AddChild(new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new Vector3(PostWidthM, PostM, PostWidthM) },
                Position = new Vector3(side * (WidthM / 2 + FrameM + PostWidthM / 2), PostM / 2, DepthM / 2),
                MaterialOverride = steel,
            });

        var logical = new Vector2I((int)MathF.Round(WidthM * ScoreboardFace.PxPerMetre), (int)MathF.Round(HeightM * ScoreboardFace.PxPerMetre));
        _vp = new SubViewport
        {
            Size = logical * 2, Size2DOverride = logical, Size2DOverrideStretch = true, // laid out in logical pixels, drawn at twice the resolution
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled, TransparentBg = false, Disable3D = true, GuiDisableInput = true,
        };
        AddChild(_vp);
        _face = new ScoreboardFace(kits);
        _vp.AddChild(_face);

        // local +Z is the way the screen faces: the frame stands 7 cm deep on the posts, the glass 2 mm in front of it
        _rig = new Node3D { Name = "Rig", Transform = new Transform3D(Basis.LookingAt(-face, Vector3.Up), new Vector3(0, CentreHeightM, 0)), Visible = false };
        AddChild(_rig);
        _rig.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(WidthM + 2 * FrameM, HeightM + 2 * FrameM, DepthM) },
            Position = new Vector3(0, 0, DepthM / 2),
            MaterialOverride = steel,
        });
        _rig.AddChild(new MeshInstance3D
        {
            Mesh = new QuadMesh { Size = new Vector2(WidthM, HeightM) },
            Position = new Vector3(0, 0, DepthM + 0.002f),
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, // a lit screen, not lit by the sun
                AlbedoTexture = _vp.GetTexture(),
                AlbedoTextureForceSrgb = true, // a viewport's texture is already in display colours; without this the screen looks washed out
                TextureFilter = BaseMaterial3D.TextureFilterEnum.Linear,
            },
        });
    }

    /// <summary>Shows the score, the whole seconds left and the phase.</summary>
    public void Show(byte home, byte away, int seconds, SoccerPhase phase)
    {
        if (_face.Show(home, away, seconds, phase)) _renders = 3;
    }

    public override void _Process(double delta)
    {
        var cam = GetViewport().GetCamera3D();
        var near = cam != null && cam.GlobalPosition.DistanceTo(_rig.GlobalPosition) <= ViewRangeM;
        if (near != _near)
        {
            _near = near;
            _rig.Visible = near;
            if (!near) _vp.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
            else _renders = 3;
        }
        if (!near || _renders <= 0) return;
        _renders--;
        _vp.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
    }
}
