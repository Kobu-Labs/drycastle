using System.Diagnostics;
using Drycastle.ShooterCore.Buildings.Destruction;
using Drycastle.ShooterCore.Ice;
using Drycastle.ShooterCore.Tests.Buildings.Destruction;
using Drycastle.ShooterCore.Waters;
using Xunit;
using Xunit.Abstractions;

namespace Drycastle.ShooterCore.Tests.Ice;

public class IceFreezeTests(ITestOutputHelper output)
{
    static readonly DestructionConfig Cfg = DestructionConfig.Default;
    /// <summary>One seed per tile, no noise, 2 s a step: a time is exactly 20 ticks per step of distance.</summary>
    static readonly IceSection Plain = Cfg.Ice with { FreezeSeedsPerTile = 1, FreezeNoiseS = 0, FreezeStepS = 2, FreezeMaxS = 6000 };

    static (int X, int Y) Lattice(IceTile t, int i) => (t.Tx * 256 + i % 256, t.Ty * 256 + i / 256);

    static IceSheet Open(Water w) { var s = IceSheet.Build(w); s.Reset(); return s; }

    [Fact]
    public void A_cell_grows_at_its_distance_to_the_nearest_shore_cell_seed_or_standing_ice()
    {
        var sheet = IceSheet.Build(IceWorlds.Flat(10, 10, 110, 74));   // a plain rectangle (version 1: every cell exists)
        // a floe still standing: the rest is open
        sheet.Reset();
        var t1 = sheet.Tiles.First(t => t.Tx == 0 && t.Ty == 0);
        var standing = new List<(int X, int Y)>();
        for (var i = 0; i < t1.Grid.Count; i++)
        {
            var (x, y) = Lattice(t1, i);
            if (t1.Grid.Original(i) && x is >= 100 and < 140 && y is >= 100 and < 140) { t1.Cells.Add(i); standing.Add((x, y)); }
        }
        Assert.NotEmpty(standing);
        var plan = IcePlan.Freeze(sheet, 1234, Plain);
        var open = new List<(IceTile T, int I)>();
        foreach (var t in sheet.Tiles) for (var i = 0; i < t.Grid.Count; i++) if (t.Grid.Original(i) && !t.Cells.Solid(i)) open.Add((t, i));
        Assert.Equal(open.Count, plan.Planned);
        // the sources: standing cells, the shore (a cell next to no cell), and one seed per tile (time 0 and not shore)
        var sources = new List<(int X, int Y)>(standing);
        var seeds = 0;
        foreach (var (t, i) in open)
        {
            var (x, y) = Lattice(t, i);
            var shore = !Exists(sheet, x - 1, y) || !Exists(sheet, x + 1, y) || !Exists(sheet, x, y - 1) || !Exists(sheet, x, y + 1);
            if (shore) sources.Add((x, y));
            else if (plan.TimeMs(t.Position, i) == 0) { sources.Add((x, y)); seeds++; }
        }
        Assert.Equal(sheet.Tiles.Count, seeds);   // exactly one seed in each tile, off the shore
        foreach (var (t, i) in open)
        {
            var (x, y) = Lattice(t, i);
            var d = sources.Min(s => Math.Abs(s.X - x) + Math.Abs(s.Y - y));
            Assert.Equal(d * 2000, plan.TimeMs(t.Position, i));
        }
        foreach (var t in sheet.Tiles)
            for (var i = 0; i < t.Grid.Count; i++) if (t.Cells.Solid(i)) Assert.Equal(-1, plan.TimeMs(t.Position, i));   // standing ice is not planned
        Assert.Equal(plan.TotalMs, open.Max(c => plan.TimeMs(c.T.Position, c.I)));
    }

    static bool Exists(IceSheet s, int x, int y)
    {
        int tx = (int)Math.Floor(x / 256.0), ty = (int)Math.Floor(y / 256.0);
        foreach (var t in s.Tiles) if (t.Tx == tx && t.Ty == ty) return t.Grid.Original((x - tx * 256) + 256 * (y - ty * 256));
        return false;
    }

    [Fact]
    public void Advance_adds_cells_in_order_and_the_whole_sheet_is_back_by_the_end()
    {
        var sheet = Open(IceWorlds.Lake());
        var plan = IcePlan.Freeze(sheet, 42, Cfg.Ice);
        Assert.Equal(sheet.CellCount, plan.Planned);
        var changed = new List<int>();
        var made = 0;
        for (var ms = 0; ms <= plan.TotalMs + 5000; ms += 7300)
        {
            changed.Clear();
            var n = plan.AdvanceMs(sheet, ms, changed);
            made += n;
            Assert.Equal(n > 0, changed.Count > 0);
            Assert.Equal(changed.OrderBy(x => x).Distinct(), changed);
            // exactly the cells whose time has come are solid
            foreach (var t in sheet.Tiles)
                for (var i = 0; i < t.Grid.Count; i += 37)
                    if (t.Grid.Original(i)) Assert.Equal(plan.TimeMs(t.Position, i) / IcePlan.TickMs <= ms / IcePlan.TickMs, t.Cells.Solid(i));
        }
        Assert.Equal(sheet.CellCount, made);
        Assert.Equal(0, plan.AdvanceMs(sheet, 0));    // a smaller time never takes anything back
        Assert.True(plan.Done);
    }

    [Fact]
    public void A_plan_from_a_partial_state_catches_up_what_is_missing_and_leaves_what_stands()
    {
        var sheet = Open(IceWorlds.Lake());
        var first = IcePlan.Freeze(sheet, 5, Cfg.Ice);
        first.AdvanceMs(sheet, first.TotalMs / 3);   // a third of the way: a partial freeze
        var standing = sheet.Tiles.Sum(t => Enumerable.Range(0, t.Grid.Count).Count(t.Cells.Solid));
        Assert.InRange(standing, 1, sheet.CellCount - 1);
        var second = IcePlan.Freeze(sheet, 6, Cfg.Ice);
        Assert.Equal(sheet.CellCount - standing, second.Planned);
        second.AdvanceMs(sheet, second.TotalMs);
        Assert.Equal(sheet.CellCount, sheet.Tiles.Sum(t => Enumerable.Range(0, t.Grid.Count).Count(t.Cells.Solid)));
        // and a thaw from a partial freeze plans what stands
        var sheet2 = Open(IceWorlds.Lake());
        var f = IcePlan.Freeze(sheet2, 5, Cfg.Ice);
        f.AdvanceMs(sheet2, f.TotalMs / 3);
        var thaw = IcePlan.Thaw(sheet2, 9, Cfg.Ice);
        Assert.Equal(standing, thaw.Planned);
    }

    [Fact]
    public void The_whole_freeze_of_the_real_map_takes_60_to_90_seconds()
    {
        if (!File.Exists(IceWorlds.RealWater)) return;
        var water = Water.Parse(File.ReadAllText(IceWorlds.RealWater));
        var sheet = Open(water);
        var sw = Stopwatch.StartNew();
        var natural = IcePlan.Freeze(sheet, 20261202, Cfg.Ice with { FreezeMaxS = 6000 });
        output.WriteLine($"freeze without the cap: total {natural.TotalMs / 1000.0:F1} s");
        var plan = IcePlan.Freeze(sheet, 20261202, Cfg.Ice);
        var planMs = sw.Elapsed.TotalMilliseconds;
        var times = new List<int>();
        foreach (var t in sheet.Tiles) for (var i = 0; i < t.Grid.Count; i += 53) if (plan.TimeMs(t.Position, i) >= 0) times.Add(plan.TimeMs(t.Position, i));
        times.Sort();
        output.WriteLine($"freeze: {plan.Planned} cells in {planMs:F0} ms, total {plan.TotalMs / 1000.0:F1} s, median {times[times.Count / 2] / 1000.0:F1} s, p95 {times[times.Count * 95 / 100] / 1000.0:F1} s");
        sw.Restart();
        var made = 0;
        for (var tick = 0; tick <= plan.MaxTick; tick++) made += plan.Advance(sheet, tick);   // a 10 Hz server tick for the whole freeze
        output.WriteLine($"advance over the whole freeze at 10 Hz: {sw.Elapsed.TotalMilliseconds:F0} ms for {made} cells");
        Assert.Equal(plan.Planned, made);
        Assert.InRange(natural.TotalMs, 60_000, 90_000);   // the cap (90 s) is a safety, not what ends it
        Assert.InRange(plan.TotalMs, 60_000, 90_000);
        Assert.Equal(sheet.CellCount, sheet.Tiles.Sum(t => Enumerable.Range(0, t.Grid.Count).Count(t.Cells.Solid)));
        Assert.True(planMs < Budget.Ms(1500), $"plan {planMs:F0} ms");
    }
}
