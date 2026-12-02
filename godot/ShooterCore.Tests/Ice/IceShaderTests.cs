using System.Text.RegularExpressions;
using Xunit;

namespace Drycastle.ShooterCore.Tests.Ice;

/// <summary>The ice shader's contract in text (docs/ice.md, #513): opaque (never a blend, so no flicker against the water), dithered by discard, ready for the snow cover.</summary>
public class IceShaderTests
{
    static string Shader()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, "godot", "shooter", "shaders", "ice.gdshader");
            if (File.Exists(p)) return File.ReadAllText(p);
        }
        throw new FileNotFoundException("godot/shooter/shaders/ice.gdshader");
    }

    [Fact]
    public void The_ice_is_opaque_it_never_writes_alpha_or_blends()
    {
        var s = Shader();
        Assert.DoesNotMatch(new Regex(@"\bALPHA\b"), s);
        Assert.DoesNotMatch(new Regex(@"\bALPHA_[A-Z_]+\b"), s);
        Assert.DoesNotContain("blend_mix", s);
        Assert.DoesNotContain("blend_add", s);
        Assert.DoesNotContain("TRANSMITTANCE", s);
        Assert.Contains("depth_draw_opaque", s);
    }

    [Fact]
    public void A_fade_below_1_discards_by_dither_and_the_snow_cover_is_a_uniform_for_the_514_merge()
    {
        var s = Shader();
        Assert.Contains("uniform float fade", s);
        Assert.Contains("discard;", s);
        Assert.Contains("uniform float snow_cover", s);   // #514 declares the global of this name; this stays 0 until the merge swaps the line
        Assert.Contains("TODO(#514)", s);
        Assert.DoesNotContain("global uniform", s.Replace("`global uniform float snow_cover;`", ""));   // the global is not declared here
    }
}
