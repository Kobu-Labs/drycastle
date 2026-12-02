using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;
using Drycastle.ShooterCore.Buildings.Destruction;
using Drycastle.ShooterCore.Ice;
using Drycastle.ShooterCore.Waters;

namespace Drycastle.ShooterCore.Tests.Ice;

/// <summary>Small synthetic water.json worlds and the real village's, for the ice tests.</summary>
static class IceWorlds
{
    public const string RealWater = "/home/jjakubec/coding/drycastle/out/village/map/water.json";

    /// <summary>A rectangle body (local x east, y north) with a version 2 depth grid of 2 m cells: depth = 60 cm per metre from the nearest edge, at most 1.2 m, minus <paramref name="wall"/> (a shallow strip).</summary>
    public static string Rect(string id, double x0, double y0, double x1, double y1, double surface, Func<double, double, int>? wall = null)
    {
        double ox = x0 - 4, oy = y0 - 4;
        int cols = (int)Math.Ceiling((x1 - x0 + 8) / 2), rows = (int)Math.Ceiling((y1 - y0 + 8) / 2);
        var bytes = new byte[cols * rows * 2];
        for (var j = 0; j < rows; j++)
            for (var i = 0; i < cols; i++)
            {
                double cx = ox + (i + 0.5) * 2, cy = oy + (j + 0.5) * 2;
                var edge = Math.Min(Math.Min(cx - x0, x1 - cx), Math.Min(cy - y0, y1 - cy));
                var cm = edge <= 0 ? 0 : (int)Math.Min(120, edge * 60);
                if (wall is not null && cm > 0) cm = Math.Min(cm, wall(cx, cy));
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2 * (j * cols + i)), (ushort)cm);
            }
        var f = CultureInfo.InvariantCulture;
        return string.Create(f, $$"""
        { "id": "{{id}}", "polygon": { "type": "Polygon", "coordinates": [[[{{x0}},{{y0}}],[{{x1}},{{y0}}],[{{x1}},{{y1}}],[{{x0}},{{y1}}],[{{x0}},{{y0}}]]] },
          "surface_y": {{surface}}, "bed_y": {{surface - 1.2}},
          "depth": { "origin": [{{ox}}, {{oy}}], "cell_m": 2.0, "cols": {{cols}}, "rows": {{rows}}, "cm": "{{Convert.ToBase64String(bytes)}}" } }
        """);
    }

    public static Water Parse(params string[] bodies) => Water.Parse("{ \"version\": 2, \"bodies\": [" + string.Join(",", bodies) + "] }");

    /// <summary>A lake over three tile columns and two rows, and a lower pond overlapping its east end (the lake's ice wins there).</summary>
    public static Water Lake() => Parse(Rect("L-1", 40, 10, 140, 110, 10.0), Rect("P-2", 100, 50, 160, 90, 9.0));

    /// <summary>One flat-bed rectangle (version 1, 1 m deep): the ice is exactly its rectangle of cells.</summary>
    public static Water Flat(double x0, double y0, double x1, double y1) => Water.Parse(string.Create(CultureInfo.InvariantCulture,
        $$"""{ "version": 1, "bodies": [ { "id": "F-1", "polygon": { "type": "Polygon", "coordinates": [[[{{x0}},{{y0}}],[{{x1}},{{y0}}],[{{x1}},{{y1}}],[{{x0}},{{y1}}],[{{x0}},{{y0}}]]] }, "surface_y": 5.0, "bed_y": 4.0 } ] }"""));

    /// <summary>Godot ground point of the centre of lattice cell (gx, gy) (map local, y north).</summary>
    public static (float X, float Z) Centre(int gx, int gy) => ((gx + 0.5f) * IceConsts.CellM, -(gy + 0.5f) * IceConsts.CellM);

    public static int Count(HouseGrid g) { var n = 0; foreach (var c in g.Cells.Span) if (c != 0) n++; return n; }

    public static bool Solid(IceSheet sheet, IceTile t, int x, int y)
    {
        const int n = IceConsts.TileCells;
        if ((uint)x < n && (uint)y < n) return t.Cells.Solid(x + n * y);
        int dx = x < 0 ? -1 : x >= n ? 1 : 0, dy = y < 0 ? -1 : y >= n ? 1 : 0;
        return sheet.Neighbour(t, dx, dy) is { } o && o.Cells.Solid((x - dx * n) + n * (y - dy * n));
    }
}
