namespace Drycastle.MapLoader.Objects;

/// <summary>
/// How far small map geometry is drawn (#386 Client performance: finish measuring what costs GPU time and what is inside net). Without a range every placed
/// object and detail patch was drawn out to the 2 km far plane: the village dump alone (781 junk piles in about 100 x 130 m) was 2.34 M triangles and
/// ~780 draws whenever it was in view. Gameplay-visible: these are the distances at which things fade out. Pure (no Godot types), unit-tested.
/// </summary>
public static class DrawRangeRules
{
    /// <summary>The nearest a placed object ever fades out (m): grass tufts, bags, cans, dishes.</summary>
    public const float ObjectMinM = 150f;
    /// <summary>Range of a placed object = <see cref="ObjectBaseM"/> + <see cref="ObjectPerSizeM"/> x its size (m), at least <see cref="ObjectMinM"/>: a 2 m crate 180 m, a 6 m trash pile 300 m.</summary>
    public const float ObjectBaseM = 120f;
    public const float ObjectPerSizeM = 30f;
    /// <summary>A solid object at least this tall (m) is cover a player crouches behind ...</summary>
    public const float CoverHeightM = 0.8f;
    /// <summary>... and is drawn out to at least this (m), so a far shooter never sees a player in the open where his cover stands (600 m: past the range most fights are taken at).</summary>
    public const float CoverM = 600f;
    /// <summary>Size (m) from which an object is a landmark (towers, poles, light poles, wreck stacks): never faded out.</summary>
    public const float LandmarkSizeM = 8f;
    /// <summary>The fade zone at the end of a range, as a share of the range (dithered, no hard pop).</summary>
    public const float FadeShare = 0.1f;
    /// <summary>An object whose largest dimension is under this (m) casts no shadow (grass tufts, bags, cans, dishes): a few pixels of shadow for a shadow-pass draw each.</summary>
    public const float NoShadowSizeM = 1f;
    /// <summary>Detail patches (gravel, moss, dirt, leaf litter on the ground) fade out beyond this (m) from the camera; the terrain's own colour is underneath.</summary>
    public const float DetailPatchM = 300f;

    /// <summary>The size an object's range grows with (m): the largest of its width, its depth and twice its height (tall things are seen, and hide a player, from further).</summary>
    public static float ObjectSize(float width, float height, float depth) => MathF.Max(MathF.Max(width, depth), 2f * height);

    /// <summary>The distance (m) at which a placed object of this size (metres, as placed) fades out; 0 = never (a landmark).</summary>
    public static float ObjectRangeM(float width, float height, float depth, bool solid)
    {
        var size = ObjectSize(width, height, depth);
        if (size >= LandmarkSizeM) return 0f;
        var range = MathF.Max(ObjectMinM, ObjectBaseM + ObjectPerSizeM * size);
        return solid && height >= CoverHeightM ? MathF.Max(range, CoverM) : range;
    }

    /// <summary>Whether a placed object of this size (metres, as placed) casts a shadow.</summary>
    public static bool ObjectCastsShadow(float width, float height, float depth) => MathF.Max(width, MathF.Max(height, depth)) >= NoShadowSizeM;

    /// <summary>
    /// The range to give a node that covers an area (<paramref name="sizeX"/> x <paramref name="sizeZ"/> m) so nothing of it fades nearer than
    /// <paramref name="rangeM"/>: the engine measures to the node's centre, so half its diagonal is added.
    /// </summary>
    public static float AreaRangeM(float rangeM, float sizeX, float sizeZ) => rangeM + 0.5f * MathF.Sqrt(sizeX * sizeX + sizeZ * sizeZ);
}
