using System.Buffers.Binary;
using Godot;
using Drycastle.ShooterCore.Buildings.Destruction;
using Drycastle.ShooterCore.Ice;
using Drycastle.ShooterCore.Net;
using Drycastle.ShooterCore.Waters;
using Drycastle.ShooterCore.Weapons;
using WaterPalettes = Drycastle.MapLoader.Waters.WaterPalettes;

namespace Drycastle.Shooter.Ice;

/// <summary>
/// The client's ice sheet (docs/ice.md, #512): built on a worker right after the map loads, then the server's events applied to it (<see cref="IceReplica"/>) a frame's budget
/// at a time, and its collision (<see cref="IceColliders"/>), the same as the server's, so shots and the prediction meet the same ice. The sheet is handed to
/// <see cref="Water.Ice"/> once built. Events that come before it is built wait. The look (#513): <see cref="IceRender"/> draws it, <see cref="IceFx"/> throws chips and
/// shards, and <see cref="IceCalm"/> eases the waves of a frozen body to nothing (<see cref="WaterPalettes.SetCalm"/>), so the water never pokes through the slab.
/// </summary>
public partial class IceWorldNode : Node3D
{
    /// <summary>The frame's time for applying events (ms).</summary>
    const double DrainBudgetMs = 1.5;
    /// <summary>How long a tile that waits for its cells waits before it asks again (s).</summary>
    const double RetryEveryS = 5;

    public static IceWorldNode? Current { get; private set; }

    Task<IceSheet> _build = null!;
    int _firstIndex;
    Water _water = null!;
    DestructionConfig _cfg = null!;
    Node3D _mapRoot = null!;
    IceReplica? _replica;
    IceColliders? _colliders;
    IceRender? _render;
    IceFx? _fx;
    IceCalm? _calm;
    readonly List<(WaterBody Body, float Calm)> _calmed = [];
    readonly Queue<(EventKind Kind, byte[] Payload)> _early = new();
    readonly List<int> _changed = [];
    double _retryAt;

    /// <summary>Asks the server for an ice tile's cells again (set by the net client).</summary>
    public Action<ushort>? RequestResync { get; set; }

    /// <summary>The sheet's replica, once built.</summary>
    public IceReplica? Replica => _replica;

    /// <summary>The node, its sheet being built on a worker; null when the map has no water or the ice is off. <paramref name="firstIndex"/>: the number of house grids (the server's too).</summary>
    public static IceWorldNode? Create(Water water, int firstIndex, DestructionConfig cfg, Node3D mapRoot)
    {
        if (!cfg.Enabled || water.Bodies.Count == 0) return null;
        return new IceWorldNode
        {
            Name = "IceSheet", _water = water, _firstIndex = firstIndex, _cfg = cfg, _mapRoot = mapRoot,
            _build = Task.Run(() => { var s = IceSheet.Build(water, firstIndex); s.Reset(); return s; }),
        };
    }

    public override void _EnterTree() => Current = this;

    public override void _ExitTree()
    {
        if (Current == this) Current = null;
        _colliders?.Dispose();
        _colliders = null;
        _render?.Dispose();
        _render = null;
        if (_calm != null) { _calmed.Clear(); _calm.Reset(_calmed); ApplyCalm(); }
        if (_water.Ice.Sheet == _replica?.Sheet) _water.Ice.Sheet = null;
    }

    /// <summary>Whether this is the ice's event: 36-38, or a carve or cells message with a grid index after the houses'.</summary>
    public bool Accepts(EventKind kind, ReadOnlySpan<byte> payload) =>
        _replica != null ? _replica.Accepts(kind, payload)
        : kind is EventKind.IcePhase or EventKind.IceTick or EventKind.IceStart
          || kind is EventKind.HouseCarve or EventKind.HouseCells && payload.Length >= 2 && BinaryPrimitives.ReadUInt16LittleEndian(payload) >= _firstIndex;

    public void OnEvent(EventKind kind, byte[] payload)
    {
        if (_replica != null) _replica.Enqueue(kind, payload);
        else _early.Enqueue((kind, payload));
    }

    public override void _Process(double delta)
    {
        if (_replica == null && !Install()) return;
        _changed.Clear();
        _replica!.Drain(_changed, DrainBudgetMs);
        foreach (var t in _changed) { _colliders!.Mark(t); _render?.Mark(t); }
        var now = Time.GetTicksMsec() * 0.001;
        if (now >= _retryAt) { _retryAt = now + RetryEveryS; _replica.RetryResyncs(); }
        _colliders!.Process(now);
        _render?.Process(now, Focus());
        _calmed.Clear();
        _calm!.Update((float)delta, _replica.Cycle.Phase, _calmed);
        ApplyCalm();
    }

    /// <summary>The camera in map local metres (the meshes are sorted nearest first); the origin without one.</summary>
    Vector3 Focus() => GetViewport()?.GetCamera3D() is { } cam ? _mapRoot.ToLocal(cam.GlobalPosition) : Vector3.Zero;

    /// <summary>The waves of the bodies whose calm moved (the water surfaces, the boats' bob and the corpses on the waves read it).</summary>
    void ApplyCalm()
    {
        foreach (var (body, calm) in _calmed) WaterPalettes.SetCalm(body, calm);
    }

    /// <summary>
    /// Whether a shot, a shell or a blast ended on intact ice at the world point <paramref name="at"/>: then it throws ice chips and cracks, never the splash or the dirt
    /// of <paramref name="size"/> (true). A bullet's own end (<paramref name="bullet"/>, from the shot) draws its chips; the server's small impact event for the same
    /// bullet draws nothing, so a round is not drawn twice. False (nothing done) over open water, a hole or land, and without a screen.
    /// </summary>
    public bool Impact(Vector3 at, ImpactSize size, bool bullet = false)
    {
        if (_fx == null) return false;
        var local = _mapRoot.ToLocal(at);
        if (IceSurface.TopAt(_water, local.X, local.Y, local.Z) == null) return false;
        if (bullet || size != ImpactSize.Puff) _fx.Chips(at, size);
        return true;
    }

    bool Install()
    {
        if (!_build.IsCompleted) return false;
        if (_build.IsFaulted)
        {
            GD.PrintErr($"client: the ice sheet could not be built: {_build.Exception?.GetBaseException().Message}; no ice this session");
            SetProcess(false);
            return false;
        }
        var sheet = _build.Result;
        _replica = new IceReplica(sheet, _cfg, melted: true) { RequestResync = tile => RequestResync?.Invoke(tile) };
        _water.Ice.Sheet = sheet;
        _colliders = new IceColliders(sheet, _mapRoot);
        _calm = new IceCalm(sheet);
        if (DisplayServer.GetName() != "headless")
        {
            _render = new IceRender(sheet, _mapRoot);
            _fx = new IceFx { MapRoot = _mapRoot };
            AddChild(_fx);
            _replica.Carved += c =>
            {
                _render.Urgent(c.Tile.Position);
                _fx.Carve(c);
            };
        }
        while (_early.Count > 0) { var (k, p) = _early.Dequeue(); if (_replica.Accepts(k, p)) _replica.Enqueue(k, p); }
        return true;
    }

    /// <summary>Leaving the server: nothing queued, every tile Open again (the next server sends its own state).</summary>
    public void Reset()
    {
        _early.Clear();
        if (_replica == null) return;
        _changed.Clear();
        _replica.Reset(_changed);
        _colliders?.MarkAll();
        _render?.MarkAll();
    }
}
