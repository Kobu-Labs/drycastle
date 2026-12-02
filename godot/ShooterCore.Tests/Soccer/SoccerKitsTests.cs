using Drycastle.ShooterCore.Data;
using Drycastle.ShooterCore.Soccer;
using Xunit;

namespace Drycastle.ShooterCore.Tests.Soccer;

public class SoccerKitsTests
{
    [Fact]
    public void KitsDefaultsAreValidAndTheKeeperIsAnotherShade()
    {
        var k = SoccerFile.Validate(new SoccerFile { Version = 1 }).Kits;
        Assert.Equal((0xb8, 0x32, 0x2b), Rgb(k.Of(SoccerTeam.Home, false)));
        Assert.NotEqual(k.Of(SoccerTeam.Home, false), k.Of(SoccerTeam.Home, true));
        Assert.NotEqual(k.Of(SoccerTeam.Away, false), k.Of(SoccerTeam.Away, true));
        Assert.NotEqual(k.Of(SoccerTeam.Home, false), k.Of(SoccerTeam.Away, false));
    }

    [Fact]
    public void KitsAreReadFromTheFileAndMustBeHexColours()
    {
        var f = SoccerFile.Parse("""{"version": 1, "kits": {"home": "#010203", "away": "#ffeedd"}}""");
        Assert.Equal((1, 2, 3), Rgb(f.Kits.Home));
        Assert.Equal((255, 238, 221), Rgb(f.Kits.Away));
        Assert.Throws<DataFileException>(() => SoccerFile.Parse("""{"version": 1, "kits": {"home": "red"}}"""));
        Assert.Throws<DataFileException>(() => SoccerFile.Parse("""{"version": 1, "kits": {"away": "#12345"}}"""));
    }

    static (int, int, int) Rgb(string hex) => SoccerKits.Parse(hex) is { } c ? (c.R, c.G, c.B) : throw new Xunit.Sdk.XunitException(hex);
}
