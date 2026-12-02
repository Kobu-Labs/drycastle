using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Drycastle.ShooterCore.Tests.Scenery;

/// <summary>The ground snow (#514) is shader text the game compiles at run time: keep its wiring honest (an include that is not spliced in, or a shader not shipped, only fails in the game).</summary>
public class SnowCoverShaderTests
{
    static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "GLOSSARY.md"))) return d.FullName;
        throw new InvalidOperationException("GLOSSARY.md not found above the test output folder");
    }

    static string[] CoveredShaders(out string dir)
    {
        dir = Path.Combine(RepoRoot(), "godot", "MapLoader", "Shaders");
        return Directory.GetFiles(dir, "*.gdshader").Where(f => File.ReadAllText(f).Contains("snow_mix")).ToArray();
    }

    [Fact]
    public void Every_shader_that_mixes_snow_includes_it_and_is_embedded()
    {
        var covered = CoveredShaders(out var dir);
        Assert.True(covered.Length >= 4, "flat_map, ground_tex_map, props_tree_cut and pack_tree take the snow");
        var csproj = File.ReadAllText(Path.Combine(dir, "..", "MapLoader.csproj"));
        Assert.Contains("Shaders/snow_cover.gdshaderinc", csproj);
        foreach (var file in covered)
        {
            Assert.Contains("// @include snow_cover", File.ReadAllText(file));
            Assert.Contains($"Shaders/{Path.GetFileName(file)}", csproj);
        }
    }

    [Fact]
    public void The_damaged_house_shader_takes_the_snow_code_at_its_marker_and_still_stands_alone()
    {
        var shader = File.ReadAllText(Path.Combine(RepoRoot(), "godot", "shooter", "shaders", "house_destruction.gdshader"));
        Assert.Contains("\n// @snow_cover\n", shader);  // SnowCover.Marker
        Assert.Contains("#ifdef SNOW_COVER", shader);     // without the splice it draws as before
        Assert.Contains("snow_mix_above(COLOR.rgb, world_normal.y, world_pos.y)", shader);
        var inc = File.ReadAllText(Path.Combine(RepoRoot(), "godot", "MapLoader", "Shaders", "snow_cover.gdshaderinc"));
        Assert.Contains("uniform float snow_min_y", inc);
        Assert.Contains("step(snow_min_y, world_y)", inc);
        Assert.DoesNotContain("// @snow_cover", inc); // a marker inside the code would be spliced into itself
    }

    [Fact]
    public void Snow_is_nothing_at_zero_cover_and_water_is_left_alone()
    {
        var dir = Path.Combine(RepoRoot(), "godot", "MapLoader", "Shaders");
        var inc = File.ReadAllText(Path.Combine(dir, "snow_cover.gdshaderinc"));
        Assert.Contains("global uniform float snow_cover;", inc);
        // mix(a, b, k * snow_cover): snow_cover = 0 returns the albedo untouched
        Assert.Contains("smoothstep(0.55, 0.85, up) * snow_cover", inc);
        Assert.DoesNotContain("snow_cover", File.ReadAllText(Path.Combine(dir, "..", "Waters", "water_surface.gdshader")));
    }
}
