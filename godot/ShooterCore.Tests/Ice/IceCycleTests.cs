using Drycastle.ShooterCore.Buildings.Destruction;
using Drycastle.ShooterCore.Fsm;
using Drycastle.ShooterCore.Ice;
using Xunit;

namespace Drycastle.ShooterCore.Tests.Ice;

public class IceCycleTests
{
    static readonly DestructionConfig Cfg = DestructionConfig.Default;

    static (IceSheet Sheet, IceCycle Cycle) Make() { var s = IceSheet.Build(IceWorlds.Lake()); return (s, new IceCycle(s, Cfg.Ice, 3)); }

    static int Cells(IceSheet s) => s.Tiles.Sum(t => Enumerable.Range(0, t.Grid.Count).Count(t.Cells.Solid));

    static void Run(IceCycle c, float seconds, bool snowing, float dt = 0.5f) { for (var t = 0f; t < seconds; t += dt) c.Update(dt, snowing); }

    [Fact]
    public void The_spec_is_the_issues_loop_and_is_in_the_catalog()
    {
        Assert.Contains(StateMachineCatalog.All, s => s.Name == "Ice.Phase");
        Assert.True(IceCycle.Spec.Allows(IcePhase.Open, IcePhase.Freezing));
        Assert.True(IceCycle.Spec.Allows(IcePhase.Freezing, IcePhase.Frozen));
        Assert.True(IceCycle.Spec.Allows(IcePhase.Frozen, IcePhase.Thawing));
        Assert.True(IceCycle.Spec.Allows(IcePhase.Thawing, IcePhase.Open));
        Assert.True(IceCycle.Spec.Allows(IcePhase.Thawing, IcePhase.Freezing));
        Assert.False(IceCycle.Spec.Allows(IcePhase.Open, IcePhase.Frozen));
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
        Assert.Equal(0f, c.Fade);
    }

    [Fact]
    public void Snow_freezes_over_60_s_then_the_ice_is_whole()
    {
        var (sheet, c) = Make();
        var changed = new List<int>();
        Assert.True(c.Update(0.5f, snowing: true, changed));
        Assert.Equal(IcePhase.Freezing, c.Phase);
        Assert.Equal(sheet.Tiles.Count, changed.Count);
        Assert.Equal(sheet.CellCount, Cells(sheet));
        Run(c, 29.5f, snowing: true);
        Assert.Equal(IcePhase.Freezing, c.Phase);
        Assert.InRange(c.Fade, 0.45f, 0.55f);
        Run(c, 31, snowing: true);
        Assert.Equal(IcePhase.Frozen, c.Phase);
        Assert.Equal(1f, c.Fade);
        Run(c, 1000, snowing: true);
        Assert.Equal(IcePhase.Frozen, c.Phase);
    }

    [Fact]
    public void No_snow_thaws_the_ice_in_3_to_5_minutes_to_open_water()
    {
        var (sheet, c) = Make();
        Run(c, 70, snowing: true);
        Assert.Equal(IcePhase.Frozen, c.Phase);
        c.Update(0.5f, snowing: false);
        Assert.Equal(IcePhase.Thawing, c.Phase);
        Assert.NotNull(c.Thaw);
        var total = c.Thaw!.TotalMs / 1000f;
        Run(c, total / 2, snowing: false);
        Assert.InRange(Cells(sheet), 1, sheet.CellCount - 1);
        Run(c, total, snowing: false);
        Assert.Equal(IcePhase.Open, c.Phase);
        Assert.Null(c.Thaw);
        Assert.Equal(0, Cells(sheet));
    }

    [Fact]
    public void Snow_during_the_thaw_restores_everything_and_freezes_again()
    {
        var (sheet, c) = Make();
        Run(c, 70, snowing: true);
        c.Update(0.5f, snowing: false);
        Run(c, c.Thaw!.TotalMs / 1000f / 2, snowing: false);
        Assert.True(Cells(sheet) < sheet.CellCount);
        var changed = new List<int>();
        Assert.True(c.Update(0.5f, snowing: true, changed));
        Assert.Equal(IcePhase.Freezing, c.Phase);
        Assert.Equal(sheet.Tiles.Count, changed.Count);
        Assert.Equal(sheet.CellCount, Cells(sheet));
        Assert.Null(c.Thaw);
        Run(c, 61, snowing: true);
        Assert.Equal(IcePhase.Frozen, c.Phase);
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
        Assert.NotEqual(c1.ThawSeed(0), c1.ThawSeed(1));
    }
}
