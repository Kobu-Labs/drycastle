namespace Drycastle.ShooterCore.Soccer;

/// <summary>
/// What the scoreboard beside the pitch shows, drawn as pixels (GLOSSARY "Scoreboard"; the client puts the buffer on the board's face as a texture, redrawn only when the score or the minute
/// changes): a black panel, in its top row the home score in red dot-matrix digits in a dark inset, a white bold "D" (domaci, home), a small inset with a red colon, a white bold "H"
/// (hostia, away), the away score in another inset; in the bottom row the match minute in amber dot-matrix digits with a minute mark (') in an inset and a white "min." to its right.
/// Unlit dots stay faintly visible. Pure and deterministic: no Godot, so a test can read the picture.
/// </summary>
public static class ScoreboardRaster
{
    public const int Width = 512, Height = 256, Bytes = Width * Height * 4;
    /// <summary>The panel is twice as wide as it is high (the face's quad has the same ratio).</summary>
    public const float Aspect = (float)Width / Height;

    /// <summary>Highest score and minute the dots can show (two digits).</summary>
    public const int MaxScore = 99, MaxMinute = 99;

    /// <summary>A rectangle of the picture in pixels.</summary>
    public readonly record struct Rect(int X, int Y, int W, int H);

    // the top row
    public static readonly Rect HomeInset = new(20, 24, 130, 94), AwayInset = new(362, 24, 130, 94), ColonInset = new(232, 24, 48, 94);
    // the bottom row: the minute's inset and, right of it, the white "min."
    public static readonly Rect MinuteInset = new(135, 146, 134, 76), MinText = new(285, 168, 100, 50);
    /// <summary>Where the white bold letters stand (home left of the colon, away right of it).</summary>
    public static readonly Rect HomeLetter = new(166, 36, 50, 70), AwayLetter = new(296, 36, 50, 70);

    const int DotPitch = 10, SmallPitch = 8, TextPitch = 7;

    static readonly (byte R, byte G, byte B) Panel = (7, 7, 9), Inset = (16, 8, 8), MinuteBack = (16, 11, 5);
    static readonly (byte R, byte G, byte B) RedOn = (255, 52, 34), RedOff = (58, 14, 12), AmberOn = (255, 160, 24), AmberOff = (60, 36, 6), White = (244, 244, 238);

    // 5 x 7 dot-matrix glyphs, one string per row, '#' a lit dot
    static readonly string[][] Digits =
    {
        new[] { ".###.", "#...#", "#..##", "#.#.#", "##..#", "#...#", ".###." },
        new[] { "..#..", ".##..", "..#..", "..#..", "..#..", "..#..", ".###." },
        new[] { ".###.", "#...#", "....#", "...#.", "..#..", ".#...", "#####" },
        new[] { "####.", "....#", "....#", ".###.", "....#", "....#", "####." },
        new[] { "...#.", "..##.", ".#.#.", "#..#.", "#####", "...#.", "...#." },
        new[] { "#####", "#....", "####.", "....#", "....#", "#...#", ".###." },
        new[] { "..##.", ".#...", "#....", "####.", "#...#", "#...#", ".###." },
        new[] { "#####", "....#", "...#.", "..#..", ".#...", ".#...", ".#..." },
        new[] { ".###.", "#...#", "#...#", ".###.", "#...#", "#...#", ".###." },
        new[] { ".###.", "#...#", "#...#", ".####", "....#", "...#.", ".##.." },
    };
    static readonly string[] LetterD = { "####.", "#...#", "#...#", "#...#", "#...#", "#...#", "####." };
    static readonly string[] LetterH = { "#...#", "#...#", "#...#", "#####", "#...#", "#...#", "#...#" };
    static readonly string[] Apostrophe = { ".#", ".#", "#.", "..", "..", "..", ".." };
    // the small letters of "min." (the columns they need only)
    static readonly string[][] Min =
    {
        new[] { ".....", ".....", "##.#.", "#.#.#", "#.#.#", "#.#.#", "#.#.#" },
        new[] { "#", ".", "#", "#", "#", "#", "#" },
        new[] { "....", "....", "###.", "#..#", "#..#", "#..#", "#..#" },
        new[] { ".", ".", ".", ".", ".", ".", "#" },
    };

    /// <summary>The minute the board shows for a match of <paramref name="matchSeconds"/> that has <paramref name="clockLeft"/> seconds to run: the match is shown as 90 minutes of football, from 0 to 90.</summary>
    public static int MinuteOf(float clockLeft, float matchSeconds, int shownMinutes = 90)
    {
        if (!(matchSeconds > 0)) return 0;
        var played = Math.Clamp(1f - clockLeft / matchSeconds, 0f, 1f);
        return Math.Clamp((int)MathF.Floor(played * shownMinutes + 1e-4f), 0, MaxMinute);
    }

    /// <summary>A buffer for <see cref="Draw"/> (RGBA, 8 bits each).</summary>
    public static byte[] NewBuffer() => new byte[Bytes];

    /// <summary>Draws the whole face for a score and a minute (clamped to two digits) into <paramref name="rgba"/>.</summary>
    public static void Draw(byte[] rgba, int home, int away, int minute)
    {
        if (rgba.Length < Bytes) throw new ArgumentException("buffer too small", nameof(rgba));
        home = Math.Clamp(home, 0, MaxScore); away = Math.Clamp(away, 0, MaxScore); minute = Math.Clamp(minute, 0, MaxMinute);
        Fill(rgba, new Rect(0, 0, Width, Height), Panel);
        Fill(rgba, HomeInset, Inset); Fill(rgba, AwayInset, Inset); Fill(rgba, ColonInset, Inset); Fill(rgba, MinuteInset, MinuteBack);

        Number(rgba, HomeInset, home, DotPitch, RedOn, RedOff);
        Number(rgba, AwayInset, away, DotPitch, RedOn, RedOff);
        // the colon: two red dots
        Dot(rgba, ColonInset.X + ColonInset.W / 2f, ColonInset.Y + ColonInset.H * 0.36f, 6.5f, RedOn);
        Dot(rgba, ColonInset.X + ColonInset.W / 2f, ColonInset.Y + ColonInset.H * 0.64f, 6.5f, RedOn);
        Solid(rgba, HomeLetter.X, HomeLetter.Y, LetterD, DotPitch, White);
        Solid(rgba, AwayLetter.X, AwayLetter.Y, LetterH, DotPitch, White);

        // the minute: two digits and the minute mark, in the amber inset
        var mx = MinuteInset.X + (MinuteInset.W - (11 + 1 + 2) * SmallPitch) / 2;
        var my = MinuteInset.Y + (MinuteInset.H - 7 * SmallPitch) / 2;
        Glyph(rgba, mx, my, Digit(minute / 10, blankZero: true), SmallPitch, AmberOn, AmberOff);
        Glyph(rgba, mx + 6 * SmallPitch, my, Digit(minute % 10), SmallPitch, AmberOn, AmberOff);
        Glyph(rgba, mx + 12 * SmallPitch, my, Apostrophe, SmallPitch, AmberOn, AmberOff);

        // "min." in white blocks
        var tx = MinText.X;
        var ty = MinText.Y + (MinText.H - 7 * TextPitch) / 2;
        foreach (var g in Min)
        {
            Solid(rgba, tx, ty, g, TextPitch, White);
            tx += (g[0].Length + 1) * TextPitch;
        }
    }

    static string[] Digit(int d, bool blankZero = false) => blankZero && d == 0 ? new string[7].Select(_ => ".....").ToArray() : Digits[d];

    /// <summary>A score right-aligned in two digit cells in the inset; a leading zero stays dark.</summary>
    static void Number(byte[] rgba, Rect inset, int value, int pitch, (byte, byte, byte) on, (byte, byte, byte) off)
    {
        var x = inset.X + (inset.W - 11 * pitch) / 2;
        var y = inset.Y + (inset.H - 7 * pitch) / 2;
        Glyph(rgba, x, y, Digit(value / 10, blankZero: true), pitch, on, off);
        Glyph(rgba, x + 6 * pitch, y, Digit(value % 10), pitch, on, off);
    }

    /// <summary>A glyph of dots: lit ones bright, the others faint.</summary>
    static void Glyph(byte[] rgba, int x, int y, string[] rows, int pitch, (byte R, byte G, byte B) on, (byte R, byte G, byte B) off)
    {
        for (var r = 0; r < rows.Length; r++)
            for (var c = 0; c < rows[r].Length; c++)
                Dot(rgba, x + (c + 0.5f) * pitch, y + (r + 0.5f) * pitch, pitch * 0.36f, rows[r][c] == '#' ? on : off);
    }

    /// <summary>A glyph of solid square blocks (the white lettering).</summary>
    static void Solid(byte[] rgba, int x, int y, string[] rows, int pitch, (byte, byte, byte) colour)
    {
        for (var r = 0; r < rows.Length; r++)
            for (var c = 0; c < rows[r].Length; c++)
                if (rows[r][c] == '#') Fill(rgba, new Rect(x + c * pitch, y + r * pitch, pitch, pitch), colour);
    }

    static void Fill(byte[] rgba, Rect r, (byte R, byte G, byte B) colour)
    {
        for (var y = r.Y; y < r.Y + r.H; y++)
            for (var x = r.X; x < r.X + r.W; x++)
                Put(rgba, x, y, colour, 1f);
    }

    /// <summary>A round dot with a soft edge: full inside radius - 0.7 px, nothing outside radius + 0.7 px.</summary>
    static void Dot(byte[] rgba, float cx, float cy, float radius, (byte R, byte G, byte B) colour)
    {
        var x0 = (int)MathF.Floor(cx - radius - 1); var x1 = (int)MathF.Ceiling(cx + radius + 1);
        var y0 = (int)MathF.Floor(cy - radius - 1); var y1 = (int)MathF.Ceiling(cy + radius + 1);
        for (var y = y0; y <= y1; y++)
            for (var x = x0; x <= x1; x++)
            {
                var d = MathF.Sqrt((x + 0.5f - cx) * (x + 0.5f - cx) + (y + 0.5f - cy) * (y + 0.5f - cy));
                var cover = Math.Clamp(radius + 0.7f - d, 0f, 1.4f) / 1.4f;
                if (cover > 0) Put(rgba, x, y, colour, cover);
            }
    }

    static void Put(byte[] rgba, int x, int y, (byte R, byte G, byte B) c, float cover)
    {
        if ((uint)x >= Width || (uint)y >= Height) return;
        var i = (y * Width + x) * 4;
        rgba[i] = (byte)(rgba[i] + (c.R - rgba[i]) * cover);
        rgba[i + 1] = (byte)(rgba[i + 1] + (c.G - rgba[i + 1]) * cover);
        rgba[i + 2] = (byte)(rgba[i + 2] + (c.B - rgba[i + 2]) * cover);
        rgba[i + 3] = 255;
    }
}
