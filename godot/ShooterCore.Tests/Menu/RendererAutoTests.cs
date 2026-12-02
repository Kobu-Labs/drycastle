using Drycastle.ShooterCore.Menu;
using Xunit;

namespace Drycastle.ShooterCore.Tests.Menu;

public class RendererAutoTests
{
    const RendererChoice Q = RendererChoice.Quality, P = RendererChoice.Performance;

    [Theory]
    [InlineData("NVIDIA T1200 Laptop GPU", "NVIDIA", P)] // measured: Forward+ 9.8 ms vs Mobile 5.5 ms
    [InlineData("NVIDIA GeForce RTX 4050 Laptop GPU", "NVIDIA", Q)] // measured: Forward+ 3.2 ms
    [InlineData("NVIDIA GeForce RTX 3060", "NVIDIA", Q)]
    [InlineData("NVIDIA GeForce RTX 5090", "NVIDIA", Q)]
    [InlineData("NVIDIA GeForce RTX 2070 SUPER", "NVIDIA", Q)]
    [InlineData("NVIDIA GeForce RTX 2060 Laptop GPU", "NVIDIA", P)]
    [InlineData("NVIDIA GeForce RTX 2050", "NVIDIA", P)]
    [InlineData("NVIDIA GeForce GTX 1660 Ti", "NVIDIA", P)]
    [InlineData("NVIDIA GeForce GTX 1080 Ti", "NVIDIA", P)]
    [InlineData("NVIDIA GeForce MX450", "NVIDIA", P)]
    [InlineData("NVIDIA GeForce GT 1030", "NVIDIA", P)]
    [InlineData("Quadro P2000", "NVIDIA", P)]
    [InlineData("Quadro M2000M", "NVIDIA", P)]
    [InlineData("AMD Radeon RX 580 Series", "AMD", P)]
    [InlineData("AMD Radeon RX 6500 XT", "AMD", P)]
    [InlineData("AMD Radeon RX 5500M", "AMD", P)]
    [InlineData("AMD Radeon RX 6600 XT (RADV NAVI23)", "AMD", Q)]
    [InlineData("AMD Radeon RX 6650M", "AMD", Q)]
    [InlineData("AMD Radeon RX 7900 XTX", "AMD", Q)]
    [InlineData("AMD Radeon RX 9070", "AMD", Q)]
    [InlineData("AMD Radeon RX Vega 56", "AMD", P)]
    [InlineData("Intel(R) Arc(TM) A770 Graphics", "Intel", Q)]
    [InlineData("Intel(R) Arc(TM) B580 Graphics", "Intel", Q)]
    [InlineData("Intel(R) Arc(TM) A380 Graphics", "Intel", P)]
    [InlineData("Some Future GPU 9000", "Unknown", P)] // not recognised
    public void DiscreteCardsByName(string name, string vendor, RendererChoice want) =>
        Assert.Equal(want, RendererAuto.Pick(name, AdapterKind.Discrete, vendor));

    [Theory]
    [InlineData(AdapterKind.Integrated)]
    [InlineData(AdapterKind.Other)]
    [InlineData(AdapterKind.Virtual)]
    [InlineData(AdapterKind.Cpu)]
    public void NotDiscreteIsPerformanceWhateverTheName(AdapterKind kind) =>
        Assert.Equal(P, RendererAuto.Pick("NVIDIA GeForce RTX 4090", kind, "NVIDIA"));

    [Fact]
    public void IntegratedNamesArePerformance()
    {
        Assert.Equal(P, RendererAuto.Pick("AMD Radeon Graphics (RADV RENOIR)", AdapterKind.Integrated, "AMD"));
        Assert.Equal(P, RendererAuto.Pick("llvmpipe (LLVM 17.0.6, 256 bits)", AdapterKind.Cpu, "Mesa"));
    }
}
