using Drycastle.Shooter.Menu;

namespace Drycastle.Shooter.Soccer;

/// <summary>English strings of the Soccer event's scoreboard. Registered with <see cref="Strings.Register"/>. Keys are prefixed soccer.</summary>
public static class SoccerStrings
{
    public static readonly (string Key, string Text)[] Table =
    {
        ("soccer.home", "HOME"),
        ("soccer.away", "AWAY"),
        ("soccer.phase.kick_off", "KICK-OFF"),
        ("soccer.phase.play", "IN PLAY"),
        ("soccer.phase.out", "BALL OUT"),
        ("soccer.phase.goal", "GOAL!"),
        ("soccer.phase.full_time", "FULL TIME"),
    };
}
