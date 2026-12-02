using Drycastle.MapLoader.Objects;
using Xunit;

namespace Drycastle.ShooterCore.Tests.MapData;

public class DrawRangeRulesTests
{
    [Fact]
    public void SmallThingsFadeAtTheMinimum() =>
        Assert.Equal(DrawRangeRules.ObjectMinM, DrawRangeRules.ObjectRangeM(0.25f, 0.37f, 0.33f, solid: false));

    [Fact]
    public void BiggerThingsAreDrawnFurther() =>
        Assert.True(DrawRangeRules.ObjectRangeM(6f, 1.5f, 5f, false) > DrawRangeRules.ObjectRangeM(2f, 0.9f, 2f, false));

    [Fact]
    public void LandmarksAreNeverCulled()
    {
        Assert.Equal(0f, DrawRangeRules.ObjectRangeM(0.5f, 9f, 0.5f, false)); // a pole
        Assert.Equal(0f, DrawRangeRules.ObjectRangeM(10f, 2f, 3f, true));
    }

    [Fact]
    public void SolidCoverIsDrawnToTheCoverRange()
    {
        Assert.Equal(600f, DrawRangeRules.ObjectRangeM(1f, 1f, 1f, solid: true));
        Assert.Equal(600f, DrawRangeRules.ObjectRangeM(6f, 1.5f, 5f, solid: true)); // a 6 m solid pile: 300 m on size alone
        Assert.True(DrawRangeRules.ObjectRangeM(1f, 1f, 1f, solid: false) < DrawRangeRules.CoverM);
        Assert.True(DrawRangeRules.ObjectRangeM(1f, 0.3f, 1f, solid: true) < DrawRangeRules.CoverM); // too low to hide behind
    }

    [Fact]
    public void OnlySmallThingsLoseTheirShadow()
    {
        Assert.False(DrawRangeRules.ObjectCastsShadow(0.7f, 0.75f, 0.7f));
        Assert.True(DrawRangeRules.ObjectCastsShadow(2.2f, 0.9f, 2f));
    }

    [Fact]
    public void AnAreaAddsHalfItsDiagonal() =>
        Assert.Equal(300f + 50f, DrawRangeRules.AreaRangeM(300f, 60f, 80f), 3);
}
