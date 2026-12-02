using System.Numerics;
using Drycastle.ShooterCore.Buildings.Destruction;
using Drycastle.ShooterCore.Ice;
using Drycastle.ShooterCore.Net;
using Drycastle.ShooterCore.Waters;
using Xunit;

namespace Drycastle.ShooterCore.Tests.Ice;

/// <summary>The pure parts of the client's ice (docs/ice.md, #513): the mesh data, the waves' calm, where a hit lands on ice, wading over ice, the carve event.</summary>
public class IceClientTests
{
    static readonly DestructionConfig Cfg = DestructionConfig.Default;

    static (Water Water, IceSheet Sheet) Flat()
    {
        var w = IceWorlds.Flat(10, 10, 50, 50);
        var s = IceSheet.Build(w);
        w.Ice.Sheet = s;
        return (w, s);
    }

    [Fact]
    public void A_tiles_mesh_is_indexed_wound_toward_its_normals_and_has_no_face_at_the_water()
    {
        var (w, sheet) = Flat();
        var t = sheet.Tiles[0];
        var quads = new List<Quad>();
        IceMesher.Surface(sheet, t, quads);
        var m = new IceMeshData();
        m.Add(t.Grid, quads);
        Assert.Equal(quads.Count, m.QuadCount);
        Assert.Equal(m.QuadCount * 4, m.Positions.Count);
        Assert.Equal(m.QuadCount * 6, m.Indices.Count);
        Assert.All(m.Indices, i => Assert.InRange(i, 0, m.Positions.Count - 1));
        var surface = w.Bodies[0].SurfaceY;
        for (var i = 0; i < m.Indices.Count; i += 3)
        {
            Vector3 a = m.Positions[m.Indices[i]], b = m.Positions[m.Indices[i + 1]], c = m.Positions[m.Indices[i + 2]];
            var n = m.Normals[m.Indices[i]];
            // Godot's front face is clockwise seen from the front: the cross of the edges points against the normal
            Assert.True(Vector3.Dot(Vector3.Cross(b - a, c - a), n) < 0, "a triangle is wound counter-clockwise from its normal");
            Assert.InRange(n.Length(), 0.999f, 1.001f);
            if (MathF.Abs(n.Y) > 0.99f) Assert.True(MathF.Abs(a.Y - surface) >= 0.02f, $"a horizontal face at {a.Y}, the water at {surface}");
        }
        // the top is at surface + 10 cm, the underside 15 cm below it
        Assert.Contains(m.Positions.Zip(m.Normals), p => p.Second.Y > 0.99f && MathF.Abs(p.First.Y - (surface + IceConsts.AboveM)) < 1e-4f);
        Assert.Contains(m.Positions.Zip(m.Normals), p => p.Second.Y < -0.99f && MathF.Abs(p.First.Y - (surface - IceConsts.BelowM)) < 1e-4f);
    }

    static (IceMeshData Mesh, WaterBody Body, IceTile Tile) PondMesh()
    {
        var w = IceWorlds.Parse(IceWorlds.Rect("R-1", 8, 8, 56, 56, 5.0));   // depth 60 cm a metre from the edge, at most 1.2 m: a shallow rim, a deep middle
        var sheet = IceSheet.Build(w);
        w.Ice.Sheet = sheet;
        var t = sheet.Tiles[0];
        var quads = new List<Quad>();
        IceMesher.Surface(sheet, t, quads);
        var m = new IceMeshData();
        m.Add(t.Grid, quads, t.Body);
        return (m, t.Body, t);
    }

    [Fact]
    public void Every_vertex_carries_the_depth_under_it_and_the_top_is_cut_every_2_m_to_sample_it()
    {
        var (m, body, _) = PondMesh();
        Assert.Equal(m.Positions.Count, m.Beds.Count);
        Assert.All(m.Beds, b => Assert.InRange(b, 0f, 1f));
        for (var i = 0; i < m.Positions.Count; i++)
        {
            var p = m.Positions[i];
            var expect = Math.Clamp(1f - body.DepthAt(p.X, p.Z) / IceConsts.DepthScaleM, 0f, 1f);
            Assert.Equal(expect, m.Beds[i], 1e-5f);
        }
        // the top (and underside) are cut on the lattice: no quad edge is longer than 2 m, so a 48 m pond is many quads, not 6
        Assert.True(m.QuadCount > 6 * 20, $"{m.QuadCount} quads");
        var surface = body.SurfaceY;
        for (var i = 0; i < m.Positions.Count; i += 4)
        {
            if (MathF.Abs(m.Normals[i].Y) < 0.99f) continue;
            var a = m.Positions[i]; var c = m.Positions[i + 2];
            Assert.True(MathF.Abs(a.X - c.X) <= IceConsts.DepthLatticeCells * IceConsts.CellM + 1e-3f && MathF.Abs(a.Z - c.Z) <= IceConsts.DepthLatticeCells * IceConsts.CellM + 1e-3f);
            Assert.True(MathF.Abs(a.Y - surface) >= 0.02f);     // the cut never brings a face to the water
        }
    }

    [Fact]
    public void The_middle_of_the_pond_is_deep_and_its_rim_is_shallow_the_sides_are_not_cut()
    {
        var (m, body, _) = PondMesh();
        float Bed(float x, float z)
        {
            var best = 0; var d = float.MaxValue;
            for (var i = 0; i < m.Positions.Count; i++)
            {
                if (m.Normals[i].Y < 0.99f) continue;
                var p = m.Positions[i];
                var dd = (p.X - x) * (p.X - x) + (p.Z - z) * (p.Z - z);
                if (dd < d) { d = dd; best = i; }
            }
            return m.Beds[best];
        }
        var middle = Bed(32f, -32f);
        var rim = Bed(8.5f, -32f);   // the first cell edge of the ice, about 30 cm of water
        Assert.True(middle < rim, $"the middle {middle} is deeper (smaller) than the rim {rim}");
        Assert.InRange(middle, 0.55f, 0.65f);   // 1.2 m deep of a 3 m scale: 1 - 0.4
        Assert.True(rim > 0.8f);                // under 60 cm
        // a side face is one quad as before: only up and down faces are cut
        var sides = 0;
        for (var i = 0; i < m.Positions.Count; i += 4) if (MathF.Abs(m.Normals[i].Y) < 0.5f) sides++;
        var plainQuads = new List<Quad>();
        var sheet = IceSheet.Build(IceWorlds.Parse(IceWorlds.Rect("R-1", 8, 8, 56, 56, 5.0)));
        IceMesher.Surface(sheet, sheet.Tiles[0], plainQuads);
        Assert.Equal(plainQuads.Count(q => MathF.Abs(q.Normal.Z) < 0.5f), sides);
        Assert.True(body.DepthAt(32f, -32f) > 1.1f);
    }

    [Fact]
    public void The_depth_data_is_deterministic_and_without_a_body_there_is_none()
    {
        var (a, _, t) = PondMesh();
        var (b, _, _) = PondMesh();
        Assert.Equal(a.Positions, b.Positions);
        Assert.Equal(a.Beds, b.Beds);
        Assert.Equal(a.Hash(), b.Hash());
        // chunk borders: the cuts are on the grid's lattice, so the quads of two halves of a tile cut on the same lines as the whole
        var sheet = IceSheet.Build(IceWorlds.Parse(IceWorlds.Rect("R-1", 8, 8, 56, 56, 5.0)));
        var tile = sheet.Tiles[0];
        var whole = new List<Quad>(); IceMesher.Surface(sheet, tile, whole);
        var plain = new IceMeshData(); plain.Add(tile.Grid, whole);
        Assert.Equal(whole.Count, plain.QuadCount);                         // no body: no cutting
        Assert.All(plain.Beds, x => Assert.Equal(1f, x));
        static HashSet<(float, float, float)> Tops(IceMeshData m) => m.Positions.Where((_, i) => m.Normals[i].Y > 0.99f).Select(p => (p.X, p.Y, p.Z)).ToHashSet();
        var halves = new IceMeshData();
        foreach (var box in new[] { new CellBox(0, 0, 0, 128, 256, 1), new CellBox(128, 0, 0, 256, 256, 1) })
        {
            var qs = new List<Quad>(); IceMesher.Surface(sheet, tile, box, qs); halves.Add(tile.Grid, qs, tile.Body);
        }
        var full = new IceMeshData(); full.Add(tile.Grid, whole, tile.Body);
        Assert.True(Tops(halves).SetEquals(Tops(full)), "the same top vertices whole or in chunks");
    }

    [Fact]
    public void A_solid_rectangle_meshes_to_few_quads_and_a_hole_adds_walls()
    {
        var (_, sheet) = Flat();
        var t = sheet.Tiles[0];
        var quads = new List<Quad>();
        IceMesher.Surface(sheet, t, quads);
        var whole = quads.Count;
        Assert.Equal(6, whole);          // one box: greedy merges every face
        var (cx, cz) = IceWorlds.Centre(t.Tx * 256 + 120, t.Ty * 256 + 120);
        var op = CarveOp.From(t.Grid, new Vector3(cx, -cz, t.Body.SurfaceY), 0.6f)!.Value;
        Assert.True(t.Cells.Apply(op, Cfg).Carved.Length > 0);
        quads.Clear();
        IceMesher.Surface(sheet, t, quads);
        Assert.True(quads.Count > whole);   // the hole's four walls, and the top and bottom cut round it
    }

    [Fact]
    public void The_mesh_hash_is_0_for_nothing_and_changes_with_the_faces()
    {
        var (_, sheet) = Flat();
        var t = sheet.Tiles[0];
        var quads = new List<Quad>();
        var m = new IceMeshData();
        Assert.Equal(0u, m.Hash());
        IceMesher.Surface(sheet, t, quads); m.Add(t.Grid, quads);
        var h = m.Hash();
        Assert.NotEqual(0u, h);
        m.Clear(); Assert.Equal(0, m.QuadCount);
        m.Add(t.Grid, quads);
        Assert.Equal(h, m.Hash());
    }

    [Fact]
    public void The_waves_of_a_body_with_ice_ease_to_nothing_and_come_back_when_it_is_open()
    {
        var (w, sheet) = Flat();
        var calm = new IceCalm(sheet);
        var changed = new List<(WaterBody Body, float Calm)>();
        calm.Update(0.1f, IcePhase.Frozen, changed);
        Assert.Single(changed);
        Assert.True(changed[0].Calm is < 1f and > 0.9f);                 // eased, not cut
        Assert.Same(w.Bodies[0], changed[0].Body);
        for (var i = 0; i < 20; i++) calm.Update(0.1f, IcePhase.Frozen, changed);
        Assert.Equal(0f, calm.Of(0));
        changed.Clear();
        calm.Update(0.1f, IcePhase.Frozen, changed);
        Assert.Empty(changed);                                            // settled: nothing said
        sheet.Reset();                                                    // every cell melted
        for (var i = 0; i < 20; i++) calm.Update(0.1f, IcePhase.Open, changed);
        Assert.Equal(1f, calm.Of(0));
    }

    [Fact]
    public void A_freeze_calms_the_waves_before_the_first_cell_grows_and_a_hole_stays_calm()
    {
        var (_, sheet) = Flat();
        sheet.Reset();                                                    // Open
        var calm = new IceCalm(sheet);
        var changed = new List<(WaterBody Body, float Calm)>();
        for (var i = 0; i < 30; i++) calm.Update(0.1f, IcePhase.Open, changed);
        Assert.Empty(changed);
        Assert.Equal(1f, calm.Of(0));
        for (var i = 0; i < 20; i++) calm.Update(0.1f, IcePhase.Freezing, changed);   // no cell yet, the phase alone
        Assert.Equal(0f, calm.Of(0));
        sheet.Restore();
        var t = sheet.Tiles[0];
        t.Cells.Apply(CarveOp.From(t.Grid, new Vector3(30, 30, t.Body.SurfaceY), 1f)!.Value, Cfg);   // a hole in a frozen body: the rest is still ice
        for (var i = 0; i < 20; i++) calm.Update(0.1f, IcePhase.Frozen, changed);
        Assert.Equal(0f, calm.Of(0));
        calm.Reset(changed);
        Assert.Equal(1f, calm.Of(0));
        Assert.Equal(1f, calm.Of(99));                                    // not a body: open
    }

    [Fact]
    public void A_point_is_on_the_ice_only_at_its_top_over_an_intact_cell()
    {
        var (w, sheet) = Flat();
        var body = w.Bodies[0];
        var top = IceSheet.TopY(body);
        var (x, z) = (30f, -30f);
        Assert.Same(body, IceSurface.TopAt(w, x, top, z));
        Assert.Same(body, IceSurface.TopAt(w, x, body.SurfaceY, z));       // a bullet crossing the water plane, the collider not built yet
        Assert.Null(IceSurface.TopAt(w, x, top + 1.7f, z));                // a head on the ice is a body, not the ice
        Assert.Null(IceSurface.TopAt(w, 200f, top, z));                    // dry land
        var t = sheet.Tiles[0];
        t.Cells.Apply(CarveOp.From(t.Grid, new Vector3(x, -z, body.SurfaceY), 1f)!.Value, Cfg);
        Assert.Null(IceSurface.TopAt(w, x, top, z));                       // a hole is water
        Assert.Null(IceSurface.TopAt(Water.Empty, x, top, z));
        Assert.Null(IceSurface.TopAt(IceWorlds.Flat(10, 10, 50, 50), x, top, z));   // a sheet not built yet
    }

    [Fact]
    public void Wading_depth_is_zero_on_intact_ice_and_the_waters_in_a_hole()
    {
        var (w, sheet) = Flat();
        var body = w.Bodies[0];
        var under = new Vector3(30f, body.SurfaceY - 0.5f, -30f);          // somebody the ice has just grown over
        Assert.True(w.DepthAt(under) > 0f);
        Assert.Equal(0f, w.WetDepthAt(under));
        var t = sheet.Tiles[0];
        t.Cells.Apply(CarveOp.From(t.Grid, new Vector3(30f, 30f, body.SurfaceY), 1f)!.Value, Cfg);
        Assert.Equal(w.DepthAt(under), w.WetDepthAt(under));
        Assert.Equal(0f, w.WetDepthAt(new Vector3(30f, body.SurfaceY + 0.1f, -30f)));   // standing on it, in a hole's column or not: above the water
    }

    [Fact]
    public void A_carve_that_takes_cells_is_said_once_with_its_cells_and_a_freeze_says_nothing()
    {
        var w = IceWorlds.Flat(10, 10, 50, 50);
        var server = IceSheet.Build(w, 3);
        var cycle = new IceCycle(server, 1, IceCycle.Inline(Cfg.Ice), authoritative: true);
        var stream = new IceStream(cycle);
        var said = new List<(EventKind Kind, byte[] Payload)>();
        stream.Said += (k, p) => said.Add((k, p));
        for (var t = 0.0; t < 200; t += 0.1) cycle.Update(0.1, true);     // frozen
        var tile = server.Tiles[0];
        var op = CarveOp.From(tile.Grid, new Vector3(30f, 30f, tile.Body.SurfaceY), 0.8f)!.Value;
        var r = tile.Cells.Apply(op, Cfg);
        stream.Carved(new HouseCarveMsg(tile.Grid.Index, tile.Cells.OpSeq, op, r.Hash));
        var again = new List<IceCarve>();
        var op2 = CarveOp.From(tile.Grid, new Vector3(30f, 30f, tile.Body.SurfaceY), 0.8f)!.Value;   // the same sphere: takes nothing
        var r2 = tile.Cells.Apply(op2, Cfg);
        Assert.Empty(r2.Carved);
        stream.Carved(new HouseCarveMsg(tile.Grid.Index, tile.Cells.OpSeq, op2, r2.Hash));

        var client = new IceReplica(IceSheet.Build(w, 3), Cfg);
        var carves = new List<IceCarve>();
        client.Carved += carves.Add;
        foreach (var (k, p) in said) client.Enqueue(k, p);
        var changed = new List<int>();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (client.Queued > 0 || client.Cycle.Pending)
        {
            client.Drain(changed, 50);
            Assert.True(DateTime.UtcNow < until);
            Thread.Sleep(1);
        }
        Assert.Equal(server.Hash(), client.Sheet.Hash());
        var one = Assert.Single(carves);                                  // the freeze's cells and the empty second op said nothing
        Assert.Equal(r.Carved.Length, one.Cells.Length);
        Assert.Equal(op, one.Op);
        Assert.Equal(0, one.Tile.Position);
    }
}
