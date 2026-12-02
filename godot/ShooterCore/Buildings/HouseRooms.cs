using System.Numerics;
using Drycastle.ShooterCore.Data;

namespace Drycastle.ShooterCore.Buildings;

/// <summary>Where a thing can stand inside a hollow house (interiors.json): the middle of its roomiest room, on the floor, in Godot axes. Pure and Godot-free.</summary>
public static class HouseRooms
{
    /// <summary>A spot is at least this far (m) from every wall of its room.</summary>
    public const float ClearM = 0.7f;
    const float StepM = 0.25f;

    /// <summary>One spot per house that has a door and a room (not a hall) roomy enough; none for an empty text.</summary>
    public static IReadOnlyList<Vector3> Spots(string? json)
    {
        if (string.IsNullOrEmpty(json)) return Array.Empty<Vector3>();
        var spots = new List<Vector3>();
        foreach (var house in DataFile.Parse<InteriorsFile>(json, "interiors.json").Houses)
        {
            if (house.Doors.Count == 0) continue;
            (Vector2 At, float Clear) best = (default, ClearM);
            foreach (var room in house.Rooms)
                if (room.Kind == "room" && room.Polygon.Length >= 3 && room.Polygon.All(p => p.Length == 2) && Middle(room.Polygon.Select(p => new Vector2(p[0], p[1])).ToArray()) is var m && m.Clear >= best.Clear)
                    best = m;
            if (best.At != default) spots.Add(new Vector3(best.At.X, house.FloorZ, -best.At.Y));
        }
        return spots;
    }

    /// <summary>Like <see cref="Spots"/>, but a broken file is reported to <paramref name="onError"/> and counts as no spots.</summary>
    public static IReadOnlyList<Vector3> SpotsOrNone(string? json, Action<string> onError)
    {
        try { return Spots(json); }
        catch (DataFileException e) { onError(e.Message); return Array.Empty<Vector3>(); }
    }

    /// <summary>The point of a grid over the outline farthest from its walls.</summary>
    static (Vector2 At, float Clear) Middle(Vector2[] ring)
    {
        Vector2 lo = ring.Aggregate(Vector2.Min), hi = ring.Aggregate(Vector2.Max);
        (Vector2 At, float Clear) best = default;
        for (var x = lo.X; x <= hi.X; x += StepM)
            for (var y = lo.Y; y <= hi.Y; y += StepM)
            {
                var p = new Vector2(x, y);
                var inside = false;
                var clear = float.MaxValue;
                for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
                {
                    Vector2 a = ring[i], b = ring[j], d = b - a;
                    if (a.Y > y != b.Y > y && x < d.X * (y - a.Y) / d.Y + a.X) inside = !inside;
                    var t = d.LengthSquared() > 0 ? Math.Clamp(Vector2.Dot(p - a, d) / d.LengthSquared(), 0f, 1f) : 0f;
                    clear = MathF.Min(clear, Vector2.Distance(p, a + d * t));
                }
                if (inside && clear > best.Clear) best = (p, clear);
            }
        return best;
    }
}
