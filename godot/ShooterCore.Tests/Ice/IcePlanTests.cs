using System.Diagnostics;
using Drycastle.ShooterCore.Buildings.Destruction;
using Drycastle.ShooterCore.Fsm;
using Drycastle.ShooterCore.Ice;
using Drycastle.ShooterCore.Tests.Buildings.Destruction;
using Drycastle.ShooterCore.Waters;
using Xunit;
using Xunit.Abstractions;

namespace Drycastle.ShooterCore.Tests.Ice;

public class IcePlanTests(ITestOutputHelper output)
{
    static readonly DestructionConfig Cfg = DestructionConfig.Default;
    /// <summary>One seed per tile, no noise, 2 s a step: a melt time is exactly 20 ticks per step of distance.</summary>
    static readonly IceSection Plain = Cfg.Ice with { ThawSeedsPerTile = 1, ThawNoiseS = 0, ThawStepS = 2, ThawMaxS = 6000 };

    static (int Tile, int Cell)[] All(IceSheet s) =>
        s.Tiles.SelectMany(t => Enumerable.Range(0, t.Grid.Count).Where(t.Cells.Solid).Select(i => (t.Position, i))).ToArray();

    [Fact]
    public void A_cell_melts_at_its_distance_to_the_nearest_seed_or_hole()
    {
        var sheet = IceSheet.Build(IceWorlds.Flat(10, 10, 110, 74));   // a plain rectangle: the flood's distance is the Manhattan one
        // a hole well off the centre
        var t0 = sheet.Tiles.First(t => t.Tx == 1 && t.Ty == 0);
        t0.Cells.Apply(CarveOp.From(t0.Grid, new System.Numerics.Vector3(100f, 30f, 5f), 1f)!.Value, Cfg);
        var holes = t0.Grid.Cells.Span.Length == 0 ? [] : Enumerable.Range(0, t0.Grid.Count).Where(i => t0.Grid.Original(i) && !t0.Cells.Solid(i)).ToArray();
        Assert.NotEmpty(holes);
        var plan = IcePlan.Thaw(sheet, 1234, Plain);

        int G(IceTile t, int i) => 0;
        (int X, int Y) Lattice(IceTile t, int i) => (t.Tx * 256 + i % 256, t.Ty * 256 + i / 256);
        var sources = new List<(int X, int Y)>();
        foreach (var t in sheet.Tiles)
            for (var i = 0; i < t.Grid.Count; i++)
                if ((t.Grid.Original(i) && !t.Cells.Solid(i)) || (t.Cells.Solid(i) && plan.TimeMs(t.Position, i) == 0)) sources.Add(Lattice(t, i));
        // one seed picked in each tile, and the hole's cells
        Assert.Equal(sheet.Tiles.Count, sources.Count - holes.Length);
        var step = 2000;
        foreach (var t in sheet.Tiles)
            for (var i = 0; i < t.Grid.Count; i++)
            {
                if (!t.Cells.Solid(i)) { Assert.Equal(-1, plan.TimeMs(t.Position, i)); continue; }
                var (x, y) = Lattice(t, i);
                var d = sources.Min(s => Math.Abs(s.X - x) + Math.Abs(s.Y - y));
                Assert.Equal(d * step, plan.TimeMs(t.Position, i));
            }
        Assert.Equal(plan.TotalMs, All(sheet).Max(c => plan.TimeMs(c.Tile, c.Cell)));
    }

    [Fact]
    public void Noise_stays_within_its_bound_and_the_max_clamps_the_tail()
    {
        var sheet = IceSheet.Build(IceWorlds.Lake());
        var noisy = IcePlan.Thaw(sheet, 5, Plain with { ThawNoiseS = 3 });
        var plain = IcePlan.Thaw(sheet, 5, Plain);
        var differs = 0;
        foreach (var (t, c) in All(sheet))
        {
            var d = noisy.TimeMs(t, c) - plain.TimeMs(t, c);
            Assert.InRange(d, 0, 3000);
            if (d > 0) differs++;
        }
        Assert.True(differs > All(sheet).Length / 2);
        var clamped = IcePlan.Thaw(sheet, 5, Plain with { ThawMaxS = 20 });
        Assert.Equal(20_000, clamped.TotalMs);
        Assert.All(All(sheet), c => Assert.InRange(clamped.TimeMs(c.Tile, c.Cell), 0, 20_000));
    }

    [Fact]
    public void A_pocket_with_no_seed_still_melts()
    {
        // two deep halves split by a shallow strip (no ice there): one tile, K = 1, so one half has no picked seed
        var w = IceWorlds.Parse(IceWorlds.Rect("W-1", 10, 10, 60, 50, 3.0, wall: (x, y) => x is > 30 and < 38 ? 10 : 200));
        var sheet = IceSheet.Build(w);
        Assert.Single(sheet.Tiles);
        var plan = IcePlan.Thaw(sheet, 99, Plain);
        Assert.All(All(sheet), c => Assert.True(plan.TimeMs(c.Tile, c.Cell) >= 0));
        // each half has a cell melting at 0: its own seed
        var cells = sheet.Tiles[0].Cells;
        int Half(int i) => (i % 256) * 0.25 < 34 ? 0 : 1;
        var zeros = All(sheet).Where(c => plan.TimeMs(c.Tile, c.Cell) == 0).Select(c => Half(c.Cell)).Distinct().ToArray();
        Assert.Equal(2, zeros.Length);
    }

    [Fact]
    public void The_plan_is_a_pure_function_of_state_and_seed()
    {
        string Run(uint seed, int[] stepsMs)
        {
            var sheet = IceSheet.Build(IceWorlds.Lake());
            var t = sheet.Tiles[2];
            t.Cells.Apply(CarveOp.From(t.Grid, new System.Numerics.Vector3(t.Grid.Origin.X + 20, t.Grid.Origin.Y + 20, 10f), 2f)!.Value, Cfg);
            var plan = IcePlan.Thaw(sheet, seed, Cfg.Ice);
            foreach (var ms in stepsMs) plan.AdvanceMs(sheet, ms);
            return $"{plan.TotalMs}:{sheet.Hash():x8}";
        }
        Assert.Equal(Run(7, [100_000, 400_000]), Run(7, [100_000, 400_000]));
        Assert.NotEqual(Run(7, [100_000]), Run(8, [100_000]));
        // many small steps or one jump (a joiner's) end in the same state
        var jump = Run(7, [123_400]);
        Assert.Equal(jump, Run(7, Enumerable.Range(1, 1234).Select(k => k * 100).ToArray()));
    }

    [Fact]
    public void Advance_removes_cells_in_melt_order_and_the_whole_sheet_by_the_end()
    {
        var sheet = IceSheet.Build(IceWorlds.Lake());
        var plan = IcePlan.Thaw(sheet, 42, Cfg.Ice);
        var changed = new List<int>();
        var total = All(sheet).Length;
        Assert.Equal(plan.Planned, total);
        Assert.Equal(0, plan.AdvanceMs(sheet, -5));
        var removed = 0;
        for (var ms = 0; ms <= plan.TotalMs + 5000; ms += 7300)
        {
            changed.Clear();
            var n = plan.AdvanceMs(sheet, ms, changed);
            removed += n;
            Assert.Equal(n > 0, changed.Count > 0);
            Assert.Equal(changed.OrderBy(x => x).Distinct(), changed);
            Assert.Equal(total - removed, All(sheet).Length);
            // exactly the cells whose time has come are gone
            foreach (var t in sheet.Tiles)
                for (var i = 0; i < t.Grid.Count; i += 37)
                    if (t.Grid.Original(i))
                        Assert.Equal(plan.TimeMs(t.Position, i) / IcePlan.TickMs > ms / IcePlan.TickMs, t.Cells.Solid(i));
        }
        plan.AdvanceMs(sheet, plan.TotalMs);
        Assert.Equal(0, All(sheet).Length);
        Assert.Equal(0, plan.AdvanceMs(sheet, plan.TotalMs));    // nothing left to do, and a smaller time never brings anything back
        Assert.Equal(0, plan.AdvanceMs(sheet, 0));
    }

    [Fact]
    public void The_whole_thaw_of_the_real_map_takes_3_to_5_minutes()
    {
        if (!File.Exists(IceWorlds.RealWater)) return;
        var water = Water.Parse(File.ReadAllText(IceWorlds.RealWater));
        var sheet = IceSheet.Build(water);
        var sw = Stopwatch.StartNew();
        var plan = IcePlan.Thaw(sheet, 20261202, Cfg.Ice);
        var planMs = sw.Elapsed.TotalMilliseconds;
        // the spread of melt times, as seconds
        var times = new List<int>();
        foreach (var t in sheet.Tiles) for (var i = 0; i < t.Grid.Count; i += 53) if (plan.TimeMs(t.Position, i) >= 0) times.Add(plan.TimeMs(t.Position, i));
        times.Sort();
        output.WriteLine($"plan: {plan.Planned} cells in {planMs:F0} ms, total {plan.TotalMs / 1000.0:F1} s, median {times[times.Count / 2] / 1000.0:F1} s, p95 {times[times.Count * 95 / 100] / 1000.0:F1} s");
        sw.Restart();
        var removed = 0;
        for (var ms = 0; ms <= plan.TotalMs; ms += 100) removed += plan.AdvanceMs(sheet, ms);     // a 10 Hz server tick for the whole thaw
        output.WriteLine($"advance over the whole thaw at 10 Hz: {sw.Elapsed.TotalMilliseconds:F0} ms for {removed} cells");
        Assert.Equal(plan.Planned, removed);
        Assert.InRange(plan.TotalMs, 180_000, 300_000);
        Assert.True(planMs < Budget.Ms(1500), $"plan {planMs:F0} ms");
    }

    [Fact]
    public void Thaw_numbers_are_the_same_run_to_run_on_the_real_map()
    {
        if (!File.Exists(IceWorlds.RealWater)) return;
        var water = Water.Parse(File.ReadAllText(IceWorlds.RealWater));
        uint Fingerprint()
        {
            var sheet = IceSheet.Build(water);
            var plan = IcePlan.Thaw(sheet, 77, Cfg.Ice);
            plan.AdvanceMs(sheet, plan.TotalMs / 2);
            return sheet.Hash();
        }
        Assert.Equal(Fingerprint(), Fingerprint());
    }
}
