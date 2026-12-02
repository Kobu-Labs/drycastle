using Godot;
using Drycastle.Shooter.Net.Bots;
using Drycastle.ShooterCore.Buildings;
using Drycastle.ShooterCore.Colliders;

namespace Drycastle.Shooter.Buildings;

/// <summary>
/// Double doors in a <see cref="Doorway"/> (the church's, ADR 0019, and the Obecny Urad's): a box on the World layer in the doorway while closed (solid for players, bullets and citizens; on the
/// server too, so it is made without drawing there) and two dark wooden leaves, code-built. Open: the box is off and the leaves are swung by its <see cref="DoorStyle"/> (inward unless it says outward), with a short swing on
/// the clients. The server owns the state; a client sets it from the door's event. Closed by default. A subclass is one building's door (its <c>Current</c>, its event).
/// </summary>
public abstract partial class DoorNode : Node3D
{
    const float LeafThickness = 0.1f;

    /// <summary>How one building's doors look and move: wooden leaves that swing inward by default (the church's, the Urad's).</summary>
    protected record DoorStyle(bool SwingsOut = false, float OpenAngleDeg = 100f, float SwingSeconds = 0.8f, string Panel = "3b2414", string Seam = "24150b", string Iron = "1d1d20", int Seams = 3, bool Straps = true, float Metallic = 0f);

    /// <summary>This door's look and swing; read once, in <see cref="Init"/>.</summary>
    protected virtual DoorStyle Style => new();
    DoorStyle _style = new();

    public Doorway Gate { get; private set; } = null!;
    public bool IsOpen { get; private set; }
    /// <summary>Blown out of a broken frame (a hollow house's door, house destruction): not drawn and not solid, whatever <see cref="IsOpen"/> says.</summary>
    public bool IsBlown { get; private set; }

    bool _draw;
    StaticBody3D _body = null!;
    Node3D? _left, _right; // pivots at the hinges
    protected float Angle { get; private set; } // 0 closed .. 1 fully open
    protected bool Draws => _draw;

    /// <summary>Sets the node up in <paramref name="gate"/> (the doorway's position and yaw: local -Z points out of the building, +X to the right of someone facing in) and builds the box and the leaves.</summary>
    protected void Init(string name, Doorway gate, bool draw)
    {
        Name = name; Gate = gate; _draw = draw; _style = Style;
        Position = new Vector3(gate.Pos.X, gate.Pos.Y, gate.Pos.Z);
        Rotation = new Vector3(0, gate.Yaw, 0);
        Build();
    }

    void Build()
    {
        var w = Gate.Width; var h = Gate.Height;
        _body = new StaticBody3D { CollisionLayer = CollisionLayers.World, Position = new Vector3(0, h / 2, 0) };
        _body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(w, h, Doorway.Depth) } });
        AddChild(_body);
        if (_draw) BuildLeaves(w, h);
    }

    /// <summary>The leaves of a doorway <paramref name="w"/> by <paramref name="h"/>, shut (clients only): two on hinges unless a door of its own says otherwise.</summary>
    protected virtual void BuildLeaves(float w, float h)
    {
        var wood = new StandardMaterial3D { AlbedoColor = new Color(_style.Panel), Roughness = 0.9f, Metallic = _style.Metallic };
        var seam = new StandardMaterial3D { AlbedoColor = new Color(_style.Seam), Roughness = 1f };
        var iron = new StandardMaterial3D { AlbedoColor = new Color(_style.Iron), Roughness = 0.6f, Metallic = 0.6f };
        // the right-hand leaf hinges at +X and reaches to -X, the left-hand one the other way round
        _right = Leaf(+1, w / 2, h, wood, seam, iron);
        _left = Leaf(-1, w / 2, h, wood, seam, iron);
    }

    /// <summary>One leaf on a hinge at <paramref name="side"/> * <paramref name="half"/>: the pivot, with a panel, plank seams and two iron straps.</summary>
    Node3D Leaf(int side, float half, float h, Material wood, Material seam, Material iron)
    {
        var pivot = new Node3D { Position = new Vector3(side * half, 0, 0) };
        var len = half - 0.01f; // a hair of play against the jamb and the other leaf
        var toward = -side; // from the hinge to the middle of the doorway
        void Box(Vector3 size, Vector3 centre, Material m) =>
            pivot.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = size }, MaterialOverride = m, Position = centre });
        Box(new Vector3(len, h - 0.02f, LeafThickness), new Vector3(toward * len / 2, h / 2, 0), wood);
        for (var k = 1; k <= _style.Seams; k++) // plank seams (the ribs of a sheet-metal leaf)
            Box(new Vector3(0.015f, h - 0.1f, LeafThickness + 0.012f), new Vector3(toward * len * k / (_style.Seams + 1f), h / 2, 0), seam);
        if (_style.Straps)
            foreach (var y in new[] { 0.45f, h - 0.5f }) // straps from the hinge across the leaf
                Box(new Vector3(len * 0.92f, 0.12f, LeafThickness + 0.03f), new Vector3(toward * len * 0.46f, y, 0), iron);
        else // a lever handle near the meeting edge, on both faces
            Box(new Vector3(0.04f, 0.16f, LeafThickness + 0.1f), new Vector3(toward * (len - 0.12f), 1.1f, 0), iron);
        AddChild(pivot);
        return pivot;
    }

    /// <summary>
    /// For the navigation bake only (<see cref="BotNav"/>): while <paramref name="through"/> the box is off the World layer whatever the door's state, so the doorway is part of the mesh and a route may
    /// go through it. Whether the door lets anyone through is a question for the moment of walking (a closed box is solid then); the baked mesh does not remember the state it was baked in.
    /// </summary>
    public void PassForBake(bool through) => _body.CollisionLayer = through || IsOpen || IsBlown ? 0 : CollisionLayers.World;

    /// <summary>Opens or closes the doors. Closed: the box is solid. <paramref name="animate"/>: the leaves swing; else they jump (the server, a joiner).</summary>
    public void SetOpen(bool open, bool animate)
    {
        IsOpen = open;
        _body.CollisionLayer = open || IsBlown ? 0 : CollisionLayers.World;
        if (!animate) { Angle = open ? 1 : 0; Pose(); }
        else if (_draw) SetProcess(true); // the swing runs in _Process; it turns itself off when the leaves are there
    }

    /// <summary>Whether this door's _Process may sleep while the leaves stand still (about 230 house doors would each run an empty one a frame); a door with work of its own every frame says no.</summary>
    protected virtual bool SleepsIdle => true;

    public override void _Ready()
    {
        if (SleepsIdle && Angle == (IsOpen ? 1f : 0f)) SetProcess(false);
    }

    /// <summary>Blown out (the leaves hidden, the box off) or hung again, shut.</summary>
    public void SetBlown(bool blown)
    {
        IsBlown = blown;
        Visible = !blown;
        if (!blown) SetOpen(false, animate: false);
        else _body.CollisionLayer = 0;
    }

    public override void _Process(double delta)
    {
        if (!_draw) return;
        var target = IsOpen ? 1f : 0f;
        if (Angle != target)
        {
            Angle = Mathf.MoveToward(Angle, target, (float)delta / _style.SwingSeconds);
            Pose();
        }
        else if (SleepsIdle) SetProcess(false);
    }

    /// <summary>Swung inward: the right leaf turns towards +Z (inside), the left one the other way; outward (<see cref="DoorStyle.SwingsOut"/>) the other way round. Eased so it starts and ends gently.</summary>
    protected virtual void Pose()
    {
        if (_left == null || _right == null) return;
        var a = Mathf.DegToRad(_style.OpenAngleDeg) * Mathf.SmoothStep(0, 1, Angle) * (_style.SwingsOut ? -1 : 1);
        _right.Rotation = new Vector3(0, a, 0);
        _left.Rotation = new Vector3(0, -a, 0);
    }
}
