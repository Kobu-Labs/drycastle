using Godot;
using Drycastle.Shooter.Bunkers;
using Drycastle.ShooterCore.Buildings;
using Drycastle.ShooterCore.Bunkers;
using Drycastle.ShooterCore.Mining;
using Drycastle.ShooterCore.Churches;
using Drycastle.ShooterCore.Plantation;
using Drycastle.ShooterCore.Scenery;
using Drycastle.ShooterCore.Soccer;
using NVec3 = System.Numerics.Vector3;

namespace Drycastle.Shooter.Net.Server.Terrain;

/// <summary>
/// What the map's baked files say about areas, each read on first use: the bunker rooms that shelter from a blast and the ladders (#224, ADR 0009), the candidate points inside every zone
/// kind (zone_points.json, ADR 0022: the Bigfoot and Scud events and the wildlife take them) and the zone polygons (zone_polygons.json: the plantation). A missing or broken file is logged and counts as none.
/// </summary>
internal sealed class MapAreas
{
    readonly Drycastle.MapLoader.MapLoader? _map;
    readonly Func<ChurchShell?> _church;
    readonly Random _rng;
    Shelters? _shelters;
    ZonePoints? _points;
    ZonePolygons? _polygons;
    IReadOnlyList<MineralNodeSpec>? _mineralNodes;

    readonly string _mapDir;
    IReadOnlyList<NVec3>? _houseSpots;

    public MapAreas(Drycastle.MapLoader.MapLoader? map, Func<ChurchShell?> church, Random rng, string mapDir) { _map = map; _church = church; _rng = rng; _mapDir = mapDir; }

    /// <summary>A spot in each hollow house of the map (interiors.json), where the round's opal can stand. None without a map or the file.</summary>
    public IReadOnlyList<NVec3> HouseSpots
    {
        get
        {
            if (_houseSpots != null) return _houseSpots;
            var path = Path.Combine(_mapDir, "interiors.json");
            return _houseSpots = HouseRooms.SpotsOrNone(_map != null && File.Exists(path) ? File.ReadAllText(path) : null, m => GD.PrintErr($"server: {m}; no opal"));
        }
    }

    /// <summary>The bunker rooms of the map and the church's. Empty without a map or a bunkers.json.</summary>
    public Shelters Shelters
    {
        get
        {
            if (_shelters != null) return _shelters;
            _shelters = Shelters.FromJsonOrEmpty(_map?.BunkersJson, m => GD.PrintErr($"server: {m}; bunkers give no shelter from blasts and no ladders"))
                .WithLadders(ObjectLadders.Of(_map)) // the ladders of the placed objects (hunter outposts, #372)
                .WithChurch(_church()); // the nave and the chancel shelter like a bunker room (ADR 0019)
            if (_shelters.Rooms.Count > 0) GD.Print($"server: {_shelters.Rooms.Count} bunker and church rooms shelter from blasts");
            return _shelters;
        }
    }

    /// <summary>The ladders of the map, given to every body the server simulates so it climbs as the client predicts.</summary>
    public Ladders Ladders => Shelters.Ladders;

    /// <summary>The baked points of the map. Empty without a map or the file; a broken, old or newer file counts as none.</summary>
    public ZonePoints ZonePoints
    {
        get
        {
            if (_points != null) return _points;
            _points = ZonePoints.FromJsonOrEmpty(_map?.ZonePointsJson, m => GD.PrintErr($"server: {m}; there are no zone points"));
            if (_points != ZonePoints.Empty) GD.Print("server: zone points loaded");
            return _points;
        }
    }

    /// <summary>The static mineral nodes of the map (mineral_nodes.json), in Godot ground axes. None without a map or the file; a broken file counts as none.</summary>
    /// <summary>The soccer pitches the map names (soccer_pitch.json, edits.json soccer_pitches); the Soccer event plays on the first.</summary>
    public IReadOnlyList<Pitch> SoccerPitches => _soccerPitches ??= SoccerPitchFile.FromJsonOrEmpty(_map?.SoccerPitchJson, m => GD.PrintErr($"server: {m}"));
    IReadOnlyList<Pitch>? _soccerPitches;

    public IReadOnlyList<MineralNodeSpec> MineralNodes =>
        _mineralNodes ??= MineralNodeFile.FromJsonOrEmpty(_map?.MineralNodesJson, m => GD.PrintErr($"server: {m}; there are no static mineral nodes"));

    /// <summary>The map's zone polygons. Empty without a map or the file; a broken or other-version file counts as none.</summary>
    public ZonePolygons ZonePolygons
    {
        get
        {
            if (_polygons != null) return _polygons;
            _polygons = ZonePolygons.FromJsonOrEmpty(_map?.ZonePolygonsJson, m => GD.PrintErr($"server: {m}; there are no zone polygons"));
            if (_polygons.Has(PlantationRules.Kind)) GD.Print($"server: plantation: {_polygons.Rings(PlantationRules.Kind).Count} outline(s)");
            return _polygons;
        }
    }

    /// <summary>
    /// A random point where an event may spawn: a candidate point baked inside the zones of the kind named after the event (<c>"bigfoot"</c>), drawn with the server's random generator.
    /// In Godot ground axes (x east, y the terrain height there, z = -north); the height is the build's, so a caller that needs the ground under a moving body snaps to the live terrain.
    /// Null when there is no such point (no zone of the kind in this map's build): the caller refuses to start the event.
    /// </summary>
    public NVec3? PickEventSpawn(string eventName) => ZonePoints.Pick(eventName, _rng);
}
