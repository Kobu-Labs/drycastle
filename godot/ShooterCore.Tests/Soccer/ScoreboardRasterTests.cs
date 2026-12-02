using Drycastle.ShooterCore.Soccer;
using Xunit;

namespace Drycastle.ShooterCore.Tests.Soccer;

/// <summary>The scoreboard's face as pixels (#509): red dot-matrix scores, amber minute, white lettering, faint unlit dots.</summary>
public class ScoreboardRasterTests
{
    static byte[] Face(int home, int away, int minute)
    {
        var b = ScoreboardRaster.NewBuffer();
        ScoreboardRaster.Draw(b, home, away, minute);
        return b;
    }

    /// <summary>Pixels in the rectangle that are bright and of the colour: red (r high, g low), amber (r high, g middle), white (all high).</summary>
    static int Lit(byte[] b, ScoreboardRaster.Rect r, char colour)
    {
        var n = 0;
        for (var y = r.Y; y < r.Y + r.H; y++)
            for (var x = r.X; x < r.X + r.W; x++)
            {
                var i = (y * ScoreboardRaster.Width + x) * 4;
                int R = b[i], G = b[i + 1], B = b[i + 2];
                var hit = colour switch { 'r' => R > 200 && G < 90, 'a' => R > 200 && G is > 110 and < 200 && B < 80, _ => R > 200 && G > 200 && B > 200 };
                if (hit) n++;
            }
        return n;
    }

    static ScoreboardRaster.Rect Half(ScoreboardRaster.Rect r, bool left) => left ? r with { W = r.W / 2 } : r with { X = r.X + r.W / 2, W = r.W / 2 };

    [Fact]
    public void ScoresAreRedDotsInTheirInsets()
    {
        var b = Face(1, 8, 0);
        Assert.True(Lit(b, ScoreboardRaster.HomeInset, 'r') > 100, "a score is drawn in red dots");
        Assert.True(Lit(b, ScoreboardRaster.AwayInset, 'r') > Lit(b, ScoreboardRaster.HomeInset, 'r'), "an 8 has more dots than a 1");
        Assert.Equal(0, Lit(b, ScoreboardRaster.MinuteInset, 'r'));
        Assert.True(Lit(Face(88, 0, 0), ScoreboardRaster.HomeInset, 'r') > Lit(Face(8, 0, 0), ScoreboardRaster.HomeInset, 'r'), "two digits light more dots than one");
    }

    [Fact]
    public void ALeadingZeroStaysDark()
    {
        var one = Face(7, 7, 0);
        Assert.Equal(0, Lit(one, Half(ScoreboardRaster.HomeInset, left: true), 'r'));
        Assert.True(Lit(one, Half(ScoreboardRaster.HomeInset, left: false), 'r') > 30);
        Assert.True(Lit(Face(17, 0, 0), Half(ScoreboardRaster.HomeInset, left: true), 'r') > 10, "a tens digit lights the left cell");
    }

    [Fact]
    public void TheMinuteIsAmberAndNeverRed()
    {
        var b = Face(0, 0, 45);
        Assert.True(Lit(b, ScoreboardRaster.MinuteInset, 'a') > 100);
        Assert.Equal(0, Lit(b, ScoreboardRaster.MinuteInset, 'r'));
        Assert.True(Lit(Face(0, 0, 88), ScoreboardRaster.MinuteInset, 'a') > Lit(Face(0, 0, 11), ScoreboardRaster.MinuteInset, 'a'));
        Assert.NotEqual(Face(0, 0, 44), Face(0, 0, 45));
    }

    [Fact]
    public void TheLetteringIsWhiteAndAlwaysThere()
    {
        foreach (var b in new[] { Face(0, 0, 0), Face(9, 3, 90) })
        {
            Assert.True(Lit(b, ScoreboardRaster.HomeLetter, 'w') > 500, "the white D");
            Assert.True(Lit(b, ScoreboardRaster.AwayLetter, 'w') > 500, "the white H");
            Assert.True(Lit(b, ScoreboardRaster.MinText, 'w') > 200, "the white min.");
        }
    }

    [Fact]
    public void UnlitDotsAreFaintlyVisible()
    {
        var b = Face(0, 0, 0); // the tens cell of a score is blank: only unlit dots there
        var cell = Half(ScoreboardRaster.AwayInset, left: true);
        var faint = 0;
        for (var y = cell.Y; y < cell.Y + cell.H; y++)
            for (var x = cell.X; x < cell.X + cell.W; x++)
            {
                var i = (y * ScoreboardRaster.Width + x) * 4;
                if (b[i] is > 30 and < 100 && b[i + 1] < 40) faint++;
            }
        Assert.True(faint > 200, "the unlit dots show as dark red");
    }

    [Fact]
    public void ADrawIsTheSameEveryTimeAndOpaque()
    {
        var a = Face(3, 2, 61);
        Assert.Equal(a, Face(3, 2, 61));
        Assert.NotEqual(a, Face(3, 1, 61));
        for (var i = 3; i < a.Length; i += 4) Assert.Equal(255, a[i]);
        Assert.Equal(Face(99, 99, 99), Face(150, 150, 150)); // beyond two digits is clamped, not wrapped
    }

    [Theory]
    [InlineData(300f, 0)]
    [InlineData(150f, 45)]
    [InlineData(0f, 90)]
    [InlineData(-5f, 90)]
    [InlineData(400f, 0)]
    public void TheMinuteRunsFromNothingToNinetyOverTheMatch(float clockLeft, int minute) => Assert.Equal(minute, ScoreboardRaster.MinuteOf(clockLeft, 300));

    [Fact]
    public void TheMinuteNeverGoesBackwards()
    {
        var last = -1;
        for (var left = 300f; left >= 0; left -= 1f / 30)
        {
            var m = ScoreboardRaster.MinuteOf(left, 300);
            Assert.True(m >= last);
            last = m;
        }
        Assert.InRange(last, 89, 90);
    }
}
