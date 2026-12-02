using Drycastle.ShooterCore.Data;

namespace Drycastle.ShooterCore.Soccer;

/// <summary>
/// The Soccer event's match (soccer.json, <c>match</c>): teams, footballers, the ball, the keeper and the clock. Lengths are metres, speeds metres per second, times seconds,
/// angles degrees. Skill (0..1) scales every error and roll: a footballer's own value is drawn in <see cref="SkillMin"/>..<see cref="SkillMax"/>.
/// </summary>
public sealed class SoccerConfig
{
    /// <summary>Footballers a side, the keeper included.</summary>
    public int TeamSize { get; set; } = 6;
    /// <summary>Game time of a match (no halves).</summary>
    public float MatchSeconds { get; set; } = 300;
    public float JogSpeed { get; set; } = 3.2f;
    public float RunSpeed { get; set; } = 5.6f;
    /// <summary>Speed with the ball at the feet.</summary>
    public float DribbleSpeed { get; set; } = 4.4f;
    /// <summary>Each footballer moves at the speeds times a factor within this share either way.</summary>
    public float SpeedJitter { get; set; } = 0.08f;
    public float TurnRateDegPerS { get; set; } = 540;
    public float SkillMin { get; set; } = 0.45f;
    public float SkillMax { get; set; } = 0.95f;

    /// <summary>How far from the feet a footballer reaches the ball (a trap, a kick, a tackle).</summary>
    public float ReachM { get; set; } = 0.9f;
    /// <summary>A kick's swing (the Kicking state), and the time after it the footballer cannot touch the ball again.</summary>
    public float KickSeconds { get; set; } = 0.35f;
    public float KickRecoverSeconds { get; set; } = 0.7f;
    /// <summary>The ball is played on the ground up to this height.</summary>
    public float KickHeightM { get; set; } = 0.7f;
    /// <summary>The ball rides this far ahead of a dribbler's feet, wobbling this much to the sides.</summary>
    public float DribbleAheadM { get; set; } = 0.55f;
    public float DribbleWobbleM { get; set; } = 0.12f;
    /// <summary>Time between a dribbler's choices (shoot, pass, clear, go on), each drawn in min..max.</summary>
    public float DecideMinSeconds { get; set; } = 0.6f;
    public float DecideMaxSeconds { get; set; } = 1.4f;
    /// <summary>An opponent nearer than this presses: errors grow, a pass or clearance comes sooner.</summary>
    public float PressureM { get; set; } = 3.5f;

    /// <summary>Trap: the chance to control a ball that reaches the feet is skill times this, less a share per m/s above the easy speed. A failed trap is a heavy touch.</summary>
    public float TrapBase { get; set; } = 1.1f;
    public float TrapEasySpeed { get; set; } = 6;
    public float TrapSpeedPenalty { get; set; } = 0.05f;
    /// <summary>Tackle: the chance is this, plus the tackler's skill less the dribbler's; a beaten tackler waits the cooldown.</summary>
    public float TackleChance { get; set; } = 0.35f;
    public float TackleCooldownSeconds { get; set; } = 1.2f;

    public float ShootRangeM { get; set; } = 22;
    public float ShootSpeed { get; set; } = 17;
    /// <summary>Upward speed of a shot at most (times 1.5 - skill: a poor shooter blasts over).</summary>
    public float ShootLiftMax { get; set; } = 7;
    public float PassSpeedMin { get; set; } = 6;
    public float PassSpeedMax { get; set; } = 17;
    /// <summary>Passes longer than this are lofted.</summary>
    public float PassLongM { get; set; } = 26;
    public float PassMaxM { get; set; } = 40;
    public float LobLift { get; set; } = 6;
    public float ClearSpeed { get; set; } = 18;
    public float ClearLift { get; set; } = 7;
    /// <summary>Aim error of a kick at skill 0.5 and no pressure (more for less skill, up to twice under pressure); power error the same way, as a share.</summary>
    public float AimErrorDeg { get; set; } = 7;
    public float PowerError { get; set; } = 0.15f;
    /// <summary>The chance of a miskick at skill 0.5 and no pressure: weak and wild.</summary>
    public float MiskickChance { get; set; } = 0.04f;

    /// <summary>The ball: rolling slows it, air slows it a little; a bounce keeps this share of the fall speed.</summary>
    public float BallRollDecel { get; set; } = 2.4f;
    public float BallAirDrag { get; set; } = 0.08f;
    public float BallBounce { get; set; } = 0.45f;
    /// <summary>Restitution of the ball off a goal post or the crossbar.</summary>
    public float FrameBounce { get; set; } = 0.6f;
    public float BallRadiusM { get; set; } = 0.11f;
    public float Gravity { get; set; } = 9.81f;
    /// <summary>Players' pushes (shots, pellets, blasts, vehicles) add up to this ball speed at most: a shotgun's pellets or a burst do not send it off the map.</summary>
    public float BallMaxSpeed { get; set; } = 32;

    /// <summary>The keeper: how far it stands off the line, how deep its box reaches, how far it dives, its save chances against a player's and a footballer's shot, how long it holds a ball.</summary>
    public float KeeperDepthM { get; set; } = 1.6f;
    public float KeeperBoxM { get; set; } = 7;
    public float KeeperDiveM { get; set; } = 1.8f;
    public float KeeperSaveChance { get; set; } = 0.5f;
    public float KeeperSaveChanceFootballer { get; set; } = 0.65f;
    public float KeeperHoldSeconds { get; set; } = 1.5f;

    /// <summary>Both teams run onto the pitch from this far outside its +y touchline (the stand side: the clubhouse stands on it) to their kickoff spots; 0 puts them on the spots at once.</summary>
    public float WalkOnM { get; set; } = 4;
    public float CentreCircleM { get; set; } = 7;
    public float KickOffMinSeconds { get; set; } = 2.5f;
    public float KickOffMaxSeconds { get; set; } = 12;
    public float GoalSeconds { get; set; } = 5;
    /// <summary>A ball out of play farther than this from the pitch, or out longer than the seconds, goes back to the centre spot.</summary>
    public float FetchMaxM { get; set; } = 40;
    public float OutMaxSeconds { get; set; } = 30;
    /// <summary>Footballers keep this far apart.</summary>
    public float SpacingM { get; set; } = 1.3f;

    /// <summary>The chance that a goal a player scored (the last touch was a player's) leaves futbalitrine in the goal.</summary>
    public float FutbalitrineChance { get; set; } = 0.5f;
}

/// <summary>
/// The shirt colours of the two teams (soccer.json, <c>kits</c>), as "#rrggbb": a Footballer's jersey on the client. A keeper wears a darker shade of its team's colour,
/// so it reads as the keeper and still as that team.
/// </summary>
public sealed class SoccerKits
{
    public string Home { get; set; } = "#b8322b";
    public string Away { get; set; } = "#2f6fd1";
    public string KeeperHome { get; set; } = "#6b1a16";
    public string KeeperAway { get; set; } = "#173a73";

    /// <summary>The jersey of a team (<paramref name="keeper"/>: the keeper's), as the file spells it.</summary>
    public string Of(SoccerTeam team, bool keeper) => team == SoccerTeam.Home ? (keeper ? KeeperHome : Home) : (keeper ? KeeperAway : Away);

    /// <summary>"#rrggbb" to its red, green and blue (0..255); null when it is not that.</summary>
    public static (byte R, byte G, byte B)? Parse(string hex) =>
        hex.Length == 7 && hex[0] == '#' && int.TryParse(hex.AsSpan(1), System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out var v)
            ? ((byte)(v >> 16), (byte)(v >> 8), (byte)v)
            : null;
}

/// <summary>soccer.json, schema version 1: the Soccer event's match and the teams' kits.</summary>
public sealed class SoccerFile : IVersioned
{
    public int Version { get; set; }
    public SoccerConfig Match { get; set; } = new();
    public SoccerKits Kits { get; set; } = new();

    public static SoccerFile Load(string path) => Validate(DataFile.Load<SoccerFile>(path));

    public static SoccerFile Parse(string json) => Validate(DataFile.Parse<SoccerFile>(json, "soccer.json"));

    public static SoccerFile Validate(SoccerFile f)
    {
        const string F = "soccer.json";
        var m = f.Match;
        foreach (var (name, v) in new[] { ("home", f.Kits.Home), ("away", f.Kits.Away), ("keeper_home", f.Kits.KeeperHome), ("keeper_away", f.Kits.KeeperAway) })
            if (SoccerKits.Parse(v ?? "") == null) throw new DataFileException($"{F}: kits.{name} is a colour as #rrggbb");
        if (m.TeamSize is < 1 or > 11) throw new DataFileException($"{F}: match.team_size is 1..11");
        if (!(m.MatchSeconds > 0) || !(m.JogSpeed > 0) || !(m.RunSpeed >= m.JogSpeed) || !(m.DribbleSpeed > 0) || !(m.TurnRateDegPerS > 0))
            throw new DataFileException($"{F}: match: match_seconds, the speeds and turn_rate_deg_per_s are positive, run_speed not below jog_speed");
        if (!(m.SpeedJitter is >= 0 and < 1) || !(m.SkillMin is >= 0 and <= 1) || !(m.SkillMax is >= 0 and <= 1) || m.SkillMax < m.SkillMin)
            throw new DataFileException($"{F}: match: speed_jitter 0..1, skill_min..skill_max within 0..1");
        if (!(m.ReachM > 0) || !(m.KickSeconds > 0) || !(m.KickRecoverSeconds >= 0) || !(m.DecideMinSeconds > 0) || m.DecideMaxSeconds < m.DecideMinSeconds)
            throw new DataFileException($"{F}: match: reach_m and kick_seconds are positive, decide_min_seconds positive and not above decide_max_seconds");
        foreach (var (name, v) in new[] { ("tackle_chance", m.TackleChance), ("keeper_save_chance", m.KeeperSaveChance), ("keeper_save_chance_footballer", m.KeeperSaveChanceFootballer), ("miskick_chance", m.MiskickChance), ("futbalitrine_chance", m.FutbalitrineChance), ("ball_bounce", m.BallBounce), ("frame_bounce", m.FrameBounce) })
            if (!(v is >= 0 and <= 1)) throw new DataFileException($"{F}: match.{name} is 0..1");
        if (!(m.ShootSpeed > 0) || !(m.PassSpeedMin > 0) || m.PassSpeedMax < m.PassSpeedMin || !(m.ClearSpeed > 0) || !(m.BallRollDecel > 0) || !(m.Gravity > 0) || !(m.BallMaxSpeed > 0))
            throw new DataFileException($"{F}: match: shoot, pass and clear speeds, ball_roll_decel, gravity and ball_max_speed are positive, pass_speed_min not above pass_speed_max");
        if (!(m.MatchSeconds > 0) || !(m.GoalSeconds >= 0) || !(m.KickOffMaxSeconds >= m.KickOffMinSeconds) || !(m.FetchMaxM > 0) || !(m.OutMaxSeconds > 0))
            throw new DataFileException($"{F}: match: goal_seconds is not negative, kick_off_max_seconds not below kick_off_min_seconds, fetch_max_m and out_max_seconds positive");
        if (!(m.WalkOnM >= 0)) throw new DataFileException($"{F}: match.walk_on_m is not negative");
        return f;
    }
}
