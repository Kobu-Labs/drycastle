using System.Numerics;
using Drycastle.ShooterCore.Buildings.Destruction;
using Drycastle.ShooterCore.Ice;
using Drycastle.ShooterCore.Mining;
using Drycastle.ShooterCore.Waters;
using Xunit;

namespace Drycastle.ShooterCore.Tests.Mining;

/// <summary>Frostbite (#515): active only while it snows, and not to be taken through the ice of the water body it lies in.</summary>
public class FrostbiteTests
{
    // styrka brana (A-0007) as a flat-bed body: surface 185.741, bed 184.25 (1.49 m deep), around its node MN-0007 at local (830.6, 1908.1)
    const float Surface = 185.741f, Bed = 184.25f, NodeX = 830.6f, NodeZ = -1908.1f;
    static readonly DestructionConfig Cfg = DestructionConfig.Default;
    static readonly MineralNode Node = new(0, "frostbite", new Vector3(NodeX, Bed, NodeZ));

    static (Water Water, IceSheet Sheet) Frozen()
    {
        var w = Water.Parse("""{ "version": 1, "bodies": [ { "id": "A-0007", "polygon": { "type": "Polygon", "coordinates": [[[800,1880],[860,1880],[860,1940],[800,1940],[800,1880]]] }, "surface_y": 185.741, "bed_y": 184.25 } ] }""");
        var sheet = IceSheet.Build(w);
        w.Ice.Sheet = sheet;
        return (w, sheet);
    }

    static void Hole(IceSheet sheet, float radius)
    {
        var near = new List<IceTile>();
        sheet.TilesNear(NodeX, NodeZ, radius + 1f, near);
        foreach (var t in near)
            if (CarveOp.From(t.Grid, new Vector3(NodeX, -NodeZ, Surface), radius) is { } op) t.Cells.Apply(op, Cfg);
    }

    [Fact]
    public void FrostbiteIsActiveOnlyWhileItSnows()
    {
        Assert.False(MineralActivity.IsActive("frostbite", default));
        Assert.False(MineralActivity.IsActive("frostbite", new MineralWorld(Storm: true, HolyMassPeaceful: true)));
        Assert.True(MineralActivity.IsActive("frostbite", new MineralWorld(Snow: true)));
    }

    [Fact]
    public void ANodeOnTheBedIsUnderIceUntilAHolePlayerWideIsBroken()
    {
        var (w, sheet) = Frozen();
        Assert.True(w.UnderIce(Node.Position, MineralRules.UnderIceRadiusM));
        Hole(sheet, 0.5f); // a hole a cell or two wide: ice within 1 m still stands
        Assert.True(w.UnderIce(Node.Position, MineralRules.UnderIceRadiusM));
        Hole(sheet, 1.5f);
        Assert.False(w.UnderIce(Node.Position, MineralRules.UnderIceRadiusM));
        Assert.False(w.UnderIce(Node.Position, 0.5f)); // a smaller circle is clear sooner
    }

    [Fact]
    public void NoSheetNoBodyOrAboveTheSurfaceIsNotUnderIce()
    {
        var (w, _) = Frozen();
        w.Ice.Sheet = null;
        Assert.False(w.UnderIce(Node.Position, MineralRules.UnderIceRadiusM)); // no ice built yet
        w.Ice.Sheet = IceSheet.Build(w);
        Assert.False(w.UnderIce(new Vector3(NodeX, Surface + 0.5f, NodeZ), MineralRules.UnderIceRadiusM)); // a thing on a bridge over the ice
        Assert.False(w.UnderIce(new Vector3(700f, Bed, -1908.1f), MineralRules.UnderIceRadiusM)); // dry land
    }

    [Fact]
    public void ThePickIsRefusedUnderIceForAnyMineralAndTakenThroughTheHole()
    {
        var (w, sheet) = Frozen();
        var book = new MineralBook();
        var swimmer = new Vector3(NodeX + 0.5f, Bed + 0.25f, NodeZ);
        bool Under() => w.UnderIce(Node.Position, MineralRules.UnderIceRadiusM);
        Assert.Equal(MineralPickResult.UnderIce, book.Check(1, Node, true, swimmer, underIce: Under()));
        var other = new MineralNode(1, "thundernite", Node.Position); // the rule is generic: any node in a frozen body
        Assert.Equal(MineralPickResult.UnderIce, book.Check(1, other, true, swimmer, underIce: Under()));
        Assert.Equal(MineralPickResult.Inactive, book.Check(1, Node, false, swimmer, underIce: Under())); // not snowing: inactive says so first
        Hole(sheet, 1.5f);
        Assert.Equal(MineralPickResult.Ok, book.Check(1, Node, true, swimmer, underIce: Under()));
        book.Add(1, "frostbite");
        Assert.Equal(MineralPickResult.AlreadyFound, book.Check(1, Node, true, swimmer, underIce: Under()));
    }

    [Fact]
    public void ASwimmerInTheHoleReachesTheBedNodeFromTheSurfaceDownToTheBed()
    {
        var (w, sheet) = Frozen();
        Hole(sheet, 1.5f);
        var book = new MineralBook();
        Assert.Equal(1.49f, Surface - Bed, 0.001f);
        // feet ~0.25 m over the bed (as the issue measures a floating player), and at the surface itself, the worst case (1.49 m up)
        foreach (var feetY in new[] { Bed + 0.25f, Bed, Surface - 0.2f, Surface })
            Assert.Equal(MineralPickResult.Ok, book.Check(1, Node, true, new Vector3(NodeX + 1f, feetY, NodeZ), underIce: w.UnderIce(Node.Position, MineralRules.UnderIceRadiusM)));
        Assert.True(Surface - Bed < MineralRules.ReachUpDownMetres);
    }
}
