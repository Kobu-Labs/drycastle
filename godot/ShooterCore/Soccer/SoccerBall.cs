using System.Numerics;
using Drycastle.ShooterCore.Fsm;

namespace Drycastle.ShooterCore.Soccer;

/// <summary>Who touched the ball last: nobody (a fresh ball at the centre spot), a Footballer, or a player (a shot, a vehicle).</summary>
public enum BallToucher : byte { None = 0, Footballer = 1, Player = 2 }

/// <summary>Whether the ball is free, at a Footballer's feet, or in a keeper's hands.</summary>
public enum BallPossession : byte { Loose = 0, Controlled = 1, Held = 2 }

/// <summary>
/// The ball of the Soccer event in the pitch's frame (<see cref="Pitch"/>): a point on the ground plane with a height, flying under gravity, bouncing and rolling to a stop.
/// While a Footballer controls it (<see cref="BallPossession.Controlled"/>: a dribble, or carrying it back onto the pitch) or a keeper holds it, the match places it and
/// it does not move by itself. <see cref="Strikes"/> counts every strike (a kick, a push, a deflection), so a roll made once per strike (a keeper's save, a trap) can tell
/// strikes apart.
/// </summary>
public sealed class SoccerBall
{
    public static readonly StateMachineSpec<BallPossession> Spec = StateMachineSpec<BallPossession>.Define("SoccerBall.Possession", "Whether the Soccer event's ball rolls free, is at a Footballer's feet, or is in a keeper's hands.", BallPossession.Loose)
        .Allow(BallPossession.Loose, BallPossession.Controlled, BallPossession.Held)
        .Allow(BallPossession.Controlled, BallPossession.Loose, BallPossession.Held)
        .Allow(BallPossession.Held, BallPossession.Loose)
        .Note(BallPossession.Loose, "Flies, bounces and rolls by itself.")
        .Note(BallPossession.Controlled, "At a Footballer's feet: a dribble, or carried back onto the pitch after it went out. A tackle or a push frees it.")
        .Note(BallPossession.Held, "In a keeper's hands after a save or a pick-up, until the keeper plays it. A push knocks it free.")
        .Build();

    readonly StateMachine<BallPossession> _fsm = new(Spec);

    public Vector2 Position { get; internal set; }
    /// <summary>Over the ground plane; also the holder's velocity while controlled, so a forecast follows the dribble.</summary>
    public Vector2 Velocity { get; internal set; }
    public float Height { get; internal set; }
    public float VerticalSpeed { get; internal set; }
    public BallToucher LastTouch { get; private set; }
    /// <summary>The player of the last touch, when it was a player's.</summary>
    public ushort LastPlayer { get; private set; }
    /// <summary>The team of the Footballer of the last touch, when it was a Footballer's.</summary>
    public SoccerTeam LastTeam { get; private set; }
    public int Strikes { get; private set; }
    public BallPossession Possession => _fsm.Current;
    /// <summary>The Footballer that controls or holds it; -1 while loose.</summary>
    public int Holder { get; private set; } = -1;
    public bool Loose => Possession == BallPossession.Loose;

    /// <summary>A Footballer's kick: the ball leaves with this velocity, whatever it had.</summary>
    internal void Kick(Vector2 v, float up, SoccerTeam team)
    {
        Release();
        Velocity = v; VerticalSpeed = up;
        LastTouch = BallToucher.Footballer; LastPlayer = 0; LastTeam = team;
        Strikes++;
    }

    /// <summary>A player's shot or vehicle: added to what it had, the flat speed no more than <paramref name="maxSpeed"/>.</summary>
    internal void Push(Vector2 dv, float up, ushort player, float maxSpeed)
    {
        Release();
        Velocity += dv; VerticalSpeed += up;
        if (Velocity.Length() > maxSpeed) Velocity = Vector2.Normalize(Velocity) * maxSpeed;
        LastTouch = BallToucher.Player; LastPlayer = player;
        Strikes++;
    }

    internal void Take(int holder, BallPossession how, SoccerTeam team)
    {
        _fsm.Enter(how);
        Holder = holder;
        VerticalSpeed = 0; Height = 0; Velocity = Vector2.Zero;
        LastTouch = BallToucher.Footballer; LastPlayer = 0; LastTeam = team;
    }

    internal void Release()
    {
        if (Loose) return;
        _fsm.Enter(BallPossession.Loose);
        Holder = -1;
    }

    /// <summary>Back to the centre spot (or <paramref name="at"/>), still, untouched.</summary>
    internal void Reset(Vector2 at)
    {
        Release();
        Position = at; Velocity = Vector2.Zero; Height = 0; VerticalSpeed = 0;
        LastTouch = BallToucher.None; LastPlayer = 0;
        Strikes++;
    }

    /// <summary>Stops it where it is (in the net).</summary>
    internal void Stop() { Velocity = Vector2.Zero; VerticalSpeed = 0; Height = 0; }

    /// <summary>A loose ball off a post or the crossbar of &lt;paramref name="pitch"/&gt;: bounced, and a new strike (the keeper gets another roll). True when it hit.</summary>
    internal bool Rebound(Pitch pitch, SoccerConfig cfg)
    {
        if (!Loose) return false;
        var (p, v, h, vz) = (Position, Velocity, Height, VerticalSpeed);
        if (!pitch.BounceOffFrame(ref p, ref v, ref h, ref vz, cfg.BallRadiusM, cfg.FrameBounce)) return false;
        (Position, Velocity, Height, VerticalSpeed) = (p, v, h, vz);
        Strikes++;
        return true;
    }

    /// <summary>A loose ball moves for <paramref name="dt"/>; a controlled or held one is the match's to place.</summary>
    public void Step(float dt, SoccerConfig cfg)
    {
        if (!Loose) return;
        var (p, v, h, vz) = (Position, Velocity, Height, VerticalSpeed);
        Advance(ref p, ref v, ref h, ref vz, dt, cfg);
        (Position, Velocity, Height, VerticalSpeed) = (p, v, h, vz);
    }

    /// <summary>
    /// Where the ball will be over the next <paramref name="into"/>.Length steps of <paramref name="step"/> seconds (index 0: now). A loose ball by its own physics,
    /// a controlled or held one going on at its holder's velocity.
    /// </summary>
    public void Forecast(Span<Vector2> into, float step, SoccerConfig cfg)
    {
        var (p, v, h, vz) = (Position, Velocity, Height, VerticalSpeed);
        for (var i = 0; i < into.Length; i++)
        {
            into[i] = p;
            if (Loose) Advance(ref p, ref v, ref h, ref vz, step, cfg);
            else p += v * step;
        }
    }

    static void Advance(ref Vector2 p, ref Vector2 v, ref float h, ref float vz, float dt, SoccerConfig cfg)
    {
        if (h > 0 || vz > 0)
        {
            vz -= cfg.Gravity * dt;
            h += vz * dt;
            v *= MathF.Max(0, 1 - cfg.BallAirDrag * dt);
            if (h <= 0)
            {
                h = 0;
                vz = vz < -1.5f ? -vz * cfg.BallBounce : 0;
                v *= 0.85f; // the bounce bites
            }
        }
        else
        {
            var speed = v.Length();
            if (speed > 0)
            {
                var s = MathF.Max(0, speed - cfg.BallRollDecel * dt);
                v = s > 0 ? v * (s / speed) : Vector2.Zero;
            }
        }
        p += v * dt;
    }
}
