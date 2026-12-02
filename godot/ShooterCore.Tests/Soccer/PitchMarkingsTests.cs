using System.Numerics;
using System.Text.Json;
using Drycastle.ShooterCore.Soccer;
using Xunit;

namespace Drycastle.ShooterCore.Tests.Soccer;

public class PitchMarkingsTests
{
    static Pitch Make(float length, float width) => new(Vector3.Zero, 0, length, width, 7.32f, 2.44f);

    [Fact]
    public void FullSizeRulesWhereThePitchIsBigEnough()
    {
        var p = Make(120, 90);
        Assert.Equal((16.5f, 40.32f, 5.5f, 18.32f, 9.15f, 0.65f * 16.5f), (PitchMarkings.PenaltyDepth(p), PitchMarkings.PenaltyWidth(p), PitchMarkings.GoalAreaDepth(p),
            PitchMarkings.GoalAreaWidth(p), PitchMarkings.CircleRadius(p), PitchMarkings.PenaltySpotDistance(p)));
    }

    [Fact]
    public void SmallPitchScalesTheAreasDown()
    {
        var p = Make(82.3f, 40.5f);
        Assert.Equal(0.2f * 82.3f, PitchMarkings.PenaltyDepth(p), 4);
        Assert.Equal(0.7f * 40.5f, PitchMarkings.PenaltyWidth(p), 4);
        Assert.Equal(5.5f, PitchMarkings.GoalAreaDepth(p), 4);
        Assert.Equal(0.4f * 40.5f, PitchMarkings.GoalAreaWidth(p), 4);
        Assert.Equal(0.2f * 40.5f, PitchMarkings.CircleRadius(p), 4);
        Assert.Equal(0.65f * 0.2f * 82.3f, PitchMarkings.PenaltySpotDistance(p), 4);
    }

    [Fact]
    public void SpotsAreTheCentreAndThePenaltySpotsOnTheCentreLine()
    {
        var p = Make(60, 36);
        var spots = PitchMarkings.Spots(p);
        Assert.Equal(Vector2.Zero, spots[0]);
        Assert.Equal(30f - PitchMarkings.PenaltySpotDistance(p), spots[1].X, 4);
        Assert.Equal(-spots[1], spots[2]);
    }

    [Fact]
    public void LinesStayInsideTheRectangleAndNoPieceIsLong()
    {
        var p = Make(82.3f, 40.5f);
        var lines = PitchMarkings.Lines(p);
        Assert.Equal(1 + 1 + 1 + 4, lines.Count); // outline, halfway, circle, two penalty and two goal areas
        foreach (var line in lines)
        {
            foreach (var pt in line.Points) Assert.True(p.Inside(pt, 1e-3f), pt.ToString());
            for (var i = 0; i < line.Points.Length - (line.Closed ? 0 : 1); i++)
                Assert.True(Vector2.Distance(line.Points[i], line.Points[(i + 1) % line.Points.Length]) <= PitchMarkings.MaxStep + 1e-4f);
        }
        Assert.Contains(lines[0].Points, v => v == new Vector2(p.HalfLength, p.HalfWidth)); // the corners are kept
    }

    [Fact]
    public void StripOfAStraightLineIsOffsetByHalfTheWidth()
    {
        var strip = PitchMarkings.Strip(new PitchLine(new[] { new Vector2(0, 0), new Vector2(4, 0) }, false), 0.06f);
        Assert.Equal(2, strip.Length);
        Assert.Equal(new Vector2(0, 0.06f), strip[0].Left);
        Assert.Equal(new Vector2(4, -0.06f), strip[1].Right);
    }

    [Fact]
    public void StripMitresACornerAndClosesALoop()
    {
        var square = new PitchLine(new[] { new Vector2(0, 0), new Vector2(2, 0), new Vector2(2, 2), new Vector2(0, 2) }, true);
        var strip = PitchMarkings.Strip(square, 0.1f);
        Assert.Equal(5, strip.Length);
        Assert.Equal(strip[0], strip[4]);
        // counter-clockwise loop: left is inside, the mitre of a right-angle corner sits half the width off on both axes
        Assert.Equal(new Vector2(1.9f, 0.1f), strip[1].Left);
        Assert.Equal(new Vector2(2.1f, -0.1f), strip[1].Right);
    }

    [Fact]
    public void EditsPitchesAreLocalisedSortedAndGivenDefaults()
    {
        using var doc = JsonDocument.Parse("""
            {"SP-0002": {"position": [1100.5, 2050.0], "yaw_deg": 90, "length": 70, "width": 40, "goal_width": 6, "goal_height": 2.2},
             "SP-0001": {"position": [1000, 2000]},
             "SP-0003": {"position": [1, 2], "length": "long"}}
            """);
        var log = new List<string>();
        var pitches = SoccerPitchFile.FromEdits(doc.RootElement, 1000, 2000, (x, z) => 5f, log.Add);
        Assert.Single(log);
        Assert.Equal(2, pitches.Count);
        Assert.Equal(new Vector3(0, 5, 0), pitches[0].Centre + Vector3.Zero);
        Assert.Equal((60f, 36f, 5f, 2f), (pitches[0].Length, pitches[0].Width, pitches[0].GoalWidth, pitches[0].GoalHeight));
        Assert.Equal(new Vector3(100.5f, 5, -50f), pitches[1].Centre); // x east, z = -north
        Assert.Equal(MathF.PI / 2, pitches[1].Yaw, 5);
    }
}
