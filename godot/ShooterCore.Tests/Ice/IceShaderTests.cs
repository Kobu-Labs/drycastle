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
    public void A_fade_below_1_discards_by_dither()
    {
        var s = Shader();
        Assert.Contains("uniform float fade", s);
        Assert.Contains("discard;", s);
    }

    [Fact]
    public void The_ice_is_never_covered_with_snow_it_reads_no_snow_cover()
    {
        var s = Shader();
        Assert.DoesNotContain("snow_cover", s);
        Assert.DoesNotContain("snow_mix", s);
        Assert.DoesNotContain("snow_glaze", s);
        Assert.DoesNotContain("frost", s);   // no white grain on the top either
    }

    [Fact]
    public void The_tone_follows_the_depth_the_mesher_puts_in_the_vertex_colour_and_the_top_is_glossy()
    {
        var s = Shader();
        Assert.Contains("COLOR.r", s);                                   // IceMeshData.Beds
        Assert.Contains("uniform vec4 shallow_colour", s);
        Assert.Contains("uniform vec4 deep_colour", s);
        Assert.Contains("uniform vec4 edge_colour", s);                  // the cut sides are lighter, cyan
        Assert.Contains("mix(shallow_colour.rgb, deep_colour.rgb,", s);
        Assert.Matches(new Regex(@"0\.05\b"), s);                         // top roughness: low
        Assert.Contains("INV_VIEW_MATRIX", s);                           // the inner layer shifts with the view
        Assert.Contains("detail_range", s);                              // bubbles and cracks fade with distance
    }

    [Fact]
    public void The_shader_reads_the_vertex_colour_as_the_mesh_data_writes_it()
    {
        // the red channel is 1 - depth / DepthScaleM; the ice shader's tone curve is made for a scale of 3 m (0.04..0.5 of it: 0.12 m to 1.5 m)
        Assert.Equal(3f, Drycastle.ShooterCore.Ice.IceConsts.DepthScaleM);
        Assert.Contains("smoothstep(0.04, 0.5, 1.0 - shallow", Shader());
    }
}
