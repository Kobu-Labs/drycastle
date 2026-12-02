using System.Text.Json;
using Godot;
using Drycastle.MapLoader.Trees;

namespace Drycastle.MapLoader;

/// <summary>
/// Which map materials take the snow cover (#514, GLOSSARY "Snow", <see cref="Shaders.SnowCover"/>). Covered: the flat vertex-colour material of the terrain, the
/// buildings' outsides and the props (<see cref="SnowFlatMaterial"/>, the baked trees' <c>props_tree_cut</c> and the pack trees), the opaque ground textures of the detail
/// patches (<see cref="GroundSnowMaterial"/>), and the roofs of the buildings with a room inside (<see cref="RoofMaterial"/>). The roads (the node "roads": every highway ribbon, footpaths too) do not go white: they take an icy glaze,
/// the road's colour mixed toward a pale blue-grey and shinier (<see cref="RoadGlazeMaterial"/>, road_map.gdshader). Not covered, they keep their StandardMaterial3D:
/// water and ice (own shaders), glass panes, the textured fences and walls, and placed objects.
/// A hollow house (interiors.json) or an enterable landmark (bunkers, church, office, garage) has floors that face up like a roof does, so its material carries
/// <c>snow_min_y</c>, the height of its ceiling: only what is above it (the roof; an outside wall faces sideways) turns white, the floor, the sills and the stairs under it stay clear.
/// </summary>
public sealed partial class MapLoader
{
    /// <summary>How far under the ceiling a roof still counts (a flat roof's top is the ceiling's height, give or take the float).</summary>
    const float RoofMarginM = 0.05f;
    /// <summary>The garage's snow starts this far above its bay floor (garage.json): under its low roof edge, over anything inside that faces up.</summary>
    const float GarageRoofAboveFloorM = 2.0f;
    /// <summary>A threshold nothing reaches: the building has a room but the file gave no height, so nothing of it is covered rather than its floors.</summary>
    const float NoSnowY = 1.0e6f;
    /// <summary>The snow_min_y of a material that covers everything.</summary>
    const float EverywhereY = -1.0e6f;

    static Shader? _snowFlatShader;
    static ShaderMaterial? _snowFlat;
    static readonly Dictionary<float, ShaderMaterial> _roofMaterials = new();
    static readonly Dictionary<string, ShaderMaterial?> _groundSnow = new();
    // The ceiling (map z, metres) less the margin: of each hollow house by building id, of each landmark by parcel id.
    readonly Dictionary<string, float> _houseCeilings = new(), _parcelCeilings = new();

    /// <summary>The chunk node that holds the roads (pipeline export `roads`): all highway ribbons.</summary>
    const string RoadsNode = "roads";
    static ShaderMaterial? _roadGlaze;

    static Shader SnowFlatShader() => _snowFlatShader ??= TreeCutShaders.Load("flat_map.gdshader");

    /// <summary>The shared flat colour material with the snow cover: <see cref="FlatMaterial"/>'s look (shader flat_map) and snow on what faces up.</summary>
    static ShaderMaterial SnowFlatMaterial() => _snowFlat ??= new ShaderMaterial { Shader = SnowFlatShader() };

    /// <summary>The flat material of a building whose floors must stay clear: <see cref="SnowFlatMaterial"/> that covers only what is above <paramref name="worldY"/>. One per height.</summary>
    ShaderMaterial RoofMaterial(float worldY)
    {
        if (_roofMaterials.TryGetValue(worldY, out var m)) return m;
        m = new ShaderMaterial { Shader = SnowFlatShader() };
        m.SetShaderParameter("snow_min_y", worldY);
        return _roofMaterials[worldY] = m;
    }

    /// <summary>The roads' material: <see cref="FlatMaterial"/>'s look, and while it snows an icy glaze (the road showing through, shinier) instead of white snow.</summary>
    static ShaderMaterial RoadGlazeMaterial() => _roadGlaze ??= new ShaderMaterial { Shader = TreeCutShaders.Load("road_map.gdshader") };

    /// <summary>The map's height in the world (the map root is at the origin in the game; the viewer may move it).</summary>
    float WorldY(float mapZ) => mapZ + Root.Position.Y;

    /// <summary>
    /// The flat material for a hollow house's grid or any other (a fence wall's: the plain snow one), as the voxel cut faces and the damaged house's shader want it:
    /// the same roof height as the house's own mesh (house destruction, <c>house_&lt;id&gt;_cut</c>).
    /// </summary>
    public Material HouseFlatMaterial(string buildingId) => _houseCeilings.TryGetValue(buildingId, out var y) ? RoofMaterial(WorldY(y)) : SnowFlatMaterial();

    /// <summary>The world height under which a hollow house is not covered by snow (its ceiling), or a very low one when it has no room (fence walls): for the damaged house's shader.</summary>
    public float HouseSnowMinY(string buildingId) => _houseCeilings.TryGetValue(buildingId, out var y) ? WorldY(y) : EverywhereY;

    /// <summary>The material of a flat node by what it is: a hollow house's or an enterable landmark's visual (its roof), a glass pane (none), the roads (the glaze), anything else (all of it).</summary>
    Material SnowMaterialOf(string baseName)
    {
        if (HouseId(baseName, HouseVisual) is { } bid && _houseCeilings.TryGetValue(bid, out var house)) return RoofMaterial(WorldY(house));
        const string prefix = "parcel_", suffix = "_visual";
        if (baseName.StartsWith(prefix, StringComparison.Ordinal) && baseName.EndsWith(suffix, StringComparison.Ordinal)
            && _parcelCeilings.TryGetValue(baseName[prefix.Length..^suffix.Length], out var parcel)) return RoofMaterial(WorldY(parcel));
        if (baseName == RoadsNode) return RoadGlazeMaterial();
        return baseName.StartsWith("window_", StringComparison.Ordinal) ? FlatMaterial() : SnowFlatMaterial();
    }

    /// <summary>
    /// The snow-covered twin of a library texture's material: the same image times the vertex colour, drawn by ground_tex_map. Null when the texture is unknown or
    /// cut-out (alpha-tested: wire, pickets), which keep <see cref="TextureMaterial"/>.
    /// </summary>
    ShaderMaterial? GroundSnowMaterial(string id)
    {
        if (TextureMaterial(id) is not { AlbedoTexture: { } albedo } std || std.Transparency != BaseMaterial3D.TransparencyEnum.Disabled) return null;
        var key = albedo.GetRid().Id.ToString();
        if (_groundSnow.TryGetValue(key, out var cached)) return cached;
        var mat = new ShaderMaterial { Shader = TreeCutShaders.Load("ground_tex_map.gdshader") };
        mat.SetShaderParameter("albedo_tex", albedo);
        return _groundSnow[key] = mat;
    }

    /// <summary>
    /// Reads where each building's ceiling is, from the map's own files: interiors.json (<c>ceiling_z</c> of each hollow house), bunkers.json (the top of the highest floor),
    /// church.json (the lowest room top: the nave stands higher than the aisles, whose roofs are lower than its ceiling), urad.json (the lowest <c>volume</c> ceiling) and garage.json (the bay's floor plus <see cref="GarageRoofAboveFloorM"/>, not its ceiling).
    /// The z are the map's (as terrain.json), which is the world's y here.
    /// </summary>
    void ReadCeilings(string mapDir)
    {
        _houseCeilings.Clear();
        _parcelCeilings.Clear();
        using (var doc = ReadJson(mapDir, "interiors.json"))
            if (doc?.RootElement.TryGetProperty("houses", out var houses) == true && houses.ValueKind == JsonValueKind.Array)
                foreach (var h in houses.EnumerateArray())
                    if (h.TryGetProperty("id", out var id) && id.GetString() is { } bid && Num(h, "ceiling_z") is { } z) _houseCeilings[bid] = z - RoofMarginM;
        using (var doc = ReadJson(mapDir, "bunkers.json"))
            if (doc?.RootElement.TryGetProperty("bunkers", out var bunkers) == true && bunkers.ValueKind == JsonValueKind.Array)
                foreach (var b in bunkers.EnumerateArray())
                    Landmark(b, b.TryGetProperty("floors", out var f) && f.ValueKind == JsonValueKind.Array ? f.EnumerateArray().Select(x => Num(x, "z1")).Where(z => z != null).Max() : null);
        using (var doc = ReadJson(mapDir, "church.json"))
            if (doc != null) Landmark(doc.RootElement, Heights(doc.RootElement, "rooms", "z1").Min());
        using (var doc = ReadJson(mapDir, "urad.json"))
            if (doc != null) Landmark(doc.RootElement, Heights(doc.RootElement, "volume", "ceiling_z").Min());
        using (var doc = ReadJson(mapDir, "garage.json"))
            // the bay's lean-to roof comes down below its ceiling (the ceiling follows the roof's underside), so the ceiling would leave a quarter of the roof bare; the mesh has
            // nothing facing up between the floor and the roof's low edge (about 3 m up), so the threshold is the floor plus 2 m: the whole roof is white, the floor is not
            if (doc != null) Landmark(doc.RootElement, doc.RootElement.TryGetProperty("bay", out var bay) && Num(bay, "floor_z") is { } floor ? floor + GarageRoofAboveFloorM : null, 0f);
    }

    void Landmark(JsonElement e, float? ceiling, float margin = RoofMarginM)
    {
        if (!e.TryGetProperty("parcel", out var p) || p.GetString() is not { } parcel) return;
        _parcelCeilings[parcel] = ceiling is { } z ? z - margin : NoSnowY;
    }

    static IEnumerable<float?> Heights(JsonElement e, string list, string key)
        => e.TryGetProperty(list, out var l) && l.ValueKind == JsonValueKind.Array ? l.EnumerateArray().Select(x => Num(x, key)).Where(z => z != null) : Enumerable.Empty<float?>();

    static float? Num(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetSingle() : null;

    JsonDocument? ReadJson(string mapDir, string file)
    {
        var path = Path.Combine(mapDir, file);
        if (!File.Exists(path)) return null;
        try { return JsonDocument.Parse(File.ReadAllBytes(path)); }
        catch (JsonException e) { Warn($"{file}: {e.Message}; its buildings are not covered by snow"); return null; }
    }
}
