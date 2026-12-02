using System.Collections.Concurrent;
using Godot;
using Drycastle.ShooterCore.Buildings.Destruction;
using Drycastle.ShooterCore.Ice;
using NVec3 = System.Numerics.Vector3;

namespace Drycastle.Shooter.Ice;

/// <summary>
/// The look of the ice sheet (docs/ice.md, #513): an opaque greedy voxel mesh per tile, from <see cref="IceMesher.Surface(IceSheet, IceTile, CellBox, List{Quad})"/> (no
/// faces between solid cells, across tile borders too), with the <c>ice.gdshader</c> material. The structure is <see cref="IceColliders"/>': each tile (256 x 256 cells)
/// is cut into 4 x 4 chunks of 64 cells (16 m), a chunk is a MeshInstance3D with its own ArrayMesh, and nothing here but handing a finished mesh to the renderer is on the
/// main thread. A changed tile (<see cref="Mark"/>) is meshed on a worker at most once every <see cref="RebuildEveryS"/> seconds, nearest the camera first, a chunk whose faces
/// did not change is not uploaded again, and finished chunks are uploaded within <see cref="ApplyBudgetMs"/> a frame, the old mesh standing until the new one replaces it in the
/// same call (no frame without ice). A tile a carve touched (<see cref="Urgent"/>) is rebuilt after <see cref="UrgentEveryS"/>, so the shards and the hole agree.
/// Cells grow and melt as cells appearing and disappearing (solid at once, ADR 0048); no ice chunk is drawn beyond <see cref="IceConsts.DrawDistanceM"/> (visibility range, dithered over <see cref="IceConsts.DrawFadeM"/>), and never any blending.
/// </summary>
public sealed class IceRender : IDisposable
{
    /// <summary>A tile is rebuilt at most this often (s), as the colliders.</summary>
    public const double RebuildEveryS = IceColliders.RebuildEveryS;
    /// <summary>A tile a carve touched is rebuilt this soon (s).</summary>
    public const double UrgentEveryS = 0.15;
    /// <summary>The main thread uploads finished meshes for at most this long a frame (ms); the rest wait.</summary>
    const double ApplyBudgetMs = 1.5;
    /// <summary>Tiles on the worker or waiting to be uploaded at once: the rest wait their turn, so the nearest go first.</summary>
    const int MaxInFlight = 6;
    const int Side = 4;
    const int Chunks = Side * Side;
    const int ChunkCells = IceConsts.TileCells / Side;
    const string ShaderPath = "res://shaders/ice.gdshader";

    sealed record Built(int Chunk, uint Hash, Vector3[] Vertices, Vector3[] Normals, Color[] Colors, int[] Indices);

    readonly IceSheet _sheet;
    readonly Node3D _root;
    readonly ShaderMaterial _material;
    readonly MeshInstance3D?[] _nodes;
    readonly uint[] _hashes;
    readonly double[] _builtAt;
    readonly bool[] _dirty, _urgent, _inFlight;
    readonly List<int> _dirtyList = [];
    int _flying;
    readonly BlockingCollection<int> _jobs = [];
    readonly ConcurrentQueue<(int Tile, Built[] Chunks)> _done = new();
    readonly Queue<(int Tile, Built Chunk)> _ready = new();

    /// <summary>The ice shader (the slab's material; the shard pool shares it). It reads no global: the ice is not covered with snow.</summary>
    public static Shader LoadShader() => GD.Load<Shader>(ShaderPath);

    public IceRender(IceSheet sheet, Node3D parent)
    {
        _sheet = sheet;
        var n = sheet.Tiles.Count;
        _nodes = new MeshInstance3D?[n * Chunks];
        _hashes = new uint[n * Chunks];
        _builtAt = new double[n];
        Array.Fill(_builtAt, double.NegativeInfinity);
        _dirty = new bool[n]; _urgent = new bool[n]; _inFlight = new bool[n];
        _material = new ShaderMaterial { Shader = LoadShader() };
        _root = new Node3D { Name = "IceMesh" };
        parent.AddChild(_root);
        new Thread(Work) { Name = "ice meshes", IsBackground = true }.Start();
    }

    /// <summary>The tile's cells changed: its mesh is rebuilt in time.</summary>
    public void Mark(int tile)
    {
        if (_dirty[tile]) return;
        _dirty[tile] = true;
        _dirtyList.Add(tile);
    }

    /// <summary>A carve took cells of the tile: it is rebuilt soon (<see cref="UrgentEveryS"/>), not in a second.</summary>
    public void Urgent(int tile)
    {
        _urgent[tile] = true;
        Mark(tile);
    }

    /// <summary>Every tile (a round reset, leaving a server).</summary>
    public void MarkAll() { for (var t = 0; t < _dirty.Length; t++) Mark(t); }

    /// <summary>Tiles waiting for a mesh or for their turn (chunks waiting to be uploaded count one each).</summary>
    public int Pending => _dirtyList.Count + _done.Count + _ready.Count + _flying;

    /// <summary>
    /// Every frame, main thread: uploads the finished chunks (within the budget) and sends the tiles that are due to the worker, a carved one first, then the nearest to
    /// <paramref name="focus"/> (map local, Godot axes: the camera). <paramref name="now"/> is a monotonic clock in seconds.
    /// </summary>
    public void Process(double now, Vector3 focus)
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        while (true)
        {
            if (_ready.Count == 0)
            {
                if (!_done.TryDequeue(out var r)) break;
                _inFlight[r.Tile] = false;
                _flying--;
                foreach (var c in r.Chunks) if (c.Hash != _hashes[r.Tile * Chunks + c.Chunk]) _ready.Enqueue((r.Tile, c));
                continue;
            }
            var (tile, chunk) = _ready.Dequeue();
            Set(tile, chunk);
            if (System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds >= ApplyBudgetMs) break;
        }
        while (_flying < MaxInFlight && _dirtyList.Count > 0)
        {
            var pick = -1;
            var best = double.MaxValue;
            for (var k = 0; k < _dirtyList.Count; k++)
            {
                var t = _dirtyList[k];
                if (_inFlight[t] || now - _builtAt[t] < (_urgent[t] ? UrgentEveryS : RebuildEveryS)) continue;
                var tile = _sheet.Tiles[t];
                var dx = (tile.Tx + 0.5f) * IceConsts.TileM - focus.X;
                var dz = -(tile.Ty + 0.5f) * IceConsts.TileM - focus.Z;
                var d = dx * dx + dz * dz - (_urgent[t] ? 1e12 : 0);   // a carved tile before any other
                if (d < best) { best = d; pick = k; }
            }
            if (pick < 0) break;
            var tp = _dirtyList[pick];
            _dirty[tp] = false;         // before the worker reads the cells: a change after it marks the tile again
            _urgent[tp] = false;
            _builtAt[tp] = now;
            _inFlight[tp] = true;
            _flying++;
            _dirtyList.RemoveAt(pick);
            _jobs.Add(tp);
        }
    }

    void Set(int tile, Built b)
    {
        var i = tile * Chunks + b.Chunk;
        _hashes[i] = b.Hash;
        var node = _nodes[i];
        if (b.Vertices.Length == 0)
        {
            if (node != null) { ((ArrayMesh)node.Mesh).ClearSurfaces(); node.Visible = false; }
            return;
        }
        if (node == null)
        {
            node = _nodes[i] = new MeshInstance3D
            {
                Name = $"ice{tile}_{b.Chunk}", Mesh = new ArrayMesh(), MaterialOverride = _material,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                VisibilityRangeEnd = IceConsts.DrawDistanceM, VisibilityRangeEndMargin = IceConsts.DrawFadeM,
                VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self,   // dither on the opaque ice, no blending (docs/ice.md)
            };
            _root.AddChild(node);
        }
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = b.Vertices;
        arrays[(int)Mesh.ArrayType.Normal] = b.Normals;
        arrays[(int)Mesh.ArrayType.Color] = b.Colors;   // red: how near the bed is (the depth under the ice), the shader's tone
        arrays[(int)Mesh.ArrayType.Index] = b.Indices;
        var mesh = (ArrayMesh)node.Mesh;
        mesh.ClearSurfaces();       // the old surface goes and the new one comes in this one call: the renderer never sees the chunk empty
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        node.Visible = true;
    }

    void Work()
    {
        var quads = new List<Quad>();
        var data = new IceMeshData();
        foreach (var t in _jobs.GetConsumingEnumerable())
        {
            var tile = _sheet.Tiles[t];
            var built = new Built[Chunks];
            for (var c = 0; c < Chunks; c++)
            {
                try
                {
                    int cx = c % Side * ChunkCells, cy = c / Side * ChunkCells;
                    quads.Clear(); data.Clear();
                    IceMesher.Surface(_sheet, tile, new CellBox(cx, cy, 0, cx + ChunkCells, cy + ChunkCells, 1), quads);
                    data.Add(tile.Grid, quads, tile.Body);
                    built[c] = new Built(c, data.Hash(), V(data.Positions), V(data.Normals), C(data.Beds), data.Indices.ToArray());
                }
                catch (Exception e)
                {
                    GD.PrintErr($"ice: mesh of tile {t} chunk {c}: {e.Message}");
                    built[c] = new Built(c, 0, [], [], [], []);
                }
            }
            _done.Enqueue((t, built));
        }
    }

    static Vector3[] V(List<NVec3> l)
    {
        var a = new Vector3[l.Count];
        for (var i = 0; i < a.Length; i++) a[i] = new Vector3(l[i].X, l[i].Y, l[i].Z);
        return a;
    }

    static Color[] C(List<float> beds)
    {
        var a = new Color[beds.Count];
        for (var i = 0; i < a.Length; i++) a[i] = new Color(beds[i], 0f, 0f, 1f);
        return a;
    }

    public void Dispose()
    {
        _jobs.CompleteAdding();
        if (GodotObject.IsInstanceValid(_root)) _root.QueueFree();
    }
}
