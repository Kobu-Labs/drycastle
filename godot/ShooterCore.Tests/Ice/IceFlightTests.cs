using System.Numerics;
using Drycastle.ShooterCore.Buildings.Destruction;
using Drycastle.ShooterCore.Ice;
using Drycastle.ShooterCore.Net;
using Drycastle.ShooterCore.Vehicles;
using Drycastle.ShooterCore.Waters;
using Xunit;

namespace Drycastle.ShooterCore.Tests.Ice;

/// <summary>Intact ice is ground for the flight sim too (#513, docs/ice.md): the water it answers is the open water, the same on the server and in the pilot's prediction.</summary>
public class IceFlightTests
{
    const float Dt = 1f / Wire.TickRate;
    const float X = 24f, Z = -24f, Surface = 5f;
    static VehicleDef Heli => VehiclesFile.Load(Path.Combine(AppContext.BaseDirectory, "data", "vehicles.json")).Vehicles.Single(v => v.Id == "utility_helicopter");

    /// <summary>What FlightProbe answers, without the physics space: the water is Water.OpenSurfaceY, the ground the slab's top where the ice is intact, else the bed.</summary>
    sealed class World : IFlightWorld
    {
        public Water Water = null!;
        public FlightBounds Bounds => FlightBounds.None;
        public float WaterY(float x, float z) => Water.OpenSurfaceY(x, z);
        public float GroundY(Vector3 p) =>
            Water.BodyAt(p.X, p.Z) is { } b ? (Water.Ice.Sheet is { } s && s.Intact(b, p.X, p.Z) ? IceSheet.TopY(b) : b.SurfaceY - 1f) : float.NegativeInfinity;
        public FlightMove Move(Vector3 from, float yaw, Vector3 motion) => new(from + motion, false, default);
    }

    static Water Frozen(bool sheet = true)
    {
        var w = IceWorlds.Flat(8, 8, 40, 40);
        if (sheet) w.Ice.Sheet = IceSheet.Build(w);
        return w;
    }

    static void Hole(Water w, float radius)
    {
        var near = new List<IceTile>();
        w.Ice.Sheet!.TilesNear(X, Z, radius + 1f, near);
        foreach (var t in near)
            if (CarveOp.From(t.Grid, new Vector3(X, -Z, Surface), radius) is { } op) t.Cells.Apply(op, DestructionConfig.Default);
    }

    [Fact]
    public void OpenSurfaceIsNegativeInfinityOverIntactIceAndTheSurfaceWhereItIsOpen()
    {
        var w = Frozen(sheet: false);
        Assert.Equal(Surface, w.OpenSurfaceY(X, Z)); // no ice built yet: open water
        w.Ice.Sheet = IceSheet.Build(w);
        Assert.NotNull(w.BodyAt(X, Z));
        Assert.True(float.IsNegativeInfinity(w.OpenSurfaceY(X, Z))); // intact ice is ground
        Hole(w, 3f);
        Assert.Equal(Surface, w.OpenSurfaceY(X, Z));
        Assert.True(float.IsNegativeInfinity(w.OpenSurfaceY(500f, 500f))); // dry
    }

    [Fact]
    public void AHelicopterLowOverIntactIceIsNotInTheWaterAndOverAHoleItIs()
    {
        var w = Frozen();
        var world = new World { Water = w };
        var def = Heli;
        FlightState At() => new() { Position = new Vector3(X, Surface + 0.1f, Z), Rotor = 1 };
        var input = new FlightInput { Piloted = true, Occupied = true };

        var s = At();
        FlightModel.Step(ref s, def, input, Dt, world);
        Assert.False(s.InWater);
        Assert.Equal(MathF.Max(0f, s.Position.Y - IceSheet.TopY(w.BodyAt(X, Z)!)), s.Agl, 3); // height above the slab, not above a bed

        Hole(w, 3f);
        s = At();
        FlightModel.Step(ref s, def, input, Dt, world);
        Assert.True(s.InWater);
    }
}
