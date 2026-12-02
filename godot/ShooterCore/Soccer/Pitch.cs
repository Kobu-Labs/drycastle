using System.Numerics;

namespace Drycastle.ShooterCore.Soccer;

/// <summary>The two sides of a match. Home attacks the +x goal (the pitch's east end at yaw 0), Away the -x one.</summary>
public enum SoccerTeam : byte { Home = 0, Away = 1 }

public static class SoccerTeams
{
    /// <summary>The way a team attacks along the pitch's x: +1 Home, -1 Away.</summary>
    public static float Attack(SoccerTeam t) => t == SoccerTeam.Home ? 1f : -1f;
    public static SoccerTeam Other(SoccerTeam t) => t == SoccerTeam.Home ? SoccerTeam.Away : SoccerTeam.Home;
    /// <summary>The team that defends the goal at the end <paramref name="side"/> (+1 or -1) of the pitch.</summary>
    public static SoccerTeam Defending(int side) => side > 0 ? SoccerTeam.Away : SoccerTeam.Home;
}

/// <summary>
/// The soccer field (GLOSSARY "Pitch"): a rectangle on flat ground with a goal at each end. The match plays in the pitch's own flat frame: x along the length (the goals at
/// x = ±<see cref="HalfLength"/>), y across, the centre spot at 0. <see cref="Yaw"/> is the direction of +x in map terms (radians counter-clockwise from east), so the
/// world (Godot: x east, y up, z south) is reached by <see cref="ToWorld"/>.
/// </summary>
public sealed class Pitch
{
    readonly Vector2 _ax, _ay; // the world (x, z) of the local +x and +y

    public Pitch(Vector3 centre, float yaw, float length, float width, float goalWidth, float goalHeight)
    {
        if (!(length > 0) || !(width > 0) || !(goalWidth > 0) || goalWidth > width || !(goalHeight > 0)) throw new ArgumentException("pitch: length, width, goal width and height are positive, the goal no wider than the pitch");
        Centre = centre; Yaw = yaw; Length = length; Width = width; GoalWidth = goalWidth; GoalHeight = goalHeight;
        _ax = new Vector2(MathF.Cos(yaw), -MathF.Sin(yaw));
        _ay = new Vector2(-MathF.Sin(yaw), -MathF.Cos(yaw));
    }

    public Vector3 Centre { get; }
    public float Yaw { get; }
    public float Length { get; }
    public float Width { get; }
    public float GoalWidth { get; }
    public float GoalHeight { get; }
    public float HalfLength => Length / 2;
    public float HalfWidth => Width / 2;

    public Vector2 ToLocal(Vector3 world)
    {
        var d = new Vector2(world.X - Centre.X, world.Z - Centre.Z);
        return new Vector2(Vector2.Dot(d, _ax), Vector2.Dot(d, _ay));
    }

    /// <summary>The world point of a local one, at height <paramref name="y"/>.</summary>
    public Vector3 ToWorld(Vector2 local, float y)
    {
        var d = _ax * local.X + _ay * local.Y;
        return new Vector3(Centre.X + d.X, y, Centre.Z + d.Y);
    }

    /// <summary>A world direction (x, z) of a local one: a push, a velocity.</summary>
    public Vector2 ToWorldDir(Vector2 local) => _ax * local.X + _ay * local.Y;

    public Vector2 ToLocalDir(Vector2 worldXz) => new(Vector2.Dot(worldXz, _ax), Vector2.Dot(worldXz, _ay));

    /// <summary>The Godot yaw (0 faces -Z) of a local facing angle (radians from local +x towards +y).</summary>
    public float WorldYaw(float facing)
    {
        var d = ToWorldDir(new Vector2(MathF.Cos(facing), MathF.Sin(facing)));
        return MathF.Atan2(-d.X, -d.Y);
    }

    public bool Inside(Vector2 p, float margin = 0) => MathF.Abs(p.X) <= HalfLength + margin && MathF.Abs(p.Y) <= HalfWidth + margin;

    /// <summary>How far a point lies outside the rectangle (0 inside).</summary>
    public float DistanceOutside(Vector2 p)
    {
        var dx = MathF.Max(0, MathF.Abs(p.X) - HalfLength);
        var dy = MathF.Max(0, MathF.Abs(p.Y) - HalfWidth);
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>The middle of the goal line at the end <paramref name="side"/> (+1 or -1).</summary>
    public Vector2 GoalCentre(int side) => new(side * HalfLength, 0);

    /// <summary>The goal the team defends.</summary>
    public Vector2 OwnGoal(SoccerTeam t) => GoalCentre(-(int)SoccerTeams.Attack(t));

    /// <summary>
    /// The end (+1 or -1) whose goal the ball went into on the way from <paramref name="a"/> to <paramref name="b"/>: it crossed that goal line between the posts. 0: none.
    /// Height is the caller's (under the bar).
    /// </summary>
    public int GoalCrossed(Vector2 a, Vector2 b)
    {
        foreach (var side in stackalloc[] { 1, -1 })
        {
            var line = side * HalfLength;
            var before = side * a.X <= HalfLength;
            var after = side * b.X > HalfLength;
            if (!before || !after) continue;
            var t = (line - a.X) / (b.X - a.X);
            var y = a.Y + (b.Y - a.Y) * t;
            if (MathF.Abs(y) <= GoalWidth / 2) return side;
        }
        return 0;
    }

    /// <summary>
    /// A ball (centre over &lt;paramref name="p"/&gt;, &lt;paramref name="h"/&gt; over the ground to its bottom, radius &lt;paramref name="r"/&gt;) against the goal frames, posts and crossbar
    /// &lt;see cref="PitchMarkings.PostSize"/&gt; thick as the map draws them (the posts just outside the mouth, the bar on top of it): one it touches pushes it out and
    /// reflects its velocity off the round bar with restitution &lt;paramref name="e"/&gt;. True when it hit.
    /// </summary>
    public bool BounceOffFrame(ref Vector2 p, ref Vector2 v, ref float h, ref float vz, float r, float e)
    {
        const float pr = PitchMarkings.PostSize / 2;
        var reach = r + pr;
        var hit = false;
        foreach (var side in stackalloc[] { 1, -1 })
        {
            var x = side * HalfLength;
            if (MathF.Abs(p.X - x) >= reach) continue;
            if (h < GoalHeight + PitchMarkings.PostSize)
                foreach (var s in stackalloc[] { 1, -1 })
                {
                    var d = p - new Vector2(x, s * (GoalWidth / 2 + pr));
                    var dist = d.Length();
                    if (dist >= reach || dist < 1e-5f) continue;
                    var n = d / dist;
                    p += n * (reach - dist);
                    var vn = Vector2.Dot(v, n);
                    if (vn < 0) v -= (1 + e) * vn * n;
                    hit = true;
                }
            if (MathF.Abs(p.Y) > GoalWidth / 2 + PitchMarkings.PostSize) continue;
            var bar = new Vector2(p.X - x, h + r - (GoalHeight + pr)); // across the bar: (along the pitch, up)
            var bd = bar.Length();
            if (bd >= reach || bd < 1e-5f) continue;
            var bn = bar / bd;
            p.X += bn.X * (reach - bd);
            h = MathF.Max(0, h + bn.Y * (reach - bd));
            var bvn = v.X * bn.X + vz * bn.Y;
            if (bvn < 0) { v.X -= (1 + e) * bvn * bn.X; vz -= (1 + e) * bvn * bn.Y; }
            hit = true;
        }
        return hit;
    }

    /// <summary>The point clamped into the rectangle, <paramref name="inset"/> inside its lines.</summary>
    public Vector2 Clamp(Vector2 p, float inset = 0) =>
        new(Math.Clamp(p.X, -HalfLength + inset, HalfLength - inset), Math.Clamp(p.Y, -HalfWidth + inset, HalfWidth - inset));
}
