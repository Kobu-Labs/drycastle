using Godot;
using Drycastle.ShooterCore.Soccer;

namespace Drycastle.Shooter.Soccer;

/// <summary>
/// The scoreboard of the Soccer event: a simple black panel, twice as wide as it is high, on two posts, like a village football ground's LED board (GLOSSARY "Scoreboard"). It stands
/// <see cref="OutM"/> outside the pitch's -y touchline, in the middle of it, facing +y: the clubhouse and its stand are on the +y side of the pitch, so the people there look at its face
/// across the pitch. Where it stands is worked out from the pitch (centre, yaw, width), so it follows a pitch that is moved. What it shows is drawn by <see cref="ScoreboardRaster"/>
/// into one small texture, redrawn only when the score or the minute changes; the rest is four boxes and a quad. Client only; built when a match is announced, freed when it ends.
/// Beyond <see cref="ViewRangeM"/> of the camera the engine culls it (visibility range), so there is nothing to do per frame.
/// </summary>
public sealed partial class Scoreboard : Node3D
{
    /// <summary>The face's size, how far outside the touchline the posts stand, and how high the panel's lower edge is over the ground (metres).</summary>
    public const float FaceWidthM = 5f, FaceHeightM = FaceWidthM / ScoreboardRaster.Aspect, OutM = 3.5f, BottomM = 1.4f;
    public const float ViewRangeM = 250f;
    const float FrameM = 0.08f, DepthM = 0.12f, PostM = 0.14f, PostBelowM = 0.5f;

    readonly float _matchSeconds;
    readonly StandardMaterial3D _faceMaterial;
    ImageTexture? _texture;
    (int Home, int Away, int Minute) _shown = (-1, -1, -1);

    /// <param name="ground">The ground's height at a world x, z (NaN where unknown: the pitch's own height is used).</param>
    /// <param name="matchSeconds">The length of a match, which the minute is counted against (shown as 90 minutes).</param>
    public Scoreboard(Pitch pitch, Func<float, float, float> ground, float matchSeconds)
    {
        Name = "SoccerScoreboard";
        _matchSeconds = matchSeconds;
        var at = pitch.ToWorld(new System.Numerics.Vector2(0, -(pitch.HalfWidth + OutM)), 0);
        var dir = pitch.ToWorldDir(new System.Numerics.Vector2(0, 1));
        var face = new Vector3(dir.X, 0, dir.Y).Normalized(); // the way the face looks: across the pitch, to the stand
        var y = ground(at.X, at.Z);
        Position = new Vector3(at.X, float.IsFinite(y) ? y : pitch.Centre.Y, at.Z);
        Basis = Basis.LookingAt(-face, Vector3.Up); // local +Z is the way the face looks

        var steel = new StandardMaterial3D { AlbedoColor = new Color(0.09f, 0.095f, 0.10f), Roughness = 0.7f, Metallic = 0.35f };
        var topM = BottomM + FaceHeightM;
        foreach (var side in new[] { -1f, 1f })
            Add(new BoxMesh { Size = new Vector3(PostM, topM + PostBelowM, PostM) }, new Vector3(side * (FaceWidthM / 2 - 0.4f), (topM - PostBelowM) / 2, -DepthM - PostM / 2), steel);
        Add(new BoxMesh { Size = new Vector3(FaceWidthM + 2 * FrameM, FaceHeightM + 2 * FrameM, DepthM) }, new Vector3(0, BottomM + FaceHeightM / 2, -DepthM / 2), steel); // the thin dark frame, the panel's body
        _faceMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, // lit LEDs, not lit by the sun
            TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic, // the dots must not shimmer from far away
        };
        Add(new QuadMesh { Size = new Vector2(FaceWidthM, FaceHeightM) }, new Vector3(0, BottomM + FaceHeightM / 2, 0.004f), _faceMaterial);
    }

    void Add(Mesh mesh, Vector3 at, Material material) =>
        AddChild(new MeshInstance3D { Mesh = mesh, Position = at, MaterialOverride = material, VisibilityRangeEnd = ViewRangeM });

    /// <summary>Shows the score and the minute of a match with <paramref name="clockLeft"/> seconds to run. Draws only when one of them changed.</summary>
    public void Show(byte home, byte away, float clockLeft)
    {
        var shown = (Home: (int)home, Away: (int)away, Minute: ScoreboardRaster.MinuteOf(clockLeft, _matchSeconds));
        if (shown == _shown) return;
        _shown = shown;
        var pixels = ScoreboardRaster.NewBuffer();
        ScoreboardRaster.Draw(pixels, shown.Home, shown.Away, shown.Minute);
        var image = Image.CreateFromData(ScoreboardRaster.Width, ScoreboardRaster.Height, false, Image.Format.Rgba8, pixels);
        image.GenerateMipmaps();
        if (_texture == null)
        {
            _texture = ImageTexture.CreateFromImage(image);
            _faceMaterial.AlbedoTexture = _texture;
        }
        else _texture.Update(image);
    }
}
