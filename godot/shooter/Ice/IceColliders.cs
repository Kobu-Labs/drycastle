using System.Collections.Concurrent;
using Godot;
using Drycastle.ShooterCore.Colliders;
using Drycastle.ShooterCore.Buildings.Destruction;
using Drycastle.ShooterCore.Ice;
using NVec3 = System.Numerics.Vector3;

namespace Drycastle.Shooter.Ice;

/// <summary>
/// The collision of the ice sheet (docs/ice.md, #512), one class for the server and every client: an intact cell is solid, so shots, vehicles and the movement of players
/// meet the same ice. One static body under the map root; each tile (256 x 256 cells) is cut into 4 x 4 chunks, each a trimesh of the faces of its live cells
/// (<see cref="IceMesher.Surface(IceSheet, IceTile, CellBox, List{Quad})"/>, backfaces solid, as the houses' columns). The village has 188 tiles and 2.9 M cells, and a freeze
/// changes all of them for a minute, so nothing here is done on the main thread beyond handing a finished mesh to the physics, a chunk at a time: a changed tile
/// (<see cref="Mark"/>) is meshed on a worker at most once every <see cref="RebuildEveryS"/> seconds, a chunk whose faces did not change is not set again, and the finished
/// meshes are set within a time budget a frame (<see cref="Process"/>), so the ice's collision may trail the cells by a second or two while a whole sheet is changing.
/// Rendering is <see cref="IceRender"/>'s (#513).
/// </summary>
public sealed class IceColliders : IDisposable
{
    /// <summary>A tile is rebuilt at most this often (s).</summary>
    public const double RebuildEveryS = 1.0;
    /// <summary>The main thread hands the physics finished meshes for at most this long a frame (ms); the rest wait for the next frame.</summary>
    const double ApplyBudgetMs = 1.5;
    const int Side = 4;
    const int Chunks = Side * Side;
    const int ChunkCells = IceConsts.TileCells / Side;

    sealed record Built(int Chunk, uint Hash, Vector3[] Faces);

    readonly IceSheet _sheet;
    readonly StaticBody3D _body;
    readonly CollisionShape3D?[] _shapes;
    readonly uint[] _hashes;
    readonly double[] _builtAt;
    readonly bool[] _dirty, _inFlight;
    readonly List<int> _dirtyList = [];
    readonly BlockingCollection<int> _jobs = [];
    readonly ConcurrentQueue<(int Tile, Built[] Chunks)> _done = new();
    /// <summary>Finished chunks waiting for the frame's budget: (tile, chunk).</summary>
    readonly Queue<(int Tile, Built Chunk)> _ready = new();

    public IceColliders(IceSheet sheet, Node3D parent)
    {
        _sheet = sheet;
        var n = sheet.Tiles.Count;
        _shapes = new CollisionShape3D?[n * Chunks];
        _hashes = new uint[n * Chunks];
        _builtAt = new double[n];
        Array.Fill(_builtAt, double.NegativeInfinity);
        _dirty = new bool[n]; _inFlight = new bool[n];
        _body = new StaticBody3D { Name = "IceBody", CollisionLayer = CollisionLayers.World, CollisionMask = 0 };
        parent.AddChild(_body);
        new Thread(Work) { Name = "ice colliders", IsBackground = true }.Start();
    }

    /// <summary>The tile's cells changed: its collider is rebuilt in time.</summary>
    public void Mark(int tile)
    {
        if (_dirty[tile]) return;
        _dirty[tile] = true;
        _dirtyList.Add(tile);
    }

    /// <summary>Every tile (a round reset, leaving a server).</summary>
    public void MarkAll() { for (var t = 0; t < _dirty.Length; t++) Mark(t); }

    /// <summary>Tiles waiting for a mesh or for their turn (chunks waiting to be set count one each).</summary>
    public int Pending => _dirtyList.Count + _done.Count + _ready.Count + _inFlight.Count(b => b);

    /// <summary>Every frame, main thread: sets the finished chunks (within the budget) and sends the tiles that are due to the worker. <paramref name="now"/> is a monotonic clock in seconds.</summary>
    public void Process(double now)
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        while (true)
        {
            if (_ready.Count == 0)
            {
                if (!_done.TryDequeue(out var r)) break;
                _inFlight[r.Tile] = false;
                _builtAt[r.Tile] = now;
                foreach (var c in r.Chunks) if (c.Hash != _hashes[r.Tile * Chunks + c.Chunk]) _ready.Enqueue((r.Tile, c));
                continue;
            }
            var (tile, chunk) = _ready.Dequeue();
            Set(tile, chunk);
            if (System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds >= ApplyBudgetMs) break;
        }
        for (var k = _dirtyList.Count - 1; k >= 0; k--)
        {
            var t = _dirtyList[k];
            if (_inFlight[t] || now - _builtAt[t] < RebuildEveryS) continue;
            _dirty[t] = false;      // before the worker reads the cells: a change after it marks the tile again
            _inFlight[t] = true;
            _dirtyList.RemoveAt(k);
            _jobs.Add(t);
        }
    }

    void Set(int tile, Built b)
    {
        var i = tile * Chunks + b.Chunk;
        _hashes[i] = b.Hash;
        var s = _shapes[i];
        if (b.Faces.Length == 0)
        {
            if (s != null) s.Disabled = true;
            return;
        }
        if (s == null)
        {
            s = _shapes[i] = new CollisionShape3D { Name = $"ice{tile}_{b.Chunk}", Shape = new ConcavePolygonShape3D { BackfaceCollision = true } };
            _body.AddChild(s);
        }
        ((ConcavePolygonShape3D)s.Shape).SetFaces(b.Faces);
        s.Disabled = false;
    }

    void Work()
    {
        var quads = new List<Quad>();
        var pos = new List<NVec3>();
        foreach (var t in _jobs.GetConsumingEnumerable())
        {
            var tile = _sheet.Tiles[t];
            var built = new Built[Chunks];
            for (var c = 0; c < Chunks; c++)
            {
                Vector3[] faces;
                try
                {
                    int cx = c % Side * ChunkCells, cy = c / Side * ChunkCells;
                    quads.Clear(); pos.Clear();
                    IceMesher.Surface(_sheet, tile, new CellBox(cx, cy, 0, cx + ChunkCells, cy + ChunkCells, 1), quads);
                    HouseFrame.Triangles(tile.Grid, quads, pos);
                    faces = new Vector3[pos.Count];
                    for (var i = 0; i < faces.Length; i++) faces[i] = new Vector3(pos[i].X, pos[i].Y, pos[i].Z);
                }
                catch (Exception e)
                {
                    GD.PrintErr($"ice: collider of tile {t} chunk {c}: {e.Message}");
                    faces = [];
                }
                built[c] = new Built(c, Hash(faces), faces);
            }
            _done.Enqueue((t, built));
        }
    }

    /// <summary>FNV-1a over the faces' bits; 0 is the hash of no faces too, so a chunk that was never set and is still empty is not set.</summary>
    static uint Hash(Vector3[] faces)
    {
        if (faces.Length == 0) return 0;
        var h = 2166136261u;
        foreach (var v in faces)
        {
            h = (h ^ (uint)BitConverter.SingleToInt32Bits(v.X)) * 16777619u;
            h = (h ^ (uint)BitConverter.SingleToInt32Bits(v.Y)) * 16777619u;
            h = (h ^ (uint)BitConverter.SingleToInt32Bits(v.Z)) * 16777619u;
        }
        return h | 1;
    }

    public void Dispose()
    {
        _jobs.CompleteAdding();
        if (GodotObject.IsInstanceValid(_body)) _body.QueueFree();
    }
}
