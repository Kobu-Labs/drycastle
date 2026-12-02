using Godot;
using Drycastle.Shooter.Menu;
using Drycastle.ShooterCore.Soccer;

namespace Drycastle.Shooter.Soccer;

/// <summary>
/// What the scoreboard beside the pitch shows (<see cref="Scoreboard"/> draws this into the texture of its screen): the home score and the away score, each on a plate in
/// its team's kit colour with the team's name in words, and between them the clock (mm:ss) and the phase of the match. Laid out in pixels of the screen's own texture
/// (<see cref="PxPerMetre"/>) with the shared theme's sizes; the numbers are the display size so they read from across the pitch. The screen is not interactive and
/// nothing on it moves (no blinking), so there is nothing for reduce motion to take away. Rewritten only when something reads differently.
/// </summary>
public sealed partial class ScoreboardFace : PanelContainer
{
    /// <summary>Pixels of the screen texture per metre of the board (the viewport renders at twice this, sharp).</summary>
    public const float PxPerMetre = 110f;
    const int PlateMinWidth = 132;

    readonly Label _homeScore, _awayScore, _clock, _phase;
    (byte Home, byte Away, int Seconds, SoccerPhase Phase) _shown = (255, 255, -1, (SoccerPhase)255);

    public ScoreboardFace(SoccerKits kits)
    {
        Strings.Register();
        Theme = ShooterTheme.Build();
        ThemeTypeVariation = "IntelGlass";
        SetAnchorsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;
        ClipContents = true;

        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddChild(Plate(Strings.T("soccer.home"), kits.Home, out _homeScore));

        var middle = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, Alignment = BoxContainer.AlignmentMode.Center, MouseFilter = MouseFilterEnum.Ignore };
        _clock = Text("00:00", "IntelBig");
        _phase = Text("", "IntelHead");
        foreach (var l in new[] { _clock, _phase }) l.HorizontalAlignment = HorizontalAlignment.Center;
        middle.AddChild(_clock);
        middle.AddChild(_phase);
        row.AddChild(middle);

        row.AddChild(Plate(Strings.T("soccer.away"), kits.Away, out _awayScore));
        AddChild(row);
    }

    /// <summary>A team's plate: its name in words over its score, on the kit colour (the colour is never the only sign of which team it is).</summary>
    static PanelContainer Plate(string team, string kitHex, out Label score)
    {
        var plate = new PanelContainer { CustomMinimumSize = new Vector2(PlateMinWidth, 0), MouseFilter = MouseFilterEnum.Ignore };
        plate.AddThemeStyleboxOverride("panel", ShooterTheme.Box(Color.FromHtml(kitHex), ShooterTheme.Space, null, 0, 0));
        var col = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center, MouseFilter = MouseFilterEnum.Ignore };
        var name = Text(team, "IntelBody");
        name.HorizontalAlignment = HorizontalAlignment.Center;
        score = Text("0", "IntelDisplay");
        score.HorizontalAlignment = HorizontalAlignment.Center;
        col.AddChild(name);
        col.AddChild(score);
        plate.AddChild(col);
        return plate;
    }

    /// <summary>Shows the score, the clock (whole seconds left) and the phase; true when anything changed (the screen needs drawing again).</summary>
    public bool Show(byte home, byte away, int seconds, SoccerPhase phase)
    {
        if (_shown == (home, away, seconds, phase)) return false;
        if (_shown.Home != home) _homeScore.Text = home.ToString();
        if (_shown.Away != away) _awayScore.Text = away.ToString();
        if (_shown.Seconds != seconds) _clock.Text = $"{seconds / 60:00}:{seconds % 60:00}";
        if (_shown.Phase != phase)
        {
            _phase.Text = Strings.T(phase switch
            {
                SoccerPhase.KickOff => "soccer.phase.kick_off",
                SoccerPhase.Out => "soccer.phase.out",
                SoccerPhase.Goal => "soccer.phase.goal",
                SoccerPhase.FullTime => "soccer.phase.full_time",
                _ => "soccer.phase.play",
            });
            _phase.ThemeTypeVariation = phase is SoccerPhase.Goal or SoccerPhase.FullTime ? "IntelWarn" : "IntelHead"; // a goal and the end read in the warning tone, and in words
        }
        _shown = (home, away, seconds, phase);
        return true;
    }

    static Label Text(string s, string variation) => new() { Text = s, ThemeTypeVariation = variation, MouseFilter = MouseFilterEnum.Ignore };
}
