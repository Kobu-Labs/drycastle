using Drycastle.ShooterCore.Buildings.Destruction;
using Drycastle.ShooterCore.Fsm;
using Drycastle.ShooterCore.Ice;
using Xunit;

namespace Drycastle.ShooterCore.Tests.Ice;

public class IceCycleTests
{
    static readonly DestructionConfig Cfg = DestructionConfig.Default;

    static (IceSheet Sheet, IceCycle Cycle) Make(IcePlanner? planner = null)
    {
        var s = IceSheet.Build(IceWorlds.Lake());
        return (s, new IceCycle(s, 3, planner ?? IceCycle.Inline(Cfg.Ice), authoritative: true));
    }

    static int Cells(IceSheet s) => s.Tiles.Sum(t => Enumerable.Range(0, t.Grid.Count).Count(t.Cells.Solid));

    static void Run(IceCycle c, double seconds, bool snowing, double dt = 0.1) { for (var t = 0.0; t < seconds; t += dt) c.Update(dt, snowing); }

    [Fact]
    public void The_spec_is_the_loop_of_the_issue_and_is_in_the_catalog()
    {
        Assert.Contains(StateMachineCatalog.All, s => s.Name == "Ice.Phase");
        Assert.True(IceCycle.Spec.Allows(IcePhase.Open, IcePhase.Freezing));
        Assert.True(IceCycle.Spec.Allows(IcePhase.Freezing, IcePhase.Frozen));
        Assert.True(IceCycle.Spec.Allows(IcePhase.Freezing, IcePhase.Thawing));
        Assert.True(IceCycle.Spec.Allows(IcePhase.Frozen, IcePhase.Thawing));
        Assert.True(IceCycle.Spec.Allows(IcePhase.Thawing, IcePhase.Open));
        Assert.True(IceCycle.Spec.Allows(IcePhase.Thawing, IcePhase.Freezing));
        Assert.False(IceCycle.Spec.Allows(IcePhase.Open, IcePhase.Frozen));
        Assert.False(IceCycle.Spec.Allows(IcePhase.Open, IcePhase.Thawing));
        Assert.False(IceCycle.Spec.Allows(IcePhase.Frozen, IcePhase.Freezing));
        Assert.Empty(IceCycle.Spec.Unreachable);
        Assert.Empty(IceCycle.Spec.Terminal);
    }

    [Fact]
    public void It_starts_open_with_no_ice_and_stays_open_without_snow()
    {
        var (sheet, c) = Make();
        Assert.Equal(IcePhase.Open, c.Phase);
        Assert.Equal(0, Cells(sheet));
        Run(c, 600, snowing: false);
        Assert.Equal(IcePhase.Open, c.Phase);
        Assert.Equal(0, Cells(sheet));
    }

    [Fact]
    public void Snow_grows_the_ice_cell_by_cell_and_each_cell_is_solid_the_moment_it_appears()
    {
        var (sheet, c) = Make();
        var changed = new List<int>();
        Assert.True(c.Update(0.1, snowing: true, changed));
        Assert.Equal(IcePhase.Freezing, c.Phase);
        var plan = c.Plan!;
        Assert.Equal(IcePlanKind.Freeze, plan.Kind);
        Assert.Equal(0, plan.Tick);
        var last = Cells(sheet);
        Assert.InRange(last, 1, sheet.CellCount / 10);   // the shore and the seeds, not the whole sheet
        var seen = false;
        for (var i = 0; i < 1500 && c.Phase == IcePhase.Freezing; i++)
        {
            c.Update(0.1, snowing: true);
            var now = Cells(sheet);
            Assert.True(now >= last);
            if (now > last && now < sheet.CellCount) seen = true;
            last = now;
            if (i == 200 && c.Plan is { } p)
            {
                // every cell planned by now is solid, and no other
                var due = 0;
                foreach (var t in sheet.Tiles) for (var k = 0; k < t.Grid.Count; k++) if (p.TimeMs(t.Position, k) is >= 0 and var ms && ms / IcePlan.TickMs <= p.Tick) due++;
                Assert.Equal(due, now);
            }
        }
        Assert.True(seen);
        Assert.Equal(IcePhase.Frozen, c.Phase);
        Assert.Null(c.Plan);
        Assert.Equal(sheet.CellCount, Cells(sheet));
    }

    [Fact]
    public void Snow_stopping_mid_freeze_thaws_from_the_state_it_has()
    {
        var (sheet, c) = Make();
        Run(c, 12, snowing: true);
        Assert.Equal(IcePhase.Freezing, c.Phase);
        var now = Cells(sheet);
        Assert.InRange(now, 1, sheet.CellCount - 1);
        Assert.True(c.Update(0.1, snowing: false));
        Assert.Equal(IcePhase.Thawing, c.Phase);
        Assert.Equal(IcePlanKind.Thaw, c.Plan!.Kind);
        Assert.InRange(c.Plan.Planned, now, sheet.CellCount - 1);   // what stood when it was planned (a tick more than `now`), not the whole sheet
        Assert.Equal(Cells(c.Start!), c.Plan.Planned);
        for (var i = 0; i < 4000 && c.Phase == IcePhase.Thawing; i++) c.Update(0.1, snowing: false);
        Assert.Equal(IcePhase.Open, c.Phase);
        Assert.Equal(0, Cells(sheet));
    }

    [Fact]
    public void Snow_returning_mid_thaw_freezes_again_from_the_state_it_has()
    {
        var (sheet, c) = Make();
        for (var i = 0; i < 2000 && c.Phase != IcePhase.Frozen; i++) c.Update(0.1, snowing: true);
        Assert.Equal(IcePhase.Frozen, c.Phase);
        c.Update(0.1, snowing: false);
        Assert.Equal(IcePhase.Thawing, c.Phase);
        Run(c, c.Plan!.TotalMs / 1000.0 / 2, snowing: false);
        var now = Cells(sheet);
        Assert.InRange(now, 1, sheet.CellCount - 1);
        Assert.True(c.Update(0.1, snowing: true));
        Assert.Equal(IcePhase.Freezing, c.Phase);
        Assert.Equal(IcePlanKind.Freeze, c.Plan!.Kind);
        Assert.Equal(sheet.CellCount - Cells(c.Start!), c.Plan.Planned);   // the open water, not the whole sheet
        Assert.True(Cells(c.Start!) <= now);   // a tick of the thaw ran first
        for (var i = 0; i < 2000 && c.Phase == IcePhase.Freezing; i++) c.Update(0.1, snowing: true);
        Assert.Equal(IcePhase.Frozen, c.Phase);
        Assert.Equal(sheet.CellCount, Cells(sheet));
    }

    [Fact]
    public void A_hole_made_while_frozen_stays_while_it_snows()
    {
        var (sheet, c) = Make();
        for (var i = 0; i < 2000 && c.Phase != IcePhase.Frozen; i++) c.Update(0.1, snowing: true);
        var t = sheet.Tiles[0];
        t.Cells.Apply(CarveOp.From(t.Grid, t.Grid.ToMap(new System.Numerics.Vector3(200, 100, 0.5f)), 3f)!.Value, Cfg);
        var holes = sheet.CellCount - Cells(sheet);
        Assert.True(holes > 0);
        Run(c, 600, snowing: true);   // still snowing, still Frozen: a hole stays
        Assert.Equal(IcePhase.Frozen, c.Phase);
        Assert.Equal(sheet.CellCount - holes, Cells(sheet));
    }

    [Fact]
    public void The_same_weather_makes_the_same_ice()
    {
        uint Year()
        {
            var (sheet, c) = Make();
            Run(c, 70, snowing: true);
            Run(c, 100, snowing: false);
            Run(c, 70, snowing: true);
            Run(c, 130, snowing: false);
            return sheet.Hash();
        }
        Assert.Equal(Year(), Year());
        var (_, c1) = Make();
        Assert.NotEqual(c1.SeedOf(1), c1.SeedOf(2));
    }

    [Fact]
    public void The_clock_waits_for_a_plan_that_is_not_ready_and_every_change_is_said_in_order()
    {
        var gate = new TaskCompletionSource<IcePlan>();
        IcePlan? made = null;
        var (sheet, c) = Make((snap, kind, seed) => { made = IcePlan.Plan(kind, snap, seed, Cfg.Ice); return gate.Task; });
        var said = new List<string>();
        c.PhaseChanged += m => said.Add($"phase {m.Phase}");
        c.Ticked += t => said.Add($"tick {t}");
        Run(c, 5, snowing: true);
        Assert.Equal(IcePhase.Freezing, c.Phase);
        Assert.True(c.Pending);
        Assert.Equal(0, Cells(sheet));
        Assert.Equal(["phase Freezing"], said);
        gate.SetResult(made!);
        c.Update(0.1, snowing: true);
        Assert.False(c.Pending);
        Assert.Equal(["phase Freezing", "tick 0"], said);   // the clock started when the plan was ready: tick 0, not tick 50
        Assert.True(Cells(sheet) > 0);
        c.Update(0.5, snowing: true);
        Assert.Equal("tick 5", said[^1]);
    }

    [Fact]
    public void A_round_reset_melts_everything_and_says_so()
    {
        var (sheet, c) = Make();
        Run(c, 12, snowing: true);
        Assert.True(Cells(sheet) > 0);
        IcePhaseMsg? said = null;
        c.PhaseChanged += m => said = m;
        c.RoundReset();
        Assert.Equal(IcePhase.Open, c.Phase);
        Assert.Equal(0, Cells(sheet));
        Assert.Null(c.Plan);
        Assert.True(said!.Value.Reset);
        Run(c, 1, snowing: true);   // it still snows: a fresh freeze from Open
        Assert.Equal(IcePhase.Freezing, c.Phase);
    }
}
