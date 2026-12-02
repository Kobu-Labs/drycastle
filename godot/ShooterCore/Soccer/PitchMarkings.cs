using System.Numerics;

namespace Drycastle.ShooterCore.Soccer;

/// <summary>A painted line in the pitch's local frame (x along the length, y across, centre spot at 0); <see cref="Closed"/>: the last point joins the first.</summary>
public readonly record struct PitchLine(Vector2[] Points, bool Closed);

/// <summary>
/// The markings of a <see cref="Pitch"/> as pure geometry (the map loader only builds meshes from it): the white lines and spots of a field, scaled down from the
/// 105 x 68 m rules for a small pitch, and the strip a line is painted as.
/// </summary>
public static class PitchMarkings
{
    public const float LineWidth = 0.12f, SpotRadius = 0.2f, PostSize = 0.12f, NetDepth = 1.8f;
    /// <summary>The longest piece a line is cut into, so a painted strip can follow the ground.</summary>
    public const float MaxStep = 2f;

    public static float PenaltyDepth(Pitch p) => MathF.Min(16.5f, 0.2f * p.Length);
    public static float PenaltyWidth(Pitch p) => MathF.Min(40.32f, 0.7f * p.Width);
    public static float GoalAreaDepth(Pitch p) => MathF.Min(5.5f, 0.07f * p.Length);
    public static float GoalAreaWidth(Pitch p) => MathF.Min(18.32f, 0.4f * p.Width);
    public static float CircleRadius(Pitch p) => MathF.Min(9.15f, 0.2f * p.Width);
    /// <summary>How far the penalty spot is from its goal line.</summary>
    public static float PenaltySpotDistance(Pitch p) => MathF.Min(11f, 0.65f * PenaltyDepth(p));

    /// <summary>The centre spot and the two penalty spots (the +x end first).</summary>
    public static Vector2[] Spots(Pitch p)
    {
        var x = p.HalfLength - PenaltySpotDistance(p);
        return new[] { Vector2.Zero, new Vector2(x, 0), new Vector2(-x, 0) };
    }

    /// <summary>The lines: the outline, the halfway line, the centre circle, the penalty and goal areas of both ends. Every piece is at most <see cref="MaxStep"/> long.</summary>
    public static IReadOnlyList<PitchLine> Lines(Pitch p, int circleSegments = 48)
    {
        float hl = p.HalfLength, hw = p.HalfWidth;
        var lines = new List<PitchLine>
        {
            Dense(new PitchLine(new[] { new Vector2(-hl, -hw), new Vector2(hl, -hw), new Vector2(hl, hw), new Vector2(-hl, hw) }, true)),
            Dense(new PitchLine(new[] { new Vector2(0, -hw), new Vector2(0, hw) }, false)),
        };
        var r = CircleRadius(p);
        var circle = new Vector2[circleSegments];
        for (var i = 0; i < circleSegments; i++) { var a = MathF.Tau * i / circleSegments; circle[i] = new Vector2(r * MathF.Cos(a), r * MathF.Sin(a)); }
        lines.Add(new PitchLine(circle, true));
        foreach (var side in new[] { 1, -1 })
        {
            foreach (var (depth, width) in new[] { (PenaltyDepth(p), PenaltyWidth(p)), (GoalAreaDepth(p), GoalAreaWidth(p)) })
            {
                var x = side * (hl - depth);
                lines.Add(Dense(new PitchLine(new[] { new Vector2(side * hl, -width / 2), new Vector2(x, -width / 2), new Vector2(x, width / 2), new Vector2(side * hl, width / 2) }, false)));
            }
        }
        return lines;
    }

    /// <summary>The line with extra points so no piece is longer than <see cref="MaxStep"/> (a closed line keeps its closing piece).</summary>
    public static PitchLine Dense(PitchLine line)
    {
        var pts = line.Points;
        var res = new List<Vector2>();
        var pieces = line.Closed ? pts.Length : pts.Length - 1;
        for (var i = 0; i < pieces; i++)
        {
            Vector2 a = pts[i], b = pts[(i + 1) % pts.Length];
            var n = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(a, b) / MaxStep));
            for (var k = 0; k < n; k++) res.Add(Vector2.Lerp(a, b, (float)k / n));
        }
        if (!line.Closed) res.Add(pts[^1]);
        return new PitchLine(res.ToArray(), line.Closed);
    }

    /// <summary>
    /// The two edges of the line painted <c>2 * halfWidth</c> wide, as (left, right) point pairs along it, mitred at the corners; a closed line repeats its first pair at the end.
    /// Left is the line's direction turned a quarter counter-clockwise (local frame).
    /// </summary>
    public static (Vector2 Left, Vector2 Right)[] Strip(PitchLine line, float halfWidth)
    {
        var p = line.Points;
        var n = p.Length;
        var res = new (Vector2, Vector2)[line.Closed ? n + 1 : n];
        Vector2 Normal(int a, int b) { var d = Vector2.Normalize(p[b] - p[a]); return new Vector2(-d.Y, d.X); }
        for (var i = 0; i < res.Length; i++)
        {
            var v = i % n;
            bool hasPrev = line.Closed || v > 0, hasNext = line.Closed || v < n - 1;
            var nPrev = hasPrev ? Normal((v + n - 1) % n, v) : Vector2.Zero;
            var nNext = hasNext ? Normal(v, (v + 1) % n) : Vector2.Zero;
            var m = hasPrev && hasNext ? Vector2.Normalize(nPrev + nNext) : (hasPrev ? nPrev : nNext);
            var cos = Math.Max(Vector2.Dot(m, hasNext ? nNext : nPrev), 0.25f);
            res[i] = (p[v] + m * (halfWidth / cos), p[v] - m * (halfWidth / cos));
        }
        return res;
    }
}
