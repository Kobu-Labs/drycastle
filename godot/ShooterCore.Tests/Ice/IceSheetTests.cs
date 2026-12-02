using System.Diagnostics;
using System.Numerics;
using Drycastle.ShooterCore.Buildings.Destruction;
using Drycastle.ShooterCore.Ice;
using Drycastle.ShooterCore.Movement;
using Drycastle.ShooterCore.Tests.Buildings.Destruction;
using Drycastle.ShooterCore.Waters;
using Xunit;
using Xunit.Abstractions;

namespace Drycastle.ShooterCore.Tests.Ice;

public class IceSheetTests(ITestOutputHelper output)
{
    static readonly DestructionConfig Cfg = DestructionConfig.Default;

    [Fact]
    public void Build_is_deterministic()
    {
        var a = IceSheet.Build(IceWorlds.Lake());
        var b = IceSheet.Build(IceWorlds.Lake());
        Assert.Equal(a.Tiles.Count, b.Tiles.Count);
        Assert.Equal(a.CellCount, b.CellCount);
        for (var i = 0; i < a.Tiles.Count; i++)
        {
            Assert.Equal(a.Tiles[i].Grid.Id, b.Tiles[i].Grid.Id);
            Assert.Equal(a.Tiles[i].Grid.Origin, b.Tiles[i].Grid.Origin);
            Assert.True(a.Tiles[i].Grid.Cells.Span.SequenceEqual(b.Tiles[i].Grid.Cells.Span));
        }
        Assert.Equal(a.Hash(), b.Hash());
    }

    [Fact]
    public void Tiles_are_64_m_grids_with_the_slab_across_the_waterline_and_the_wire_indexes()
    {
        var w = IceWorlds.Lake();
        var sheet = IceSheet.Build(w, firstIndex: 700);
        Assert.NotEmpty(sheet.Tiles);
        for (var k = 0; k < sheet.Tiles.Count; k++)
        {
            var t = sheet.Tiles[k];
            var g = t.Grid;
            Assert.Equal((256, 256, 1), (g.Nx, g.Ny, g.Nz));
            Assert.Equal(0.25f, g.Cell);
            Assert.Equal(0f, g.Yaw);
            Assert.Equal(700 + k, g.Index);
            Assert.Equal(t.Tx * 64f, g.Origin.X);
            Assert.Equal(t.Ty * 64f, g.Origin.Y);
            Assert.Equal(t.Body.SurfaceY - 0.15f, g.Origin.Z);
            Assert.Equal(t.Body.SurfaceY + 0.10f, g.Origin.Z + g.Cell, 4);
            Assert.True(g.Floats);
            Assert.All(Enumerable.Range(0, g.Count).Where(g.Original), i => Assert.Equal(CellMaterial.Ice, g.Material(i)));
        }
        // the lake spans x 40..140 (tile columns 0..2) and y 10..110 (rows 0..1): six tiles; the pond adds its own where the lake does not cover it
        Assert.Contains(sheet.Tiles, t => t.Body.Id == "L-1" && t.Tx == 0 && t.Ty == 0);
        Assert.Contains(sheet.Tiles, t => t.Body.Id == "L-1" && t.Tx == 2 && t.Ty == 1);
        Assert.Equal(sheet.Tiles.OrderBy(t => t.BodyIndex).ThenBy(t => t.Ty).ThenBy(t => t.Tx).Select(t => t.Position), sheet.Tiles.Select(t => t.Position));
    }

    /// <summary>A cell exists exactly where the body's depth grid says 25 cm, inside its outline, and no preferred body covers the point.</summary>
    [Fact]
    public void A_cell_exists_exactly_where_the_water_is_deep_enough()
    {
        var w = IceWorlds.Lake();
        var sheet = IceSheet.Build(w);
        foreach (var body in w.Bodies)
        {
            int g0x = (int)MathF.Floor(body.MinX / 0.25f) - 2, g1x = (int)MathF.Ceiling(body.MaxX / 0.25f) + 2;
            int g0y = (int)MathF.Floor(-body.MaxZ / 0.25f) - 2, g1y = (int)MathF.Ceiling(-body.MinZ / 0.25f) + 2;
            var cells = 0;
            for (var gy = g0y; gy < g1y; gy++)
                for (var gx = g0x; gx < g1x; gx++)
                {
                    var (x, z) = IceWorlds.Centre(gx, gy);
                    var want = ReferenceEquals(w.BodyAt(x, z), body) && body.DepthAt(x, z) >= 0.25f;
                    Assert.Equal(want, sheet.Intact(body, x, z));
                    if (want) cells++;
                }
            Assert.Equal(sheet.Tiles.Where(t => t.Body == body).Sum(t => IceWorlds.Count(t.Grid)), cells);
        }
        Assert.True(sheet.CellCount > 100_000);
        // the pond's overlap with the lake belongs to the lake: no pond cell inside the lake's outline
        var pond = w.Bodies[1];
        var (px, pz) = (120f, -70f);
        Assert.Same(w.Bodies[0], w.BodyAt(px, pz));
        Assert.False(sheet.Intact(pond, px, pz));
        Assert.True(sheet.Intact(w.Bodies[0], px, pz));
    }

    [Fact]
    public void No_cell_where_the_water_is_shallower_than_25_cm()
    {
        var w = IceWorlds.Lake();
        var sheet = IceSheet.Build(w);
        foreach (var t in sheet.Tiles)
            for (var i = 0; i < t.Grid.Count; i++)
            {
                if (!t.Cells.Solid(i)) continue;
                var (x, y, _) = t.Grid.Coords(i);
                var (cx, cz) = IceWorlds.Centre(t.Tx * 256 + x, t.Ty * 256 + y);
                Assert.True(t.Body.DepthAt(cx, cz) >= 0.25f, $"{t.Grid.Id} cell {x},{y}");
                Assert.True(t.Body.Contains(cx, cz));
            }
    }

    [Fact]
    public void A_body_that_is_too_shallow_has_no_ice()
    {
        var shallow = Water.Parse("""{ "version": 1, "bodies": [ { "id": "S", "polygon": { "type": "Polygon", "coordinates": [[[0,0],[40,0],[40,40],[0,40],[0,0]]] }, "surface_y": 5.0, "bed_y": 4.9 } ] }""");
        Assert.Empty(IceSheet.Build(shallow).Tiles);
        Assert.Empty(IceSheet.Build(Water.Empty).Tiles);
        Assert.Empty(IceSheet.None.Tiles);
    }

    [Fact]
    public void A_flat_body_is_exactly_its_rectangle_of_cells()
    {
        var sheet = IceSheet.Build(IceWorlds.Flat(10, 10, 110, 74));      // 100 x 64 m: crosses the tile column border at x = 64
        Assert.Equal(400 * 256, sheet.CellCount);
        Assert.Equal(2 * 1 + 2, sheet.Tiles.Count);                        // columns 0 and 1, rows 0 (y 10..64) and 1 (y 64..74)
    }

    [Fact]
    public void The_slab_has_no_horizontal_face_within_2_cm_of_the_water()
    {
        var w = IceWorlds.Lake();
        var sheet = IceSheet.Build(w);
        var quads = new List<Quad>();
        foreach (var t in sheet.Tiles)
        {
            quads.Clear();
            IceMesher.Surface(sheet, t, quads);
            Assert.NotEmpty(quads);
            foreach (var q in quads.Where(q => MathF.Abs(q.Normal.Z) == 1))
            {
                var h = t.Grid.Origin.Z + q.Corner.Z * 0.25f;
                Assert.True(MathF.Abs(h - t.Body.SurfaceY) >= 0.02f, $"{t.Grid.Id} face at {h}, water {t.Body.SurfaceY}");
            }
        }
    }

    /// <summary>The faces are exactly the open sides: nothing between two solid cells (tile borders included), nothing missing.</summary>
    [Fact]
    public void Faces_are_exactly_the_open_sides_and_never_cross_a_tile_border_between_solid_cells()
    {
        var sheet = IceSheet.Build(IceWorlds.Lake());
        // a hole across a tile border (x = 64 m) makes faces on both sides of it
        var carve = new List<IceTile>();
        sheet.TilesNear(64f, -30f, 2f, carve);
        Assert.True(carve.Count >= 2);
        foreach (var t in carve)
        {
            var op = CarveOp.From(t.Grid, new Vector3(64f, 30f, t.Body.SurfaceY), 1.5f);
            if (op is { } o) Assert.NotEmpty(t.Cells.Apply(o, Cfg).Carved);
        }
        foreach (var t in sheet.Tiles) CheckFaces(sheet, t);
    }

    static void CheckFaces(IceSheet sheet, IceTile t)
    {
        const int n = IceConsts.TileCells;
        var quads = new List<Quad>();
        IceMesher.Surface(sheet, t, quads);
        double area = 0;
        foreach (var q in quads)
        {
            area += Vector3.Cross(q.U, q.V).Length();
            if (q.Normal.X != 0 || q.Normal.Y != 0)
            {
                // the cell behind the face is solid, the cell in front is not (also across a border)
                var nx = (int)q.Normal.X; var ny = (int)q.Normal.Y;
                int w = (int)MathF.Round(MathF.Abs(q.U.X + q.V.X) + MathF.Abs(q.U.Y + q.V.Y));
                for (var k = 0; k < w; k++)
                {
                    int bx = (int)q.Corner.X - (nx > 0 ? 1 : 0) * (nx != 0 ? 1 : 0) + (ny != 0 ? k : 0), by = (int)q.Corner.Y - (ny > 0 ? 1 : 0) * (ny != 0 ? 1 : 0) + (nx != 0 ? k : 0);
                    Assert.True(IceWorlds.Solid(sheet, t, bx, by), $"{t.Grid.Id}: face {q.Normal} has no solid cell behind it at {bx},{by}");
                    Assert.False(IceWorlds.Solid(sheet, t, bx + nx, by + ny), $"{t.Grid.Id}: face {q.Normal} between two solid cells at {bx},{by}");
                }
            }
        }
        double expected = 0;
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
            {
                if (!t.Cells.Solid(x + n * y)) continue;
                expected += 2;
                foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                    if (!IceWorlds.Solid(sheet, t, x + dx, y + dy)) expected++;
            }
        Assert.Equal(expected, area);
    }

    [Fact]
    public void Meshing_by_regions_adds_up_to_the_whole_tile()
    {
        var sheet = IceSheet.Build(IceWorlds.Lake());
        var t = sheet.Tiles.First(t => t.Tx == 1 && t.Ty == 0);
        t.Cells.Apply(CarveOp.From(t.Grid, new Vector3(100f, 30f, t.Body.SurfaceY), 3f)!.Value, Cfg);
        var whole = new List<Quad>(); IceMesher.Surface(sheet, t, whole);
        var parts = new List<Quad>();
        foreach (var (x0, y0, x1, y1) in new[] { (0, 0, 128, 256), (128, 0, 256, 100), (128, 100, 256, 256) })
            IceMesher.Surface(sheet, t, new CellBox(x0, y0, 0, x1, y1, 1), parts);
        Assert.Equal(whole.Sum(q => Vector3.Cross(q.U, q.V).Length()), parts.Sum(q => Vector3.Cross(q.U, q.V).Length()));
    }

    [Fact]
    public void Boxes_cover_exactly_the_live_cells()
    {
        var sheet = IceSheet.Build(IceWorlds.Lake());
        var t = sheet.Tiles.First(t => t.Tx == 1 && t.Ty == 0);
        var boxes = new List<(Vector3 Min, Vector3 Max)>();
        IceMesher.Boxes(t, boxes);
        Assert.Equal(IceWorlds.Count(t.Grid), boxes.Sum(b => (int)((b.Max.X - b.Min.X) * (b.Max.Y - b.Min.Y) * (b.Max.Z - b.Min.Z))));
        output.WriteLine($"{boxes.Count} boxes for {IceWorlds.Count(t.Grid)} cells");
    }

    [Fact]
    public void A_carve_removes_cells_with_no_support_pass()
    {
        var sheet = IceSheet.Build(IceWorlds.Lake());
        var t = sheet.Tiles.First(t => t.Tx == 1 && t.Ty == 0);
        var before = t.Cells.Hash();
        var op = CarveOp.From(t.Grid, new Vector3(90f, 30f, t.Body.SurfaceY), 1.5f)!.Value;
        var r = t.Cells.Apply(op, Cfg);
        // resist 0.8: a 1.5 m blast cuts a 1.9 m radius hole
        var sphereCells = (int)(Math.PI * 1.875 * 1.875 / 0.0625);
        Assert.InRange(r.Carved.Length, sphereCells * 8 / 10, sphereCells * 12 / 10);
        Assert.Empty(r.Crumbled);
        Assert.Empty(r.Fallen);
        Assert.NotEqual(before, r.Hash);
        Assert.True(t.Cells.Damaged);
        // carving the hole again carves nothing more
        Assert.Empty(t.Cells.Apply(op, Cfg).Carved);
        // and the hole is only the carved cells: every other cell of the tile is whole
        Assert.Equal(r.Carved.Length, IceWorlds.Count(t.Grid) - Enumerable.Range(0, t.Grid.Count).Count(t.Cells.Solid));
    }

    [Fact]
    public void Sample_reads_intact_ice_as_dry_ground_and_a_hole_as_water()
    {
        var w = IceWorlds.Lake();
        var sheet = IceSheet.Build(w);
        var lake = w.Bodies[0];
        const float x = 90f, z = -30f;
        var top = IceSheet.TopY(lake);
        Assert.Equal(10.10f, top, 4);
        MoveState At(float y, IceSheet? ice) { var s = new MoveState { Position = new Vector3(x, y, z) }; w.Sample(ref s, ice); return s; }

        // feet in the slab: water without ice, dry on it
        var wet = At(9.95f, null);
        Assert.True(wet.WaterDepth > 1f);
        Assert.Equal(10.0f, wet.WaterSurfaceY);
        var dry = At(9.95f, sheet);
        Assert.Equal(0f, dry.WaterDepth);
        Assert.True(float.IsNaN(dry.WaterSurfaceY));
        Assert.Equal(float.MaxValue, dry.ShoreDistance);
        // under the slab (a swimmer the freeze has grown over): ground too, and the top of the slab is how far up they are set
        var under = At(9.7f, sheet);
        Assert.Equal(0f, under.WaterDepth);
        Assert.Equal(top - 9.7f, under.IceLift, 3);
        Assert.Equal(top - 8.7f, At(8.7f, sheet).IceLift, 3);
        Assert.Equal(0f, At(10.1f, sheet).IceLift);       // already on it: nothing to lift
        Assert.Equal(0f, At(9.7f, null).IceLift);         // no sheet, no ice
        // above the surface: dry, as without ice
        Assert.Equal(0f, At(10.1f, sheet).WaterDepth);
        Assert.Equal(0f, At(10.1f, null).WaterDepth);
        // the plain overload is the null-ice one
        var s1 = new MoveState { Position = new Vector3(x, 9.95f, z) }; w.Sample(ref s1);
        Assert.Equal(wet.WaterDepth, s1.WaterDepth);

        // a hole: water again
        var tile = sheet.Tiles.First(t => t.Body == lake && t.Tx == 1 && t.Ty == 0);
        tile.Cells.Apply(CarveOp.From(tile.Grid, new Vector3(x, -z, lake.SurfaceY), 1.5f)!.Value, Cfg);
        Assert.False(sheet.Intact(lake, x, z));
        Assert.True(At(9.95f, sheet).WaterDepth > 1f);
        // a point outside every body is untouched by the sheet
        var land = new MoveState { Position = new Vector3(300, 9.95f, -30) }; w.Sample(ref land, sheet);
        Assert.Equal(0f, land.WaterDepth);
    }

    [Fact]
    public void Ice_resist_is_in_the_config_and_an_old_file_without_it_still_loads()
    {
        Assert.Equal(13, Cfg.Resist(CellMaterial.Ice));      // 0.8 in 1/16 units
        Assert.Equal(0, Cfg.Weight(CellMaterial.Ice));
        Assert.Equal(90f, Cfg.Ice.FreezeMaxS);
        var old = DestructionConfig.Parse("""{ "version": 1, "materials": { "foundation": {"resist":0}, "floor": {}, "wall": {}, "partition": {}, "ceiling": {}, "roof": {}, "brick": {}, "stone": {}, "concrete": {} } }""");
        Assert.Equal(13, old.Resist(CellMaterial.Ice));
        var shipped = DestructionConfig.Load(Path.Combine(AppContext.BaseDirectory, "data", "house_destruction.json"));
        Assert.Equal(Cfg.Resist(CellMaterial.Ice), shipped.Resist(CellMaterial.Ice));
        Assert.Equal(Cfg.Ice, shipped.Ice);
        Assert.Throws<Drycastle.ShooterCore.Data.DataFileException>(() => DestructionConfig.Parse("""{ "version": 1, "ice": { "thaw_step_s": 0 } }"""));
    }

    // ---- the village's real water (skipped when the map is not built here) ----

    [Fact]
    public void The_real_map_builds_fast_and_keeps_the_rules()
    {
        if (!File.Exists(IceWorlds.RealWater)) return;
        var water = Water.Parse(File.ReadAllText(IceWorlds.RealWater));
        var sw = Stopwatch.StartNew();
        var sheet = IceSheet.Build(water, 1500);
        var buildMs = sw.Elapsed.TotalMilliseconds;
        output.WriteLine($"build: {sheet.Tiles.Count} tiles, {sheet.CellCount} cells ({sheet.CellCount * 0.0625:F0} m2) in {buildMs:F0} ms");
        Assert.True(sheet.Tiles.Count >= 35);
        Assert.True(sheet.Tiles.Select(t => t.Grid.Index).Distinct().Count() == sheet.Tiles.Count);

        // every body has ice, Morava (the biggest) and the Frostbite lake included, but a body another one covers entirely (BodyAt reads the higher surface there: A-0006 under GP-0023)
        foreach (var body in water.Bodies)
            output.WriteLine($"{body.Id}: {sheet.Tiles.Count(t => t.Body == body)} tiles, {sheet.Tiles.Where(t => t.Body == body).Sum(t => IceWorlds.Count(t.Grid))} cells");
        foreach (var id in new[] { "A-0005", "A-0007", "A-0004" }) Assert.Contains(sheet.Tiles, t => t.Body.Id == id);

        // depth, outline and body on a sample of cells; every cell for the depth
        var nth = 0;
        foreach (var t in sheet.Tiles)
            for (var i = 0; i < t.Grid.Count; i++)
            {
                if (!t.Cells.Solid(i)) continue;
                var (x, y, _) = t.Grid.Coords(i);
                var (cx, cz) = IceWorlds.Centre(t.Tx * 256 + x, t.Ty * 256 + y);
                Assert.True(t.Body.DepthAt(cx, cz) >= 0.25f);
                if (++nth % 977 == 0)
                {
                    Assert.True(t.Body.Contains(cx, cz));
                    Assert.Same(t.Body, water.BodyAt(cx, cz));
                }
            }

        // faces: no horizontal one near the waterline, and the open sides exactly, on a spread of tiles (all of them is the same work, minutes in Debug)
        foreach (var t in sheet.Tiles.Where((_, k) => k % 4 == 0)) CheckFaces(sheet, t);
        var quads = new List<Quad>();
        sw.Restart();
        foreach (var t in sheet.Tiles)
        {
            quads.Clear();
            IceMesher.Surface(sheet, t, quads);
            foreach (var q in quads.Where(q => MathF.Abs(q.Normal.Z) == 1))
                Assert.True(MathF.Abs(t.Grid.Origin.Z + q.Corner.Z * 0.25f - t.Body.SurfaceY) >= 0.02f);
        }
        output.WriteLine($"mesh of all tiles: {sw.Elapsed.TotalMilliseconds:F0} ms");
        Assert.True(buildMs < Budget.Ms(1500), $"build {buildMs:F0} ms");
    }

    [Fact]
    public void A_carve_on_real_ice_is_cheap()
    {
        if (!File.Exists(IceWorlds.RealWater)) return;
        var sheet = IceSheet.Build(Water.Parse(File.ReadAllText(IceWorlds.RealWater)));
        var biggest = sheet.Tiles.OrderByDescending(t => IceWorlds.Count(t.Grid)).First();
        var rnd = new Random(7);
        var ops = Enumerable.Range(0, 200).Select(_ => CarveOp.From(biggest.Grid, new Vector3(biggest.Grid.Origin.X + (float)rnd.NextDouble() * 64, biggest.Grid.Origin.Y + (float)rnd.NextDouble() * 64, biggest.Body.SurfaceY), 14f)!.Value).ToArray();
        var sw = Stopwatch.StartNew();
        var carved = 0;
        foreach (var op in ops) carved += biggest.Cells.Apply(op, Cfg).Carved.Length;
        var per = sw.Elapsed.TotalMilliseconds / ops.Length;
        output.WriteLine($"{ops.Length} MOAB-size (14 m) carves on a tile: {per:F3} ms each, {carved} cells");
        Assert.True(per < Budget.Ms(2));
    }
}
