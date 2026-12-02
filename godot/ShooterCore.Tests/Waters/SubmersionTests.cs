using Drycastle.ShooterCore.Waters;
using Xunit;

namespace Drycastle.ShooterCore.Tests.Waters;

/// <summary>What clips a thing under water at the surface (the Frostbite on the bed of a pond, #515): the light, the emission volume and the life of a particle.</summary>
public class SubmersionTests
{
    const float Surface = 185.741f, Bed = 184.25f;

    [Fact]
    public void ALightUnderWaterEndsBeforeTheSurfaceAndIsDimmed()
    {
        var y = Bed + 0.8f;
        var range = Submersion.LightRange(2.2f, y, Surface);
        Assert.True(y + range < Surface, "the light does not reach the surface");
        Assert.True(range >= Submersion.MinLightRangeM);
        var k = Submersion.LightScale(y, Surface);
        Assert.InRange(k, Submersion.MinLightScale, 0.99f);
        Assert.True(Submersion.LightScale(Bed, Surface) <= k, "deeper is dimmer");
    }

    [Fact]
    public void ALightAboveTheSurfaceIsLeftAlone()
    {
        Assert.Equal(2.2f, Submersion.LightRange(2.2f, Surface + 0.5f, Surface));
        Assert.Equal(1f, Submersion.LightScale(Surface + 0.5f, Surface));
        Assert.Equal(0.3f, Submersion.LightRange(0.3f, Bed, Surface)); // a short light is not stretched
    }

    [Fact]
    public void AnEmissionVolumeIsCutToWhatFitsUnderTheSurface()
    {
        Assert.Equal(0.4f, Submersion.FitExtent(0.4f, Bed, 0.01f, Surface)); // plenty of room
        var cut = Submersion.FitExtent(0.4f, Surface - 0.1f, 0.01f, Surface);
        Assert.Equal(0.09f, cut, 3);
        Assert.True(Submersion.FitExtent(0.4f, Surface + 0.1f, 0.01f, Surface) < 0f); // starts above: nothing emitted
    }

    [Fact]
    public void AParticleThatRisesLivesOnlyUntilItReachesTheSurface()
    {
        // 0.5 m/s up from 0.5 m under the surface: reaches it in about a second
        var life = Submersion.MaxLifetime(4f, Surface - 0.5f, 0.5f, 0f, 0f, Surface);
        Assert.InRange(life, 0.8f, 1.0f);
        // one that falls (the mist, the snow) keeps its whole life
        Assert.Equal(4f, Submersion.MaxLifetime(4f, Surface - 0.5f, -0.05f, -0.03f, 0.01f, Surface));
        // a heavy one that stops short of the surface keeps it too
        Assert.Equal(4f, Submersion.MaxLifetime(4f, Surface - 0.5f, 0.2f, -0.5f, 0f, Surface));
        // above the surface already: none
        Assert.Equal(0f, Submersion.MaxLifetime(4f, Surface + 0.01f, -0.1f, -0.1f, 0f, Surface));
    }
}
