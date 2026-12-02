using System.Numerics;
using Drycastle.ShooterCore.Soccer;
using Xunit;

namespace Drycastle.ShooterCore.Tests.Soccer;

public class SoccerPitchFileTests
{
    const string Doc = """
        {"version": 1, "axes": "x", "pitches": [
          {"id": "SP-0001", "x": 100.0, "y": 40.0, "z": 190.5, "yaw_deg": 90, "length": 60, "width": 36, "goal_width": 5, "goal_height": 2},
          {"id": "SP-0002", "x": -20.5, "y": 8.0, "z": 12.0, "yaw_deg": 0, "length": 50, "width": 30, "goal_width": 4, "goal_height": 2.4}]}
        """;

    [Fact]
    public void BuildsPitchesInGodotAxesInFileOrder()
    {
        var log = new List<string>();
        var pitches = SoccerPitchFile.FromJsonOrEmpty(Doc, log.Add);
        Assert.Empty(log);
        Assert.Equal(2, pitches.Count);
        var p = pitches[0];
        Assert.Equal(new Vector3(100f, 190.5f, -40f), p.Centre); // x east, y up, z = -north
        Assert.Equal(MathF.PI / 2, p.Yaw, 5);
        Assert.Equal((60f, 36f, 5f, 2f), (p.Length, p.Width, p.GoalWidth, p.GoalHeight));
        Assert.Equal(new Vector3(-20.5f, 12f, -8f), pitches[1].Centre);
        Assert.Equal((50f, 30f, 4f, 2.4f), (pitches[1].Length, pitches[1].Width, pitches[1].GoalWidth, pitches[1].GoalHeight));
    }

    [Fact]
    public void YawTurnsTheLengthAxisCounterClockwiseFromEast()
    {
        var p = SoccerPitchFile.FromJsonOrEmpty(Doc, null)[0]; // yaw 90: the +x end points north (Godot -z)
        var end = p.ToWorld(new Vector2(p.HalfLength, 0), 0);
        Assert.Equal(100f, end.X, 3);
        Assert.Equal(-40f - 30f, end.Z, 3);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void NoFileIsNoPitchAndNoLog(string? json)
    {
        var log = new List<string>();
        Assert.Empty(SoccerPitchFile.FromJsonOrEmpty(json, log.Add));
        Assert.Empty(log);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"version": 2, "pitches": []}""")]
    [InlineData("""{"pitches": []}""")]
    [InlineData("""{"version": 1}""")]
    public void ABrokenFileIsLoggedAndCountsAsNoPitch(string json)
    {
        var log = new List<string>();
        Assert.Empty(SoccerPitchFile.FromJsonOrEmpty(json, log.Add));
        Assert.Single(log);
        Assert.Empty(SoccerPitchFile.FromJsonOrEmpty(json, null)); // a null log is fine
    }

    [Fact]
    public void ABadPitchIsSkippedWithALogLineAndTheOthersStay()
    {
        const string json = """
            {"version": 1, "pitches": [
              {"id": "SP-0001", "x": 0, "y": 0, "z": 0, "yaw_deg": 0, "length": 0, "width": 36, "goal_width": 5, "goal_height": 2},
              {"id": "SP-0002", "x": 0, "y": 0, "z": 0, "yaw_deg": 0, "length": 60, "width": 4, "goal_width": 5, "goal_height": 2},
              {"id": "SP-0003", "x": 0, "y": 0, "z": 0, "yaw_deg": 0, "length": 60, "width": 36, "goal_width": 5},
              {"id": "SP-0004", "x": 1, "y": 2, "z": 3, "yaw_deg": 0, "length": 60, "width": 36, "goal_width": 5, "goal_height": 2}]}
            """;
        var log = new List<string>();
        var pitches = SoccerPitchFile.FromJsonOrEmpty(json, log.Add);
        Assert.Single(pitches);
        Assert.Equal(new Vector3(1f, 3f, -2f), pitches[0].Centre);
        Assert.Equal(3, log.Count);
        Assert.Contains("SP-0001", log[0]);
        Assert.Contains("SP-0002", log[1]);
        Assert.Contains("SP-0003", log[2]);
    }
}
