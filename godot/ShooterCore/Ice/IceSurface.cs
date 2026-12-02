using Drycastle.ShooterCore.Waters;

namespace Drycastle.ShooterCore.Ice;

/// <summary>Questions the client's effects ask of the sheet at a point (docs/ice.md, #513): is this ice I am looking at, so a ripple or a splash must not be drawn.</summary>
public static class IceSurface
{
    /// <summary>How far from the top plane (m) a point still counts as on the ice: a bullet's end, a corpse, a rocket's burst.</summary>
    public const float TopToleranceM = 0.4f;

    /// <summary>
    /// The body whose intact ice has its top at the Godot point (<paramref name="x"/>, <paramref name="y"/>, <paramref name="z"/>) (within <see cref="TopToleranceM"/> of
    /// <see cref="IceSheet.TopY"/>), or null: open water, a hole, dry land, or a sheet not built yet.
    /// </summary>
    public static WaterBody? TopAt(Water water, float x, float y, float z)
    {
        if (water.Ice.Sheet is not { } sheet || water.BodyAt(x, z) is not { } body) return null;
        return MathF.Abs(y - IceSheet.TopY(body)) <= TopToleranceM && sheet.Intact(body, x, z) ? body : null;
    }
}
