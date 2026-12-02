using Godot;
using Drycastle.Shooter.Audio;
using Drycastle.Shooter.Effects;
using Drycastle.Shooter.Menu;
using Drycastle.ShooterCore.Buildings.Destruction;
using Drycastle.ShooterCore.Effects;
using Drycastle.ShooterCore.Fsm;
using Drycastle.ShooterCore.Ice;
using Drycastle.ShooterCore.Weapons;

namespace Drycastle.Shooter.Ice;

/// <summary>
/// The small cosmetic effects of ice (docs/ice.md, #513), client only, nothing allocated per event: a pool of ice chips (one-shot CPU particles, three banks by the size of
/// the hit) where a bullet or a blast meets intact ice instead of a splash or a ripple, and a pool of shards, small pieces of ice that a carve throws up a little, that
/// then sink through the water surface and dither away (opaque, discarded by pixel: no blending). Both are capped and recycled round-robin, dropped under reduce motion
/// and when the listener is far; the sounds stay (<c>ice.chip</c>, <c>ice.crack</c>, placeholders cut from existing sounds, see sounds.json).
/// </summary>
public partial class IceFx : Node3D
{
    /// <summary>Shards alive at once: a carve over a pool takes the oldest.</summary>
    const int ShardPool = 24;
    /// <summary>Shards one carve throws.</summary>
    const int ShardsPerCarve = 4;
    /// <summary>Carves that throw shards in one frame: a truck's spheres, or a joiner's replay, must not empty the pool every frame.</summary>
    const int CarvesPerFrame = 2;
    /// <summary>A carve of at least this many cells cracks loudly; a bullet's few are the chips' sound.</summary>
    const int CrackCells = 6;
    /// <summary>Beyond this the pieces are too small to see (m).</summary>
    const float ShardRange = 80f;
    const float ShardLifeS = 2.2f;
    const float ShardSinkMps = 0.3f;
    const int ChipsPerBank = 3;

    sealed class Shard
    {
        public MeshInstance3D Node = null!;
        public ShaderMaterial Mat = null!;
        public Vector3 Velocity, Spin;
        public float SurfaceY, Fade = 1f;
        public Lifetime Life;
        public bool Active;
    }

    readonly Shard[] _shards = new Shard[ShardPool];
    int _shardNext, _shardsActive, _carvesThisFrame;
    readonly CpuParticles3D?[][] _chips = [new CpuParticles3D?[ChipsPerBank], new CpuParticles3D?[ChipsPerBank], new CpuParticles3D?[ChipsPerBank]];
    readonly int[] _chipNext = new int[3];
    readonly Random _rng = new();

    /// <summary>The map root the ice's local points are under (its transform is the map's world transform).</summary>
    public Node3D? MapRoot { get; set; }

    public IceFx()
    {
        Name = "IceFx";
        SetProcess(false);
    }

    /// <summary>The pools are built when first needed (a map without a fight over ice never builds them).</summary>
    void EnsureShards()
    {
        if (_shards[0] != null) return;
        var shader = IceRender.LoadShader();
        var mesh = new BoxMesh { Size = Vector3.One };
        for (var i = 0; i < _shards.Length; i++)
        {
            var mat = new ShaderMaterial { Shader = shader };
            var node = new MeshInstance3D { Mesh = mesh, MaterialOverride = mat, Visible = false, Name = $"Shard{i}", CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, TopLevel = true };
            AddChild(node);
            _shards[i] = new Shard { Node = node, Mat = mat };
        }
    }

    CpuParticles3D Chip(ImpactSize size)
    {
        var bank = (int)size;
        var k = _chipNext[bank];
        _chipNext[bank] = (k + 1) % ChipsPerBank;
        if (_chips[bank][k] is { } p) return p;
        p = _chips[bank][k] = new CpuParticles3D
        {
            Emitting = false, Visible = false, OneShot = true, Explosiveness = 1f, Amount = size switch { ImpactSize.Puff => 8, ImpactSize.Burst => 18, _ => 36 },
            Lifetime = 0.7, Direction = Vector3.Up, Spread = 65f, Gravity = new Vector3(0, -9.8f, 0),
            InitialVelocityMin = size switch { ImpactSize.Puff => 1.0f, ImpactSize.Burst => 2.0f, _ => 3.5f },
            InitialVelocityMax = size switch { ImpactSize.Puff => 2.8f, ImpactSize.Burst => 4.5f, _ => 8f },
            ScaleAmountMin = 0.6f, ScaleAmountMax = 1.4f, LocalCoords = false, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Mesh = new BoxMesh
            {
                Size = new Vector3(0.05f, 0.05f, 0.05f),
                Material = new StandardMaterial3D { AlbedoColor = new Color(0.86f, 0.95f, 1f), ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded },
            },
        };
        AddChild(p);
        return p;
    }

    /// <summary>
    /// A bullet, a shell or a blast met intact ice at <paramref name="at"/>: ice chips thrown up instead of a splash or a ripple, and the small crack of ice. Dropped under
    /// reduce motion and when the camera is far (the sound stays).
    /// </summary>
    public void Chips(Vector3 at, ImpactSize size)
    {
        Sfx.Play3D("ice.chip", at, size == ImpactSize.Puff ? 0f : 3f);
        if (GameSettings.Current.ReduceMotion || !IsInsideTree() || Sfx.ListenerDistance(at) > EffectCull.EffectRange) return;
        var p = Chip(size);
        p.GlobalPosition = at;
        ParticleFx.Fire(p);
    }

    /// <summary>
    /// A carve took cells (<see cref="IceReplica.Carved"/>): the crack of ice for a hole of some size, and up to <see cref="ShardsPerCarve"/> shards that pop up from the removed cells
    /// and sink away. The first carves of a frame only (<see cref="CarvesPerFrame"/>), none far from the camera or with reduce motion.
    /// </summary>
    public void Carve(IceCarve c)
    {
        var grid = c.Tile.Grid;
        var mid = c.Cells[c.Cells.Length / 2];
        var (mx, my, _) = grid.Coords(mid);
        var mAt = HouseFrame.GridToGodot(grid, new System.Numerics.Vector3(mx + 0.5f, my + 0.5f, 1f));
        var at = new Vector3(mAt.X, mAt.Y, mAt.Z);
        if (c.Cells.Length >= CrackCells) Sfx.Play3D("ice.crack", ToWorld(at), 0f);
        if (GameSettings.Current.ReduceMotion || !IsInsideTree() || _carvesThisFrame >= CarvesPerFrame || Sfx.ListenerDistance(ToWorld(at)) > ShardRange) return;
        _carvesThisFrame++;
        EnsureShards();
        var centre = HouseFrame.GridToGodot(grid, new System.Numerics.Vector3(c.Op.Cx, c.Op.Cy, 0) * 0.25f);
        var n = Math.Min(ShardsPerCarve, c.Cells.Length);
        for (var k = 0; k < n; k++)
        {
            var (x, y, _) = grid.Coords(c.Cells[(int)((long)k * c.Cells.Length / n)]);
            var p = HouseFrame.GridToGodot(grid, new System.Numerics.Vector3(x + 0.5f, y + 0.5f, 1f));
            Throw(new Vector3(p.X, p.Y, p.Z), new Vector3(centre.X, centre.Y, centre.Z), c.Tile.Body.SurfaceY);
        }
        SetProcess(true);
    }

    /// <summary>The map local point as a world point (the map root is at the origin in practice, but its transform is what the ice's meshes and colliders are under).</summary>
    Vector3 ToWorld(Vector3 local) => MapRoot is { } r && r.IsInsideTree() ? r.ToGlobal(local) : local;

    void Throw(Vector3 local, Vector3 centre, float surfaceY)
    {
        var s = _shards[_shardNext];
        _shardNext = (_shardNext + 1) % _shards.Length;
        if (!s.Active) _shardsActive++;
        var away = new Vector3(local.X - centre.X, 0f, local.Z - centre.Z);
        away = away.LengthSquared() > 1e-4f ? away.Normalized() : new Vector3(1f, 0f, 0f).Rotated(Vector3.Up, (float)_rng.NextDouble() * Mathf.Tau);
        s.Active = true;
        s.Life = default;
        s.Fade = 1f;
        s.SurfaceY = ToWorld(new Vector3(0f, surfaceY, 0f)).Y;
        s.Velocity = away * (0.4f + (float)_rng.NextDouble() * 1.1f) + Vector3.Up * (1.6f + (float)_rng.NextDouble() * 1.4f);
        s.Spin = new Vector3((float)_rng.NextDouble() - 0.5f, (float)_rng.NextDouble() - 0.5f, (float)_rng.NextDouble() - 0.5f) * 8f;
        s.Node.Visible = true;
        s.Node.Scale = new Vector3(0.10f + (float)_rng.NextDouble() * 0.14f, 0.05f + (float)_rng.NextDouble() * 0.05f, 0.10f + (float)_rng.NextDouble() * 0.14f);
        s.Node.GlobalPosition = ToWorld(local);
        s.Node.Rotation = new Vector3((float)_rng.NextDouble(), (float)_rng.NextDouble(), (float)_rng.NextDouble()) * Mathf.Tau;
        s.Mat.SetShaderParameter("fade", 1f);
    }

    public override void _Process(double delta)
    {
        _carvesThisFrame = 0;
        var dt = (float)delta;
        foreach (var s in _shards)
        {
            if (s is not { Active: true }) continue;
            if (s.Life.Tick(dt, ShardLifeS))
            {
                s.Active = false;
                s.Node.Visible = false;
                _shardsActive--;
                continue;
            }
            var p = s.Node.GlobalPosition;
            if (p.Y > s.SurfaceY + 0.02f || s.Velocity.Y > 0f) s.Velocity += new Vector3(0, -9.8f, 0) * dt; // in the air
            else s.Velocity = new Vector3(s.Velocity.X * 0.9f, -ShardSinkMps, s.Velocity.Z * 0.9f);    // in the water: it sinks slowly, the push dies out
            s.Node.GlobalPosition = p + s.Velocity * dt;
            s.Node.Rotation += s.Spin * dt;
            // dither away over the last 40% of its life
            var fade = Mathf.Clamp((ShardLifeS - s.Life.Age) / (ShardLifeS * 0.4f), 0f, 1f);
            if (fade != s.Fade) { s.Fade = fade; s.Mat.SetShaderParameter("fade", fade); }
        }
        if (_shardsActive <= 0) SetProcess(false);
    }
}
