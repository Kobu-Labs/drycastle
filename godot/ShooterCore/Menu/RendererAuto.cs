using System.Text.RegularExpressions;

namespace Drycastle.ShooterCore.Menu;

/// <summary>The graphics adapter's kind, same order as Godot's RenderingDevice.DeviceType (the client casts it).</summary>
public enum AdapterKind { Other, Integrated, Discrete, Virtual, Cpu }

/// <summary>Settings > Graphics > Renderer, same order as the client's GameSettings.Renderer index (Auto has no rendering method of its own).</summary>
public enum RendererChoice { Quality, Performance, Auto }

/// <summary>
/// What the Auto renderer picks for a graphics card (#446): Performance (Mobile) for integrated, virtual, software and unknown adapters and for weak
/// or old discrete cards, Quality (Forward+) for the discrete cards known to carry it. Measured: NVIDIA T1200 Laptop 9.8 ms GPU per frame under
/// Forward+ vs 5.5 ms under Mobile; RTX 4050 Laptop 3.2 ms under Forward+.
/// </summary>
public static class RendererAuto
{
    /// <summary>Discrete cards by "vendor name", first match wins; a card no line matches is not known to carry Forward+: Performance.</summary>
    static readonly (string Pattern, RendererChoice Pick)[] Cards =
    {
        (@"\bGTX\b", RendererChoice.Performance),                                   // GeForce GTX, all (900 to 16xx)
        (@"\bMX\s?\d{3}", RendererChoice.Performance),                              // GeForce MX laptop chips
        (@"\bGT\s?\d{3,4}", RendererChoice.Performance),                            // GeForce GT 7xx / 10xx
        (@"(NVIDIA|Quadro).*\b[TPKM]\d{3,4}", RendererChoice.Performance),           // Quadro T / P / K / M series (T1200 Laptop measured)
        (@"\bRTX\s?20[0-5]0|\bRTX\s?20\d0\b.*\b(Laptop|Mobile|Max-Q)", RendererChoice.Performance), // RTX 20 below xx60, and RTX 20 laptops
        (@"\bRTX\s?20[6-8]0", RendererChoice.Quality),                               // RTX 2060-2080 desktop
        (@"\bRTX\s?[345]0\d0", RendererChoice.Quality),                             // RTX 30 / 40 / 50 (RTX 4050 Laptop measured)
        (@"\bRX\s?(5[05]00|6[45]00)(?!\d)", RendererChoice.Performance),            // Radeon RX 5500, 6400, 6500
        (@"\bRX\s?[45]\d0(?!\d)", RendererChoice.Performance),                     // Radeon RX 4xx / 5xx
        (@"\bRX\s?(6[6-9]\d0|[7-9]\d{3})(?!\d)", RendererChoice.Quality),         // Radeon RX 6600 and up, 7000, 9000
        (@"Radeon(\(TM\))?\s+Graphics|\bVega\b", RendererChoice.Performance),     // Radeon Graphics / Vega: integrated
        (@"\bArc\b.*\b(A7\d0|B[5-9]\d0)", RendererChoice.Quality),                // Intel Arc A7xx, B5xx and up; every other Intel stays Performance
    };

    /// <summary>Quality or Performance (never Auto) for the adapter Godot reports (RenderingServer.GetVideoAdapterName / Type / Vendor).</summary>
    public static RendererChoice Pick(string name, AdapterKind kind, string vendor)
    {
        if (kind != AdapterKind.Discrete) return RendererChoice.Performance; // integrated, virtual, software (llvmpipe) and unknown
        var card = $"{vendor} {name}";
        foreach (var (pattern, pick) in Cards)
            if (Regex.IsMatch(card, pattern, RegexOptions.IgnoreCase)) return pick;
        return RendererChoice.Performance;
    }
}
