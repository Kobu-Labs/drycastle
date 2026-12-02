using System.Numerics;
using Drycastle.ShooterCore.Buildings;
using Xunit;

namespace Drycastle.ShooterCore.Tests.Buildings;

/// <summary>The spot in each hollow house where the round's opal can stand.</summary>
public class HouseRoomsTests
{
    static string House(string id, string door, string rooms) => $$"""{"id": "{{id}}", "floor_z": 190.4, "doors": [{{door}}], "rooms": [{{rooms}}]}""";
    const string Door = """{"id": "d1", "kind": "hinged", "pos": [0, 0, 190], "yaw": 0, "width": 1, "height": 2}""";
    const string Hall = """{"kind": "hall", "polygon": [[0, 0], [9, 0], [9, 9], [0, 9]]}""";
    const string Small = """{"kind": "room", "polygon": [[0, 0], [1, 0], [1, 1], [0, 1]]}""";
    const string Room = """{"kind": "room", "polygon": [[10, 20], [14, 20], [14, 24], [10, 24]]}""";

    [Fact]
    public void TheMiddleOfTheRoomiestRoomOfEachHouseWithADoor()
    {
        var json = $$"""{"version": 1, "houses": [{{House("a", Door, Hall + "," + Small + "," + Room)}}, {{House("b", Door, Hall + "," + Small)}}, {{House("c", "", Room)}}]}""";
        Assert.Equal(new Vector3(12, 190.4f, -22), Assert.Single(HouseRooms.Spots(json))); // Godot axes: z = -north
        Assert.Empty(HouseRooms.Spots(null));
    }

    [Fact]
    public void ABrokenFileIsReportedAndHasNoSpots()
    {
        string? error = null;
        Assert.Empty(HouseRooms.SpotsOrNone("{", m => error = m));
        Assert.NotNull(error);
    }
}
