namespace Drycastle.ShooterCore.Waters;

/// <summary>
/// The numbers of a thing that sits under water but is drawn without a depth test against the water (the crystal's light, particles and glints, docs/ice.md and crystals.md): the water is a
/// translucent skin that writes no depth, so whatever is meant to be under it is clipped at the surface by these (Godot-free, so they are tested). Heights are world y (m).
/// </summary>
public static class Submersion
{
    /// <summary>A light under water keeps this much of its reach below the surface (m): its range ends just short of the surface, never on it.</summary>
    public const float LightMarginM = 0.05f;
    /// <summary>The least reach (m) a light under water keeps.</summary>
    public const float MinLightRangeM = 0.2f;
    /// <summary>How fast a light under water dies with the water above it (1 / m): energy x exp(-this * depth of the light).</summary>
    public const float LightAbsorbPerM = 0.9f;
    /// <summary>The dimmest a light under water gets (fraction of its energy): a soft glow is left.</summary>
    public const float MinLightScale = 0.25f;

    /// <summary>The range of a light at <paramref name="lightY"/> under a surface at <paramref name="surfaceY"/>: cut to end before the surface. A light at or above it keeps its range.</summary>
    public static float LightRange(float range, float lightY, float surfaceY) =>
        lightY >= surfaceY ? range : MathF.Min(range, MathF.Max(MinLightRangeM, surfaceY - lightY - LightMarginM));

    /// <summary>The fraction of its energy a light under water keeps (1 at or above the surface).</summary>
    public static float LightScale(float lightY, float surfaceY) =>
        lightY >= surfaceY ? 1f : Math.Clamp(MathF.Exp(-LightAbsorbPerM * (surfaceY - lightY)), MinLightScale, 1f);

    /// <summary>
    /// The half-size of an emission volume (a sphere's radius, a box's half height) that keeps its top under the surface: <paramref name="extent"/> cut to what fits over a centre at
    /// <paramref name="centreY"/> with a particle of half height <paramref name="particleHalf"/>. Negative: not even the centre fits, nothing may be emitted.
    /// </summary>
    public static float FitExtent(float extent, float centreY, float particleHalf, float surfaceY)
    {
        var room = surfaceY - centreY - particleHalf;
        return room < 0f ? -1f : MathF.Min(extent, room);
    }

    /// <summary>
    /// The longest life (s, at most <paramref name="life"/>) of a particle that starts at <paramref name="startY"/> with the upward speed <paramref name="vUp"/> (negative: down) under the
    /// vertical acceleration <paramref name="gY"/> and does not rise above <paramref name="surfaceY"/> (its top, <paramref name="particleHalf"/> over its centre). 0 when it starts above.
    /// A particle that only falls keeps its life.
    /// </summary>
    public static float MaxLifetime(float life, float startY, float vUp, float gY, float particleHalf, float surfaceY)
    {
        var top = surfaceY - particleHalf;
        if (startY > top) return 0f;
        const int steps = 64;
        for (var i = 1; i <= steps; i++)
        {
            var t = life * i / steps;
            if (startY + vUp * t + 0.5f * gY * t * t > top) return life * (i - 1) / steps;
        }
        return life;
    }
}
