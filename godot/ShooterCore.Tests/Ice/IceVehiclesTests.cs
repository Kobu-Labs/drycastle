using Drycastle.ShooterCore.Vehicles;
using Xunit;

namespace Drycastle.ShooterCore.Tests.Ice;

public class IceVehiclesTests
{
    [Fact]
    public void The_heavy_vehicles_break_the_ice_and_the_light_ones_drive_on_it()
    {
        var f = VehiclesFile.Load(Path.Combine(AppContext.BaseDirectory, "data", "vehicles.json"));
        var heavy = f.Vehicles.Where(v => v.BreaksIce).Select(v => v.Id).Order().ToArray();
        Assert.Equal(new[] { "bus", "flak", "harvester", "scud", "truck" }, heavy);
        foreach (var id in new[] { "humvee", "car", "golf_mk2", "motorcycle", "quad", "amphibious" })
            if (f.Vehicles.FirstOrDefault(v => v.Id == id) is { } v) Assert.False(v.BreaksIce, id);
    }
}
