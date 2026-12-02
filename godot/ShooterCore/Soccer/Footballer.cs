using System.Numerics;
using Drycastle.ShooterCore.Fsm;

namespace Drycastle.ShooterCore.Soccer;

/// <summary>Where a Footballer plays: the keeper in goal, or a line of the formation.</summary>
public enum FootballerRole : byte { Keeper = 0, Defender = 1, Midfielder = 2, Forward = 3 }

/// <summary>What a Footballer is doing: the replicated state byte, the clip the client plays.</summary>
public enum FootballerState : byte { Standing = 0, Jogging = 1, Running = 2, Dribbling = 3, Kicking = 4, Holding = 5, Celebrating = 6, Collapsed = 7, Dead = 8 }

/// <summary>
/// One villager of the Soccer event (GLOSSARY "Footballer"). It knows who it is (team, role, its spot in the formation, how fast and how good it is) and where it is
/// in the pitch's frame; <see cref="SoccerMatch"/> decides what it does. Any hit kills it (the match's <see cref="SoccerMatch.Kill"/>); it never reacts to combat.
/// </summary>
public sealed class Footballer
{
    static readonly FootballerState[] Live =
    {
        FootballerState.Standing, FootballerState.Jogging, FootballerState.Running, FootballerState.Dribbling, FootballerState.Kicking,
        FootballerState.Holding, FootballerState.Celebrating, FootballerState.Collapsed,
    };

    public static readonly StateMachineSpec<FootballerState> Spec = BuildSpec();

    static StateMachineSpec<FootballerState> BuildSpec()
    {
        var b = StateMachineSpec<FootballerState>.Define("Footballer.State", "What a Footballer of the Soccer event is doing; the replicated state byte and the client's clip.", FootballerState.Standing);
        foreach (var s in Live) b.Allow(s, Live.Where(t => t != s).ToArray());
        return b.FromAnywhere(FootballerState.Dead)
            .Note(FootballerState.Standing, "In place, facing the ball.")
            .Note(FootballerState.Jogging, "Moving to its spot in the formation.")
            .Note(FootballerState.Running, "Chasing the ball, pressing a dribbler, or fetching a ball that went out.")
            .Note(FootballerState.Dribbling, "The ball at its feet: a dribble, or carrying it back onto the pitch.")
            .Note(FootballerState.Kicking, "The swing of a kick (a pass, a shot, a clearance); kick_seconds.")
            .Note(FootballerState.Holding, "A keeper with the ball in its hands, until it plays it (keeper_hold_seconds).")
            .Note(FootballerState.Celebrating, "Its team scored, or won at full time.")
            .Note(FootballerState.Collapsed, "Its team lost at full time: down on the grass.")
            .Note(FootballerState.Dead, "Killed by a hit (any hit kills); lies until the event ends.")
            .Build();
    }

    readonly StateMachine<FootballerState> _fsm = new(Spec);

    internal Footballer(int index, SoccerTeam team, FootballerRole role, Vector2 home, float speedFactor, float skill)
    {
        Index = index; Team = team; Role = role; Home = home; SpeedFactor = speedFactor; Skill = skill;
        Facing = team == SoccerTeam.Home ? 0 : MathF.PI;
    }

    public int Index { get; }
    public SoccerTeam Team { get; }
    public FootballerRole Role { get; }
    /// <summary>Its spot at kickoff, in its team's frame (x towards the goal it attacks, own half negative).</summary>
    public Vector2 Home { get; }
    public float SpeedFactor { get; }
    /// <summary>0..1: how good it is (aim, power, traps, tackles).</summary>
    public float Skill { get; }
    public Vector2 Position { get; internal set; }
    /// <summary>Its velocity over the last tick.</summary>
    public Vector2 Velocity { get; internal set; }
    /// <summary>Radians from the pitch's +x towards +y (<see cref="Pitch.WorldYaw"/> for the world).</summary>
    public float Facing { get; internal set; }
    public FootballerState State => _fsm.Current;
    public bool Alive => State != FootballerState.Dead;
    public bool IsKeeper => Role == FootballerRole.Keeper;
    public ushort Killer { get; private set; }

    /// <summary>After a kick, a failed trap or a beaten tackle: it cannot touch the ball until this runs out.</summary>
    internal Countdown Recover;
    /// <summary>A dribbler's next choice.</summary>
    internal Countdown Decide;
    /// <summary>The ball's strike this Footballer last rolled a trap on (one roll per strike).</summary>
    internal int TrappedStrike = -1;
    /// <summary>The forecast step at which it can reach the ball, and when (seconds), as of this tick.</summary>
    internal int Intercept;
    internal float Eta;

    internal bool Swinging => State == FootballerState.Kicking && !_fsm.Expired;
    internal bool HoldDone => State == FootballerState.Holding && _fsm.Expired;
    internal bool Enter(FootballerState s, float seconds = float.PositiveInfinity) => _fsm.Enter(s, seconds);

    internal void Tick(float dt)
    {
        if (!Alive) return;
        _fsm.Tick(dt);
        Recover.Tick(dt);
        Decide.Tick(dt);
    }

    internal void Die(ushort by)
    {
        Killer = by;
        Velocity = Vector2.Zero;
        _fsm.Enter(FootballerState.Dead);
    }
}
