using System.Text.Json;
using System.Threading.Tasks;
using Godot;
using Drycastle.MapLoader.Core;
using Drycastle.MapLoader.Ground;

namespace Drycastle.MapLoader;

/// <summary>
/// Shared runtime loader for the Drycastle base map. Loads a map folder (manifest.json,
/// parcels.json, spawns.json, roads.json, chunks/*.glb) with Godot's runtime glTF importer,
/// turns collision meshes into static trimesh colliders and supports parcel replacement.
/// Node names in a chunk: parcel_&lt;ID&gt;_visual / _collision (buildings), parcel_&lt;ID&gt;_props /
/// _props_collision (fences and trees of that parcel), parcel_&lt;ID&gt;_props_tex_&lt;texture&gt; (its textured
/// fence parts, see MapLoader.Textures.cs), terrain, terrain_collision, roads, and
/// props / props_collision (items without a parcel, e.g. OSM trees).
/// Independent of any mod. Axes: map x east, y north; Godot x east, y up, z = -north.
/// </summary>
public sealed partial class MapLoader
{
    readonly Dictionary<string, ParcelInfo> _parcels = new();
    readonly List<SpawnPoint> _spawns = new();
    readonly Dictionary<string, Node3D> _chunkRoots = new();
    readonly Dictionary<string, Node3D> _visuals = new();
    readonly Dictionary<string, List<CollisionShape3D>> _shapes = new();
    // Per-parcel fences and trees (parcel_<ID>_props / parcel_<ID>_props_collision), by parcel ID.
    // Kept for the later runtime swap of one parcel's props; ReplaceParcel leaves them alone.
    readonly Dictionary<string, MeshInstance3D> _propsVisuals = new();
    readonly Dictionary<string, List<CollisionShape3D>> _propsShapes = new();
    // Chunk-level props_collision shapes (fences and trees of no parcel) by chunk (ix, iy).
    readonly Dictionary<(int X, int Y), List<CollisionShape3D>> _chunkPropsShapes = new();
    readonly Dictionary<string, Node3D> _replacements = new();
    readonly List<(Vector3[] faces, Aabb box)> _terrain = new();
    readonly List<MeshInstance3D> _terrainVisuals = new();
    float _meanTerrainY = float.NaN;

    /// <summary>Root of everything the loader created. Add it to the scene tree.</summary>
    public Node3D Root { get; } = new() { Name = "Map" };
    public string MapVersion { get; private set; } = "";
    /// <summary>FNV-1a of manifest.json, which names every chunk's hash: the identity of this map build (Hello and the join check, E-06). 0 before a load.</summary>
    public ulong BuildHash { get; private set; }
    public string RoadsJson { get; private set; } = "";
    /// <summary>Contents of water.json (empty when the map has no water file); parsed by the shooter (ShooterCore.Water).</summary>
    public string WaterJson { get; private set; } = "";
    /// <summary>Forgets the text of trees.json and water.json (8 and 3 MB on the village) once the load has read it: the shooter, which parses water.json itself; the viewer reads WaterJson after the load and does not call this.</summary>
    public void DropLoadOnlyJson() { TreesJson = ""; WaterJson = ""; }
    /// <summary>Contents of windows.json, the glass panes of the detailed buildings (empty when the map has none); parsed by the shooter (ShooterCore.MapGlass).</summary>
    public string WindowsJson { get; private set; } = "";
    /// <summary>Contents of bunkers.json, the rooms of the enterable bunkers (empty when the map has none); parsed by the shooter (ShooterCore.Shelters).</summary>
    public string BunkersJson { get; private set; } = "";
    /// <summary>Origin of the local frame in S-JTSK (EPSG:5514) metres (east, north), from parcels.json (map 0.4.0+); null for older maps.</summary>
    public (double X, double Y)? OriginEpsg5514 { get; private set; }
    /// <summary>The ground types a patch can be given (name, "#rrggbb" of its terrain colour) as of the build: not the ones a rule makes, not water; from parcels.json `ground_types`, empty for older maps. The editor lists the current ones through <see cref="GroundTypeTable"/> and the edits.</summary>
    public IReadOnlyList<(string Name, string Colour)> GroundTypes { get; private set; } = Array.Empty<(string, string)>();
    /// <summary>Every ground type of the map (those of rules.yaml, then the user's own) as written by the last build; empty for maps without `ground_types`.</summary>
    public IReadOnlyList<MapGroundType> GroundTypeTable { get; private set; } = Array.Empty<MapGroundType>();
    /// <summary>The type of the ground no other type claims (parcels.json `ground_default`); "" for older maps.</summary>
    public string GroundDefault { get; private set; } = "";
    /// <summary>The shipped settings of each detail recipe without its clutter tables, as JSON by recipe name (parcels.json `ground_recipes`); what a ground type's `detail` is laid over. Empty for older maps.</summary>
    public IReadOnlyDictionary<string, string> GroundRecipes { get; private set; } = new Dictionary<string, string>();
    /// <summary>Rule values (fence and tree defaults) from the manifest (map 0.4.0+); null for older maps.</summary>
    public EditDefaults? EditDefaults { get; private set; }
    public LoadStats Stats { get; } = new();
    /// <summary>
    /// Counts changes to the physics of the map (placed objects, parcel and props swaps, patches). A cached ray result
    /// is valid only for the version it was cast in.
    /// </summary>
    public int GeometryVersion { get; private set; }
    /// <summary>Records a change of the map's physics; called by every method that adds or removes colliders.</summary>
    void GeometryChanged() => GeometryVersion++;
    /// <summary>Per-parcel props visuals and colliders by parcel ID (for the runtime props swap).</summary>
    public IReadOnlyDictionary<string, MeshInstance3D> PropsVisuals => _propsVisuals;
    /// <summary>The building visual of a parcel (parcel_&lt;ID&gt;_visual); null when it has none.</summary>
    public Node3D? ParcelVisual(string parcelId) => _visuals.GetValueOrDefault(parcelId);
    public IReadOnlyDictionary<string, List<CollisionShape3D>> PropsShapes => _propsShapes;
    /// <summary>The chunk-level props_collision shapes (props of no parcel) by chunk (ix, iy of chunk_&lt;ix&gt;_&lt;iy&gt;).</summary>
    public IReadOnlyDictionary<(int X, int Y), List<CollisionShape3D>> ChunkPropsShapes => _chunkPropsShapes;
    public IReadOnlyDictionary<string, ParcelInfo> Parcels => _parcels;
    public IReadOnlyList<SpawnPoint> SpawnPoints => _spawns;
    /// <summary>Point lookup over the parcel polygons (valid after Load).</summary>
    public ParcelIndex ParcelIndex { get; private set; } = new(Array.Empty<ParcelInfo>());

    /// <summary>The parcel containing the ground point (Godot x, z); null when none.</summary>
    public ParcelInfo? ParcelAt(float x, float z) => ParcelIndex.At(x, z);

    /// <summary>
    /// Headless (server) load: only the collision meshes and the data the server reads are kept. Visual nodes are freed
    /// as they load (no materials, no triangle count, no patch or props visuals), and placed objects get no model.
    /// Set before <see cref="LoadSteps"/>. The bodies of the <c>_collision</c> nodes stay, they are their children.
    /// </summary>
    public bool CollisionOnly { get; set; }

    /// <summary>Load a map folder. The path is an OS path, not res://. Throws on failure.</summary>
    public void Load(string mapDir)
    {
        foreach (var _ in LoadSteps(mapDir)) { }
    }

    /// <summary>
    /// Load a map folder in steps: yields the fraction done (0..1) after each chunk and each later phase, so a caller can draw a frame
    /// between steps. Each step still blocks, but the longest is one chunk. Throws on failure, from the enumeration.
    /// </summary>
    public IEnumerable<float> LoadSteps(string mapDir)
    {
        var t0 = Time.GetTicksMsec();
        mapDir = Path.GetFullPath(mapDir);
        _mapDir = mapDir;
        Waiting = false;
        if (!Directory.Exists(mapDir)) throw new DirectoryNotFoundException(mapDir);

        var tPre0 = LoadTimers.Start();
        var manifestBytes = File.ReadAllBytes(Path.Combine(mapDir, "manifest.json"));
        BuildHash = Drycastle.ShooterCore.Net.Wire.Fnv1a64(manifestBytes);
        using var manifest = JsonDocument.Parse(manifestBytes);
        MapVersion = manifest.RootElement.GetProperty("map_version").GetString() ?? "";
        if (manifest.RootElement.TryGetProperty("edit_defaults", out var ed)) EditDefaults = EditDefaults.Read(ed);
        var tAhead = LoadTimers.Start();
        if (Ahead?.Files is { } files0)
        {
            foreach (var w in WaitFor(files0, 0f)) yield return w;
            files0.GetAwaiter().GetResult(); // a worker's exception is thrown here
        }
        else ReadMapFiles(mapDir, manifest.RootElement);
        tAhead = LoadTimers.Lap("pre.files", tAhead);
        if (Ahead is not { PackPlanned: true }) PlanPackTrees(); // before the chunks: decides whether their props meshes get the tree-cut material
        tAhead = LoadTimers.Lap("pre.plan_pack_trees", tAhead);
        if (Ahead != null && !CollisionOnly) // the models of the placed objects and of the pack trees are parsed on a worker while the chunks load
            PrefetchObjectModels(manifest.RootElement.TryGetProperty("files", out var pf) && pf.TryGetProperty("objects", out var po) && po.GetString() is { } pof ? Path.Combine(mapDir, pof) : "", PackModelPaths());
        LoadTimers.Lap("pre.prefetch_models", tAhead);
        LoadTimers.Lap("pre.read_json", tPre0);
        yield return 0.03f;

        var tPhase = Time.GetTicksMsec();
        var chunks = manifest.RootElement.GetProperty("chunks");
        var total = Math.Max(1, chunks.GetArrayLength());
        var done = 0;
        foreach (var c in chunks.EnumerateArray())
        {
            var file = Path.Combine(mapDir, c.GetProperty("file").GetString()!);
            var ix = c.GetProperty("index")[0].GetInt32();
            var iy = c.GetProperty("index")[1].GetInt32();
            var at = 0.03f + 0.82f * done / total;
            PreparedChunk prepared;
            if (Ahead?.Chunks.TryGetValue(file, out var tcs) == true)
            {
                var ready = tcs.Task;
                foreach (var w in WaitFor(ready, at)) yield return w;
                prepared = ready.GetAwaiter().GetResult(); // a worker's exception is thrown here
            }
            else prepared = PrepareChunk(file, CollisionOnly, MergeChunkMeshes);
            AddChunk(prepared, new Vector2I(ix, iy), VisualTriangles(c));
            yield return 0.03f + 0.82f * ++done / total;
        }
        var tChunks = Time.GetTicksMsec();
        var rim = _rimJob = StartRim(); // on a worker, while the rest loads
        // after the chunks, so each tree's bodies go under its chunk
        foreach (var f in BuildTreeColliderSteps()) yield return 0.85f + 0.07f * f;
        foreach (var f in BuildGroundObjectColliderSteps(mapDir, manifest.RootElement)) yield return 0.92f + 0.005f * f; // map 0.13.0+
        var tTrees = Time.GetTicksMsec();
        if (manifest.RootElement.TryGetProperty("files", out var files)
            && files.TryGetProperty("objects", out var objFile) && objFile.GetString() is { } of)
            foreach (var f in LoadObjectSteps(Path.Combine(mapDir, of))) yield return 0.92f + 0.05f * f;
        var tObjects = Time.GetTicksMsec();
        SetSoccerPitches(Drycastle.ShooterCore.Soccer.SoccerPitchFile.FromJsonOrEmpty(SoccerPitchJson, m => GD.Print($"map: {m}"))); // after the terrain they stand on
        foreach (var f in BuildClutterSteps(mapDir, manifest.RootElement)) yield return 0.97f + 0.01f * f;
        foreach (var f in BuildCropSteps(mapDir, manifest.RootElement)) yield return 0.98f + 0.01f * f;
        foreach (var f in LoadPackModelSteps()) yield return 0.98f + 0.01f * f;
        var tPack = LoadTimers.Start(); InitPackTrees(); LoadTimers.Lap("packtrees.init", tPack);
        var tClutter = Time.GetTicksMsec();
        yield return 0.99f;
        foreach (var w in AttachCropSheets()) yield return 0.99f;
        if (rim != null)
        {
            foreach (var w in WaitFor(rim, 0.99f)) yield return w;
            var tB = LoadTimers.Start(); ApplyRim(rim.GetAwaiter().GetResult()); LoadTimers.Lap("boundary.apply", tB);
        }
        foreach (var w in CropBalesSteps(mapDir, manifest.RootElement)) yield return 0.99f; // the field's hay bales, for the server's bale fire (#331)
        _prefetch = null;
        Stats.LoadSeconds = (Time.GetTicksMsec() - t0) / 1000.0;
        GD.Print($"map load phases: chunks {(tChunks - tPhase) / 1000.0:F1}s, trees {(tTrees - tChunks) / 1000.0:F1}s, objects {(tObjects - tTrees) / 1000.0:F1}s, clutter {(tClutter - tObjects) / 1000.0:F1}s, boundary {(Time.GetTicksMsec() - tClutter) / 1000.0:F1}s");
        if (MergeChunkMeshes) GD.Print($"map merge: {string.Join(", ", MergeCounts.Select(kv => $"{kv.Key} {kv.Value}"))}"); // MapLoader.Merge.cs (#441)
        yield return 1f;
    }

    /// <summary>
    /// The map's small files (parcels, spawns, lamps, roads, patches, water, trees, windows, bunkers, zones) into the loader's fields; touches
    /// no node, so a prefetch runs it on a worker thread while the main thread does other things.
    /// </summary>
    void ReadMapFiles(string mapDir, JsonElement manifest)
    {
        ReadParcels(Path.Combine(mapDir, "parcels.json"));
        ParcelIndex = new ParcelIndex(_parcels.Values);
        ReadSpawns(Path.Combine(mapDir, "spawns.json"));
        _lamps.Clear();
        var lamps = Path.Combine(mapDir, "lamps.json");
        if (File.Exists(lamps)) ReadLamps(lamps); // map 0.5.0+
        var roads = Path.Combine(mapDir, "roads.json");
        if (File.Exists(roads)) RoadsJson = File.ReadAllText(roads); // no consumer in v1
        var patchesFile = Path.Combine(mapDir, "patches.json");
        ReadPatchPaint(File.Exists(patchesFile) ? patchesFile : null);
        var water = Path.Combine(mapDir, "water.json");
        WaterJson = File.Exists(water) ? File.ReadAllText(water) : "";
        var trees = Path.Combine(mapDir, "trees.json");
        TreesJson = File.Exists(trees) ? File.ReadAllText(trees) : ""; // map 0.6.0+
        var windows = Path.Combine(mapDir, "windows.json");
        WindowsJson = File.Exists(windows) ? File.ReadAllText(windows) : ""; // only maps with hand-described building detail have it
        var bunkers = Path.Combine(mapDir, "bunkers.json");
        BunkersJson = File.Exists(bunkers) ? File.ReadAllText(bunkers) : ""; // only maps with an enterable bunker have it
        ReadCeilings(mapDir); // the buildings with a room inside: only their roofs take snow (#514)
        ReadZonePoints(mapDir, manifest); // only maps with a zone that has usable ground have the file
        ReadMineralNodes(mapDir, manifest); // only maps with a static mineral node have the file
        ReadSoccerPitch(mapDir, manifest); // only maps with a soccer pitch have the file
    }

    /// <summary>Invisible walls along the rim of the terrain (on by default). The exported terrain is a bounded, ragged patch while spawns, parcels and roads reach past it, so without a rim players walk off the edge and fall into the void.</summary>
    public bool BuildBoundary { get; set; } = true;
    /// <summary>Number of rim wall boxes built (0 without terrain).</summary>
    public int BoundaryWalls { get; private set; }
    const float RimCell = 1f, RimHeight = 24f;

    /// <summary>The box around the whole terrain (every chunk's collision mesh), or null without terrain. The terrain is a ragged patch inside it.</summary>
    public Aabb? TerrainBox
    {
        get
        {
            if (_terrain.Count == 0) return null;
            var box = _terrain[0].box;
            foreach (var t in _terrain) box = box.Merge(t.box);
            return box;
        }
    }

    /// <summary>The running rim plan (kept so <see cref="StopPrefetch"/> can wait for it).</summary>
    Task<RimPlan>? _rimJob;

    /// <summary>The rim walls as boxes (size, centre) and the indices of the spawn points within a capsule's reach of the rim.</summary>
    sealed record RimPlan(List<(Vector3 Size, Vector3 Centre)> Boxes, List<int> DropSpawns);

    /// <summary>Plans the rim on a worker thread (the terrain grid is built here, on the main thread, first); null without a rim to build.</summary>
    Task<RimPlan>? StartRim()
    {
        if (!BuildBoundary || TerrainBox is not { } box) return null;
        var ground = GroundHeightSnapshot();
        var spawns = _spawns.Select(s => s.Position).ToArray();
        return Task.Run(() => { var t = LoadTimers.Start(); var plan = PlanRim(box, ground, spawns); LoadTimers.Lap("worker.rim_plan", t); return plan; });
    }

    /// <summary>Pure: the rim of the terrain that <paramref name="groundHeight"/> covers (NaN = not covered), on a 1 m grid over <paramref name="box"/>.</summary>
    static RimPlan PlanRim(Aabb box, Func<float, float, float> groundHeight, Vector3[] spawns)
    {
        int x0 = (int)Mathf.Floor(box.Position.X / RimCell) - 1, x1 = (int)Mathf.Ceil(box.End.X / RimCell) + 1;
        int z0 = (int)Mathf.Floor(box.Position.Z / RimCell) - 1, z1 = (int)Mathf.Ceil(box.End.Z / RimCell) + 1;
        int w = x1 - x0 + 1, h = z1 - z0 + 1;
        var ground = new float[w * h];
        for (var i = 0; i < w; i++)
            for (var j = 0; j < h; j++)
                ground[i * h + j] = groundHeight((x0 + i + 0.5f) * RimCell, (z0 + j + 0.5f) * RimCell);
        bool Covered(int i, int j) => i >= 0 && j >= 0 && i < w && j < h && !float.IsNaN(ground[i * h + j]);

        // an empty cell touching a covered one becomes a wall cell; runs of them along an axis merge into one box
        var wall = new bool[w * h];
        var wallY = new float[w * h];
        for (var i = 0; i < w; i++)
            for (var j = 0; j < h; j++)
            {
                if (Covered(i, j)) continue;
                var gy = float.NaN;
                for (var di = -1; di <= 1 && float.IsNaN(gy); di++)
                    for (var dj = -1; dj <= 1; dj++)
                        if ((di != 0 || dj != 0) && Covered(i + di, j + dj)) { gy = ground[(i + di) * h + j + dj]; break; }
                if (float.IsNaN(gy)) continue;
                wall[i * h + j] = true; wallY[i * h + j] = gy;
            }
        var boxes = new List<(Vector3, Vector3)>();
        for (var j = 0; j < h; j++)
            for (var i = 0; i < w; i++)
            {
                if (!wall[i * h + j]) continue;
                var e = i;
                while (e + 1 < w && wall[(e + 1) * h + j]) e++;
                var yMin = float.MaxValue;
                for (var k = i; k <= e; k++) { yMin = Mathf.Min(yMin, wallY[k * h + j]); wall[k * h + j] = false; }
                var len = (e - i + 1) * RimCell;
                boxes.Add((new Vector3(len, RimHeight + 20f, RimCell), new Vector3((x0 + i) * RimCell + len / 2, yMin - 20f + (RimHeight + 20f) / 2, (z0 + j + 0.5f) * RimCell)));
            }
        // a spawn within the capsule's reach of the rim would start inside a wall: drop those
        var drop = new List<int>();
        for (var s = 0; s < spawns.Length; s++)
            for (var k = 0; k < 8; k++)
            {
                var a = k * Mathf.Tau / 8;
                if (float.IsNaN(groundHeight(spawns[s].X + Mathf.Cos(a) * 2f, spawns[s].Z + Mathf.Sin(a) * 2f))) { drop.Add(s); break; }
            }
        return new RimPlan(boxes, drop);
    }

    void ApplyRim(RimPlan plan)
    {
        var body = new StaticBody3D { Name = "TerrainRim" };
        foreach (var (size, centre) in plan.Boxes)
            body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size }, Position = centre });
        Root.AddChild(body);
        BoundaryWalls = plan.Boxes.Count;
        for (var k = plan.DropSpawns.Count - 1; k >= 0; k--) _spawns.RemoveAt(plan.DropSpawns[k]);
        if (plan.DropSpawns.Count > 0) GD.Print($"map: dropped {plan.DropSpawns.Count} spawn points within 2 m of the terrain rim");
    }

    /// <summary>Ground patch paint (patches.json) for the minimap, in ID order (the higher ID paints last): ring in ground (x, z) metres and colour.</summary>
    public IReadOnlyList<PatchPaint> PatchPaints => _patchPaints;
    /// <summary>The visible terrain meshes (one per chunk file, vertex colours = the ground's colour; identity transforms), for the maps' top-down colour. Empty on a collision-only load.</summary>
    public IReadOnlyList<MeshInstance3D> TerrainVisuals => _terrainVisuals;
    readonly List<PatchPaint> _patchPaints = new();

    void ReadPatchPaint(string? path)
    {
        _patchPaints.Clear();
        if (path == null) return;
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        foreach (var r in doc.RootElement.GetProperty("patches").EnumerateArray())
        {
            var c = r.GetProperty("colour");
            var ring = r.GetProperty("ring").EnumerateArray().Select(p => new Vector2(p[0].GetSingle(), -p[1].GetSingle())).ToArray();
            if (ring.Length < 3) continue;
            _patchPaints.Add(new PatchPaint(r.GetProperty("id").GetString() ?? "", new Color(c[0].GetInt32() / 255f, c[1].GetInt32() / 255f, c[2].GetInt32() / 255f), ring, r.TryGetProperty("type", out var ty) && ty.ValueKind == JsonValueKind.String ? ty.GetString() ?? "" : ""));
        }
    }

    /// <summary>The zone kinds of the catalog in catalog order (parcels.json `zone_kinds`); empty for maps built before they were listed.</summary>
    public IReadOnlyList<ZoneKindInfo> ZoneKinds { get; private set; } = Array.Empty<ZoneKindInfo>();

    static List<ZoneKindInfo> ReadZoneKinds(JsonElement root)
    {
        var list = new List<ZoneKindInfo>();
        if (!root.TryGetProperty("zone_kinds", out var zk) || zk.ValueKind != JsonValueKind.Array) return list;
        foreach (var k in zk.EnumerateArray())
        {
            if (k.ValueKind != JsonValueKind.Object || !k.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String) continue;
            string Str(string key, string fallback) => k.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? fallback : fallback;
            List<string>? where = null;
            if (k.TryGetProperty("where_ground", out var wg) && wg.ValueKind == JsonValueKind.Array)
                where = wg.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList();
            var name = n.GetString()!;
            list.Add(new ZoneKindInfo(name, Str("label", name), Str("group", ""), Str("tint", "#808080"), where is { Count: > 0 } ? where : null));
        }
        return list;
    }

    /// <summary>Every ground area of the last build (empty for maps built before `ground_areas`).</summary>
    public IReadOnlyList<GroundAreaInfo> GroundAreas => _groundAreas;
    readonly List<GroundAreaInfo> _groundAreas = new();

    /// <summary>The rings of a GeoJSON Polygon or MultiPolygon in ground (x, z) metres, all parts in one list, and the area they enclose (holes subtracted).</summary>
    static List<Vector2[]> ReadRings(JsonElement poly, out float area)
    {
        var rings = new List<Vector2[]>();
        area = 0f;
        if (!poly.TryGetProperty("coordinates", out var coords)) return rings;
        var multi = poly.TryGetProperty("type", out var ty) && ty.GetString() == "MultiPolygon";
        foreach (var part in multi ? coords.EnumerateArray().ToList() : new List<JsonElement> { coords })
        {
            var i = 0;
            foreach (var r in part.EnumerateArray())
            {
                var ring = r.EnumerateArray().Select(c => new Vector2(c[0].GetSingle(), -c[1].GetSingle())).ToArray();
                rings.Add(ring);
                area += (i++ == 0 ? 1 : -1) * ParcelInfo.RingArea(ring);
            }
        }
        return rings;
    }

    void ReadParcels(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        if (doc.RootElement.TryGetProperty("origin_epsg5514", out var o) && o.ValueKind == JsonValueKind.Array && o.GetArrayLength() == 2)
            OriginEpsg5514 = (o[0].GetDouble(), o[1].GetDouble());
        if (doc.RootElement.TryGetProperty("ground_types", out var gt) && gt.ValueKind == JsonValueKind.Array)
        {
            var types = new List<(string, string)>();
            var table = new List<MapGroundType>();
            foreach (var t in gt.EnumerateArray())
            {
                if (!(t.TryGetProperty("name", out var n) && t.TryGetProperty("colour", out var c) && n.GetString() is { } name && c.GetString() is { } colour)) continue;
                var source = t.TryGetProperty("source", out var so) ? so.GetString() ?? "" : "";
                var water = t.TryGetProperty("water", out var w) && w.ValueKind == JsonValueKind.True;
                var custom = t.TryGetProperty("custom", out var cu) && cu.ValueKind == JsonValueKind.True;
                var rules = t.TryGetProperty("rules", out var ru) && ru.ValueKind == JsonValueKind.Object ? ru.GetRawText() : null;
                if (source != "rule" && !water) types.Add((name, colour));
                table.Add(new MapGroundType(name, colour, custom, rules, source == ""));
            }
            GroundTypes = types;
            GroundTypeTable = table;
        }
        if (doc.RootElement.TryGetProperty("ground_default", out var gd) && gd.ValueKind == JsonValueKind.String) GroundDefault = gd.GetString() ?? "";
        if (doc.RootElement.TryGetProperty("ground_recipes", out var gr) && gr.ValueKind == JsonValueKind.Object)
            GroundRecipes = gr.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetRawText());
        ZoneKinds = ReadZoneKinds(doc.RootElement);
        _groundAreas.Clear();
        if (doc.RootElement.TryGetProperty("ground_areas", out var ga) && ga.ValueKind == JsonValueKind.Array)
            foreach (var a in ga.EnumerateArray())
            {
                if (!(a.TryGetProperty("id", out var gi) && a.TryGetProperty("kind", out var gk) && a.TryGetProperty("polygon", out var gp))) continue;
                var garings = ReadRings(gp, out var garea);
                if (garings.Count > 0) _groundAreas.Add(new GroundAreaInfo(gi.GetString() ?? "", gk.GetString() ?? "", garings, Mathf.Max(0f, garea)));
            }
        foreach (var p in doc.RootElement.GetProperty("parcels").EnumerateArray())
        {
            var id = p.GetProperty("id").GetString()!;
            var a = p.GetProperty("anchor");
            var ch = p.GetProperty("chunk");
            // a Polygon (rings: outer, then holes) or a MultiPolygon (one such list per part, e.g. a parcel cut down to
            // several buildings); the rings of all parts go in one list, which the even-odd point test handles
            var area = 0f;
            var rings = p.TryGetProperty("polygon", out var poly) ? ReadRings(poly, out area) : new List<Vector2[]>();
            var bounds = new Rect2();
            if (rings.Count > 0)
            {
                bounds = new Rect2(rings[0][0], Vector2.Zero);
                foreach (var ring in rings) foreach (var v in ring) bounds = bounds.Expand(v);
            }
            _parcels[id] = new ParcelInfo
            {
                Id = id,
                Kind = p.GetProperty("kind").GetString() ?? "",
                CadastralRef = p.GetProperty("cadastral_ref").GetString() ?? "",
                Chunk = new Vector2I(ch[0].GetInt32(), ch[1].GetInt32()),
                AnchorMap = new Vector2(a[0].GetSingle(), a[1].GetSingle()),
                Rings = rings,
                Bounds = bounds,
                AreaM2 = Mathf.Max(0f, area),
                BuildingIds = p.GetProperty("buildings").EnumerateArray()
                    .Select(b => b.ToString()).ToList(),
            };
        }
    }

    /// <summary>Spawn candidates this says yes to (Godot x, z) are left out: ground that has been built on since the map was (the mechanic garage's floor, #320). Set before loading.</summary>
    public Func<float, float, bool>? SpawnFilter { get; set; }

    void ReadSpawns(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        foreach (var s in doc.RootElement.GetProperty("spawns").EnumerateArray())
        {
            var ch = s.GetProperty("chunk");
            if (SpawnFilter?.Invoke(s.GetProperty("x").GetSingle(), -s.GetProperty("y").GetSingle()) == true) continue;
            _spawns.Add(new SpawnPoint
            {
                Id = s.GetProperty("id").GetString()!,
                Kind = s.GetProperty("kind").GetString() ?? "",
                Chunk = new Vector2I(ch[0].GetInt32(), ch[1].GetInt32()),
                Position = new Vector3(s.GetProperty("x").GetSingle(), s.GetProperty("z").GetSingle(),
                    -s.GetProperty("y").GetSingle()),
            });
        }
    }

    /// <summary>
    /// Puts a read chunk into the map (main thread): its node tree under chunk_X_Y, the bodies of its collision nodes, and the materials and
    /// registries of its visuals. <paramref name="triangles"/> is the chunk's visual triangle count from the manifest (a statistic).
    /// </summary>
    void AddChunk(PreparedChunk p, Vector2I index, int triangles)
    {
        var key = $"chunk_{index.X}_{index.Y}";
        var chunk = new Node3D { Name = key };
        chunk.AddChild(p.Scene);
        Root.AddChild(chunk);
        _chunkRoots[key] = chunk;
        Stats.ChunksLoaded++;
        foreach (var (node, faces) in p.Colliders) AttachCollider(node, node.Name.ToString(), faces);
        if (CollisionOnly) return;
        Stats.Triangles += triangles;
        foreach (var mi in Descendants(p.Scene).OfType<MeshInstance3D>().ToList())
        {
            if (mi.Mesh == null) continue;
            var name = mi.Name.ToString();
            // flat on the ground and covered by the terrain's own shadow: nothing visible to cast (and the merge keys on CastShadow)
            if (name.StartsWith("detail_patches") || name.StartsWith("roads")) mi.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
            if (UseDrawRanges && name.StartsWith("detail_patches")) SetAreaDrawRange(mi, Objects.DrawRangeRules.DetailPatchM); // ground detail fades out (the merge keys on it too)
            ApplyMaterial(mi, name);
            RegisterVisual(mi, name);
            if (p.MergeArrays == null) continue;
            CountMerge("visual nodes");
            if (!p.MergeArrays.ContainsKey(mi)) CountMerge("left: " + (MergeExcluded(name) ?? "not one triangle surface"));
        }
        if (p.MergeArrays != null)
        {
            MergeChunkVisuals(chunk, p.MergeArrays); // MapLoader.Merge.cs (#441)
            RegisterBakedTreeVisuals(chunk); // MapLoader.PackTrees.cs
        }
    }

    /// <summary>The visual triangles of a manifest chunk entry (its `triangles` without the collision meshes); 0 when the entry has none.</summary>
    static int VisualTriangles(JsonElement chunk)
    {
        var n = 0;
        if (chunk.TryGetProperty("triangles", out var tris) && tris.ValueKind == JsonValueKind.Object)
            foreach (var kv in tris.EnumerateObject())
                if (!kv.Name.EndsWith("collision") && kv.Value.TryGetInt32(out var c)) n += c;
        return n;
    }

    /// <summary>Remembers a chunk's visual node by its name: props, terrain, patch, house or parcel building.</summary>
    void RegisterVisual(MeshInstance3D mi, string name)
    {
        var (baseName, texture) = SplitTexNode(name);
        if (texture != null) RegisterPropsTex(baseName, texture, mi); // MapLoader.Textures.cs
        if (PropsParcelId(baseName) is { } propsId)
        {
            if (texture == null) _propsVisuals[propsId] = mi;
            else
            {
                if (!_propsTexVisuals.TryGetValue(propsId, out var tex)) _propsTexVisuals[propsId] = tex = new();
                tex.Add(mi);
            }
        }
        else if (name == "terrain")
        {
            _terrainVisuals.Add(mi);
        }
        else if (PatchId(name) is { } patchId)
        {
            RegisterBakedPatch(patchId, mi);
        }
        else if (RegisterHouseVisual(mi, name)) { } // house_<bid>_visual (MapLoader.Houses.cs)
        else if (name.StartsWith("parcel_") && name.EndsWith("_visual"))
        {
            var id = name["parcel_".Length..^"_visual".Length];
            _visuals[id] = mi;
            if (_parcels.TryGetValue(id, out var info)) info.HasModel = true;
        }
    }

    static IEnumerable<Node> Descendants(Node n)
    {
        foreach (var c in n.GetChildren())
        {
            yield return c;
            foreach (var d in Descendants(c)) yield return d;
        }
    }

    static bool HasCollisionDescendant(Node n)
        => Descendants(n).Any(d => d.Name.ToString().EndsWith("_collision"));

    static int TriangleCount(Mesh m)
    {
        var n = 0;
        for (var s = 0; s < m.GetSurfaceCount(); s++)
        {
            var arrays = m.SurfaceGetArrays(s);
            var idx = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
            n += idx.Length > 0 ? idx.Length / 3 : arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length / 3;
        }
        return n;
    }

    /// <summary>
    /// The one flat colour material every map mesh shares (vertex colours drive albedo, fully rough, no specular). Shared rather than
    /// built per node: the map has about a thousand visual nodes with identical parameters (#171, T2-20). Nothing mutates a chunk
    /// node's MaterialOverride, so one instance is safe.
    /// </summary>
    static StandardMaterial3D? _flatMaterial;

    /// <summary>Measurement only (shooter --perf-lambert, set before Load): Lambert diffuse and no specular on the flat material and the tree-cut shaders.</summary>
    public static bool PerfLambert { get; set; }

    /// <summary>Flat colour look: vertex colours drive albedo, fully rough, no specular.</summary>
    static void FixMaterials(MeshInstance3D mi) => mi.MaterialOverride = FlatMaterial();

    /// <summary>The shared flat colour material (see <see cref="_flatMaterial"/>).</summary>
    static StandardMaterial3D FlatMaterial() => _flatMaterial ??= new StandardMaterial3D
    {
        VertexColorUseAsAlbedo = true,
        VertexColorIsSrgb = true,
        AlbedoColor = Colors.White,
        Roughness = 1f,
        Metallic = 0f,
        MetallicSpecular = 0f,
        DiffuseMode = PerfLambert ? BaseMaterial3D.DiffuseModeEnum.Lambert : BaseMaterial3D.DiffuseModeEnum.Burley,
        SpecularMode = PerfLambert ? BaseMaterial3D.SpecularModeEnum.Disabled : BaseMaterial3D.SpecularModeEnum.SchlickGgx,
    };

    /// <summary>Static trimesh collider under the (hidden) collision mesh, its triangles read back from the mesh (a parcel-run fragment, a reloaded chunk). Dynamic ones (parcel swaps) are not registered.</summary>
    CollisionShape3D? BuildCollider(MeshInstance3D mi, string name, bool dynamic = false)
    {
        mi.Visible = false;
        if (mi.Mesh.CreateTrimeshShape() is not ConcavePolygonShape3D shape) return null;
        shape.BackfaceCollision = true;
        return AttachCollider(mi, name, shape, null, dynamic);
    }

    /// <summary>Static trimesh collider of a chunk's collision node, from the triangles read with the glTF (the node has no mesh).</summary>
    CollisionShape3D? AttachCollider(Node3D owner, string name, Vector3[] faces)
    {
        if (faces.Length < 3) return null;
        var shape = new ConcavePolygonShape3D { BackfaceCollision = true };
        shape.SetFaces(faces);
        return AttachCollider(owner, name, shape, faces, false);
    }

    CollisionShape3D AttachCollider(Node3D owner, string name, ConcavePolygonShape3D shape, Vector3[]? faces, bool dynamic)
    {
        var body = new StaticBody3D { Name = "Body" };
        var cs = new CollisionShape3D { Name = "Shape", Shape = shape };
        body.AddChild(cs);
        owner.AddChild(body);
        Stats.CollidersBuilt++;
        if (dynamic) return cs;

        if (RegisterHouseCollision(cs, name)) { } // house_<bid>_collision (MapLoader.Houses.cs): an ordinary collider, also kept by bid
        else if (name == "terrain_collision")
        {
            faces ??= shape.GetFaces();
            _terrain.Add((faces, FacesAabb(faces)));
            _terrainGrid = null;
        }
        else if (name == "props_collision" && ChunkOf(owner) is { } chunk)
        {
            if (!_chunkPropsShapes.TryGetValue(chunk, out var l)) _chunkPropsShapes[chunk] = l = new();
            l.Add(cs);
        }
        else if (name.StartsWith("parcel_") && name.EndsWith("_props_collision"))
        {
            var id = name["parcel_".Length..^"_props_collision".Length];
            if (!_propsShapes.TryGetValue(id, out var l)) _propsShapes[id] = l = new();
            l.Add(cs);
        }
        else if (name.StartsWith("parcel_") && name.EndsWith("_collision"))
        {
            var id = name["parcel_".Length..^"_collision".Length];
            if (!_shapes.TryGetValue(id, out var l)) _shapes[id] = l = new();
            l.Add(cs);
        }
        return cs;
    }

    /// <summary>The (ix, iy) of the chunk_&lt;ix&gt;_&lt;iy&gt; node above <paramref name="n"/>; null when there is none.</summary>
    static (int X, int Y)? ChunkOf(Node n)
    {
        for (var p = n.GetParent(); p != null; p = p.GetParent())
        {
            var s = p.Name.ToString();
            if (!s.StartsWith("chunk_")) continue;
            var parts = s.Split('_');
            if (parts.Length == 3 && int.TryParse(parts[1], out var x) && int.TryParse(parts[2], out var y)) return (x, y);
        }
        return null;
    }

    // Chunk nodes have identity transforms in the exported files; faces are used as-is.
    static Aabb FacesAabb(Vector3[] faces)
    {
        if (faces.Length == 0) return new Aabb();
        var min = faces[0]; var max = faces[0];
        foreach (var f in faces)
        {
            min = new Vector3(Mathf.Min(min.X, f.X), Mathf.Min(min.Y, f.Y), Mathf.Min(min.Z, f.Z));
            max = new Vector3(Mathf.Max(max.X, f.X), Mathf.Max(max.Y, f.Y), Mathf.Max(max.Z, f.Z));
        }
        return new Aabb(min, max - min);
    }

    const float TerrainCell = 8f;
    Dictionary<long, List<(int mesh, int tri)>>? _terrainGrid;

    static long CellKey(int cx, int cz) => ((long)cx << 32) ^ (uint)cz;

    /// <summary>
    /// The hash of a <see cref="CellKey"/>. The default hash of a long folds its halves together (cx xor cz), so the cells of a map, a few hundred each way,
    /// fell into a few hundred buckets and a lookup walked a chain of a hundred keys. This one mixes the bits; the keys and what they find are the same.
    /// </summary>
    sealed class CellKeys : IEqualityComparer<long>
    {
        public static readonly CellKeys Instance = new();
        public bool Equals(long a, long b) => a == b;
        public int GetHashCode(long key) => (int)(((ulong)key * 0x9E3779B97F4A7C15UL) >> 32);
    }

    // Triangles bucketed by 8 m cells so a height lookup tests a handful of triangles, not the whole mesh.
    void BuildTerrainGrid()
    {
        var tg = LoadTimers.Start();
        var grid = new Dictionary<long, List<(int, int)>>(CellKeys.Instance);
        for (var m = 0; m < _terrain.Count; m++)
        {
            var faces = _terrain[m].faces;
            for (var t = 0; t * 3 + 2 < faces.Length; t++)
            {
                var a = faces[t * 3]; var b = faces[t * 3 + 1]; var c = faces[t * 3 + 2];
                int x0 = (int)Mathf.Floor(Mathf.Min(a.X, Mathf.Min(b.X, c.X)) / TerrainCell);
                int x1 = (int)Mathf.Floor(Mathf.Max(a.X, Mathf.Max(b.X, c.X)) / TerrainCell);
                int z0 = (int)Mathf.Floor(Mathf.Min(a.Z, Mathf.Min(b.Z, c.Z)) / TerrainCell);
                int z1 = (int)Mathf.Floor(Mathf.Max(a.Z, Mathf.Max(b.Z, c.Z)) / TerrainCell);
                for (var x = x0; x <= x1; x++)
                    for (var z = z0; z <= z1; z++)
                    {
                        var k = CellKey(x, z);
                        if (!grid.TryGetValue(k, out var l)) grid[k] = l = new();
                        l.Add((m, t));
                    }
            }
        }
        LoadTimers.Lap("terrain.grid_build", tg);
        _terrainGrid = grid;
    }

    /// <summary>Terrain height at Godot (x, z), from the terrain collision mesh. NaN if not covered.</summary>
    public float GroundHeight(float x, float z)
    {
        if (_terrain.Count == 0) return float.NaN;
        if (_terrainGrid == null) BuildTerrainGrid();
        return TerrainHeight(_terrainGrid!, _terrain, x, z);
    }

    /// <summary>
    /// <see cref="GroundHeight"/> for a worker thread: the terrain as it is now (the grid built, the mesh list copied; both are only read from here on),
    /// so a map reload on the main thread cannot change it under the worker. Call on the main thread.
    /// </summary>
    Func<float, float, float> GroundHeightSnapshot()
    {
        if (_terrain.Count == 0) return static (_, _) => float.NaN;
        if (_terrainGrid == null) BuildTerrainGrid();
        var grid = _terrainGrid!; var terrain = _terrain.ToArray();
        return (x, z) => TerrainHeight(grid, terrain, x, z);
    }

    static float TerrainHeight(Dictionary<long, List<(int mesh, int tri)>> grid, IReadOnlyList<(Vector3[] faces, Aabb box)> terrain, float x, float z)
    {
        if (!grid.TryGetValue(CellKey((int)Mathf.Floor(x / TerrainCell), (int)Mathf.Floor(z / TerrainCell)), out var tris))
            return float.NaN;
        foreach (var (m, t) in tris)
        {
            var faces = terrain[m].faces;
            var a = faces[t * 3]; var b = faces[t * 3 + 1]; var c = faces[t * 3 + 2];
            var d = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
            if (Mathf.Abs(d) < 1e-9f) continue;
            var l1 = ((b.Z - c.Z) * (x - c.X) + (c.X - b.X) * (z - c.Z)) / d;
            var l2 = ((c.Z - a.Z) * (x - c.X) + (a.X - c.X) * (z - c.Z)) / d;
            var l3 = 1f - l1 - l2;
            const float e = -1e-4f;
            if (l1 >= e && l2 >= e && l3 >= e) return l1 * a.Y + l2 * b.Y + l3 * c.Y;
        }
        return float.NaN;
    }

    /// <summary>Mean terrain height over all terrain vertices (0 without terrain).</summary>
    public float MeanTerrainHeight
    {
        get
        {
            if (float.IsNaN(_meanTerrainY))
            {
                var ys = _terrain.SelectMany(t => t.faces).Select(f => f.Y).ToList();
                _meanTerrainY = ys.Count > 0 ? ys.Average() : 0f;
            }
            return _meanTerrainY;
        }
    }

    /// <summary>Terrain height at (x, z), or the mean terrain height where the terrain has no triangle.</summary>
    public float GroundHeightOrMean(float x, float z)
    {
        var h = GroundHeight(x, z);
        return float.IsNaN(h) ? MeanTerrainHeight : h;
    }

    float TerrainOrMean(float x, float z) => GroundHeightOrMean(x, z);

    /// <summary>Parcel anchor placed on the terrain, in Godot axes.</summary>
    public Vector3 AnchorOnTerrain(string parcelId)
    {
        var a = _parcels[parcelId].AnchorXZ;
        return new Vector3(a.X, TerrainOrMean(a.X, a.Z), a.Z);
    }

    public bool IsReplaced(string parcelId) => _replacements.ContainsKey(parcelId);

    /// <summary>
    /// Hide the parcel's visual node, disable its collision and instantiate the scene at the
    /// parcel anchor on the terrain. Returns the instance. A parcel replaced earlier is restored first.
    /// </summary>
    public Node3D ReplaceParcel(string parcelId, PackedScene scene)
    {
        if (!_parcels.TryGetValue(parcelId, out var info))
            throw new KeyNotFoundException($"unknown parcel {parcelId}");
        RestoreParcel(parcelId);
        GeometryChanged();
        if (_visuals.TryGetValue(parcelId, out var vis)) vis.Visible = false;
        if (_shapes.TryGetValue(parcelId, out var shapes))
            foreach (var s in shapes) s.SetDeferred(CollisionShape3D.PropertyName.Disabled, true);

        var inst = scene.Instantiate<Node3D>();
        inst.Name = $"replacement_{parcelId}";
        var chunkKey = $"chunk_{info.Chunk.X}_{info.Chunk.Y}";
        var parent = _chunkRoots.TryGetValue(chunkKey, out var cr) ? cr : Root;
        parent.AddChild(inst);
        inst.GlobalPosition = AnchorOnTerrain(parcelId);
        _replacements[parcelId] = inst;
        return inst;
    }

    /// <summary>Undo ReplaceParcel: free the replacement, show the visual, re-enable collision.</summary>
    public void RestoreParcel(string parcelId)
    {
        GeometryChanged();
        if (_replacements.Remove(parcelId, out var inst)) inst.QueueFree();
        if (_visuals.TryGetValue(parcelId, out var vis)) vis.Visible = true;
        if (_shapes.TryGetValue(parcelId, out var shapes))
            foreach (var s in shapes) s.SetDeferred(CollisionShape3D.PropertyName.Disabled, false);
    }

    /// <summary>Id of the parcel nearest (anchor distance in the ground plane) to p.</summary>
    public string? NearestParcel(Vector3 p, bool modelsOnly = false)
    {
        string? best = null; var bd = float.MaxValue;
        foreach (var pa in _parcels.Values)
        {
            if (modelsOnly && !pa.HasModel) continue;
            var d = new Vector2(pa.AnchorMap.X - p.X, -pa.AnchorMap.Y - p.Z).LengthSquared();
            if (d < bd) { bd = d; best = pa.Id; }
        }
        return best;
    }
}
