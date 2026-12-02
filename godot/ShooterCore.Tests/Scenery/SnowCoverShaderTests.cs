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
        return Directory.GetFiles(dir, "*.gdshader").Where(f => { var t = File.ReadAllText(f); return t.Contains("snow_mix") || t.Contains("snow_glaze"); }).ToArray();
    }

    [Fact]
    public void Every_shader_that_mixes_snow_includes_it_and_is_embedded()
    {
        var covered = CoveredShaders(out var dir);
        Assert.True(covered.Length >= 5, "flat_map, ground_tex_map, props_tree_cut, pack_tree and road_map take the snow");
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

    [Fact]
    public void Roads_take_an_icy_glaze_not_white_snow_driven_by_the_same_global()
    {
        var root = RepoRoot();
        var dir = Path.Combine(root, "godot", "MapLoader", "Shaders");
        var road = File.ReadAllText(Path.Combine(dir, "road_map.gdshader"));
        Assert.Contains("// @include snow_cover", road);
        Assert.Contains("snow_glaze(COLOR.rgb, cover)", road);
        Assert.DoesNotContain("snow_mix", road);   // never the white of the other ground
        Assert.Contains("ROUGHNESS = mix(1.0, GLAZE_ROUGHNESS, gloss)", road);
        var inc = File.ReadAllText(Path.Combine(dir, "snow_cover.gdshaderinc"));
        // zero cover is zero glaze: the road, fully rough, no specular, as it was
        Assert.Contains("smoothstep(0.55, 0.85, up) * snow_cover * GLAZE_MAX", inc);
        Assert.Contains("mix(albedo, GLAZE_ALBEDO, cover)", inc);
        // the road shows through: the glaze takes at most 60 % of its colour
        Assert.Contains("const float GLAZE_MAX = 0.6;", inc);
        // the node "roads" gets the glaze material, and the shader ships in the assembly
        var snow = File.ReadAllText(Path.Combine(root, "godot", "MapLoader", "Core", "MapLoader.Snow.cs"));
        Assert.Contains("const string RoadsNode = \"roads\";", snow);
        Assert.Contains("if (baseName == RoadsNode) return RoadGlazeMaterial();", snow);
        Assert.Contains("Shaders/road_map.gdshader", File.ReadAllText(Path.Combine(dir, "..", "MapLoader.csproj")));
    }
}
