using Godot;
using Drycastle.MapLoader.Trees;

namespace Drycastle.MapLoader.Shaders;

/// <summary>
/// Snow on the ground while it snows (Weather, #514, GLOSSARY "Snow"): one global shader parameter, <c>snow_cover</c> (0..1), that the map's covered shaders
/// (snow_cover.gdshaderinc: flat_map, ground_tex_map, props_tree_cut, pack_tree) read to turn up-facing surfaces white. The client sets it every frame from the
/// level of its snow sky (<c>DayNightCycle.Snow</c>, eased in and out with the phase); 0 draws the map as it was. Declared at run time like <c>tree_cut</c> (no project
/// lists it, so the shooter and the viewer share it); every shader that reads it must be made after <see cref="EnsureGlobal"/> (<see cref="TreeCutShaders.Load"/> does).
/// </summary>
public static class SnowCover
{
    const string Param = "snow_cover";
    static bool _added;
    static float _level;

    /// <summary>Declares the parameter (once per process), at the level last given.</summary>
    internal static void EnsureGlobal()
    {
        if (_added) return;
        _added = true;
        RenderingServer.GlobalShaderParameterAdd(Param, RenderingServer.GlobalShaderParameterType.Float, _level);
    }

    /// <summary>The line of a shader (outside this assembly) that stands for the snow code: replaced by it, after a <c>#define SNOW_COVER</c> the shader can test.</summary>
    public const string Marker = "// @snow_cover";

    /// <summary>
    /// <paramref name="source"/> with the snow code spliced in at its <see cref="Marker"/> line (a new shader; the global is declared first), or <paramref name="source"/> itself
    /// when it has none. For the shooter's own shaders (house_destruction), which cannot include a file of this assembly.
    /// </summary>
    public static Shader Splice(Shader source)
    {
        if (!source.Code.Contains(Marker, StringComparison.Ordinal)) return source;
        EnsureGlobal();
        return new Shader { Code = source.Code.Replace(Marker, "#define SNOW_COVER\n" + TreeCutShaders.ReadEmbedded("snow_cover.gdshaderinc")) };
    }

    /// <summary>The snow cover now, 0..1 (0 when it is not snowing). Cheap to call every frame: the server is told only when it changes.</summary>
    public static void Set(float level)
    {
        level = Mathf.Clamp(level, 0f, 1f);
        if (Mathf.IsEqualApprox(level, _level) && (level > 0f || _level == 0f)) return;
        _level = level;
        if (_added) RenderingServer.GlobalShaderParameterSet(Param, level);
    }
}
