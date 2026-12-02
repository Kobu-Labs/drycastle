using System.Buffers.Binary;
using System.Numerics;
using Drycastle.ShooterCore.Intel;
using Drycastle.ShooterCore.Net;

namespace Drycastle.ShooterCore.Soccer;

/// <summary>
/// The Footballer world entity (wire type 59): the owner field is its look (an opaque number the client turns into a body), the state byte a <see cref="FootballerState"/>,
/// the hp byte <c>alive | team &lt;&lt; 1 | role &lt;&lt; 2</c>. Its position is where its feet stand.
/// </summary>
public static class FootballerRules
{
    public const byte TypeId = 59;

    public static void Register(WorldEntityRegistry registry)
    {
        if (registry.Find(TypeId) == null) registry.Register(new WorldEntityDef(TypeId, "footballer", HasHp: true));
    }

    public static byte Hp(Footballer f) => (byte)((f.Alive ? 1 : 0) | (int)f.Team << 1 | (int)f.Role << 2);
    public static bool AliveOf(float hp) => ((int)hp & 1) != 0;
    public static SoccerTeam TeamOf(float hp) => (SoccerTeam)(((int)hp >> 1) & 1);
    public static FootballerRole RoleOf(float hp) => (FootballerRole)Math.Min(((int)hp >> 2) & 3, (int)FootballerRole.Forward);
    public static FootballerState StateOf(byte state) => state <= (byte)FootballerState.Dead ? (FootballerState)state : FootballerState.Standing;
}

/// <summary>The soccer ball world entity (wire type 62): the position is the ball's centre, the state byte its <see cref="BallPossession"/>. The client spins it by how far it rolled.</summary>
public static class SoccerBallRules
{
    public const byte TypeId = 62;

    public static void Register(WorldEntityRegistry registry)
    {
        if (registry.Find(TypeId) == null) registry.Register(new WorldEntityDef(TypeId, "soccer_ball", HasHp: false));
    }
}

/// <summary>A Footballer in the world: the match decides, this places it (the pitch's frame to the world, on the ground) and takes its hits (any hit kills).</summary>
public sealed class FootballerEntity : IWorldEntity
{
    readonly SoccerMatch _match;
    readonly Func<float, float, float> _ground;

    /// <param name="ground">The ground's height at a world x, z.</param>
    public FootballerEntity(SoccerMatch match, Footballer footballer, ushort look, ushort hitId, Func<float, float, float> ground)
    {
        _match = match; Footballer = footballer; Look = look; HitId = hitId; _ground = ground;
    }

    public Footballer Footballer { get; }
    public ushort Look { get; }
    /// <summary>The id the weapon paths know it by (in the citizens' range, <see cref="Citizens.CitizenRules.FirstFootballerHitId"/> up).</summary>
    public ushort HitId { get; }
    public byte TypeId => FootballerRules.TypeId;
    public ushort Owner => 0;
    public WorldDespawnReason? Ended { get; private set; }

    public Vector3 Feet
    {
        get
        {
            var flat = _match.Pitch.ToWorld(Footballer.Position, 0);
            return flat with { Y = _ground(flat.X, flat.Z) };
        }
    }

    public float Yaw => _match.Pitch.WorldYaw(Footballer.Facing);

    public void End() => Ended ??= WorldDespawnReason.Removed;

    public void Tick(float dt) { }

    public void OnDamage(float amount, ushort attacker)
    {
        if (amount > 0) _match.Kill(Footballer.Index, attacker);
    }

    public WorldState Serialize() => WorldState.Make(Feet, Yaw, 0, Look, (byte)Footballer.State, FootballerRules.Hp(Footballer));
}

/// <summary>The ball in the world: its centre over the ground. It takes no damage (shots push it, <see cref="SoccerMatch.Push"/>).</summary>
public sealed class SoccerBallEntity : IWorldEntity
{
    readonly SoccerMatch _match;
    readonly Func<float, float, float> _ground;

    public SoccerBallEntity(SoccerMatch match, Func<float, float, float> ground) { _match = match; _ground = ground; }

    public byte TypeId => SoccerBallRules.TypeId;
    public ushort Owner => 0;
    public WorldDespawnReason? Ended { get; private set; }

    public Vector3 Centre
    {
        get
        {
            var b = _match.Ball;
            var flat = _match.Pitch.ToWorld(b.Position, 0);
            return flat with { Y = _ground(flat.X, flat.Z) + _match.Config.BallRadiusM + b.Height };
        }
    }

    public void End() => Ended ??= WorldDespawnReason.Removed;
    public void Tick(float dt) { }
    public void OnDamage(float amount, ushort attacker) { }
    public WorldState Serialize() => WorldState.Make(Centre, 0, 0, 0, (byte)_match.Ball.Possession, 0);
}

/// <summary>
/// The scoreboard and the pitch (<see cref="EventKind.SoccerState"/>, to everyone on a change and to a joiner): whether a match is on, its phase, the score, the clock (the client runs it on between
/// messages), and where the pitch is, so the client puts the scoreboard beside it.
/// </summary>
public readonly record struct SoccerBoard(bool Active, SoccerPhase Phase, byte Home, byte Away, float ClockLeft, Vector3 Centre, float Yaw, float Length, float Width, float GoalWidth, float GoalHeight)
{
    public static SoccerBoard Off => new(false, SoccerPhase.KickOff, 0, 0, 0, Vector3.Zero, 0, 1, 1, 1, 1);

    /// <summary>The pitch it names (an off board's is a 1 m stand-in).</summary>
    public Pitch Pitch => new(Centre, Yaw, Length, Width, GoalWidth, GoalHeight);
}

/// <summary>A sound or effect of the match at a world point (<see cref="EventKind.SoccerFx"/>, to everyone).</summary>
public enum SoccerFxKind : byte { Kick = 0, Save = 1, Tackle = 2, WhistleKickOff = 3, WhistleGoal = 4, WhistleFullTime = 5, Goal = 6 }

public readonly record struct SoccerFx(SoccerFxKind Kind, Vector3 At);

/// <summary>The codecs of the Soccer event's messages (kinds 34 and 35).</summary>
public static class SoccerCodec
{
    const int BoardSize = 4 + 4 + 4 * 3 + 4 * 5;

    /// <summary>u8 flags (bit 0 active), u8 phase, u8 home, u8 away, f32 clock, f32 centre x, y, z, f32 yaw, length, width, goal width, goal height.</summary>
    public static byte[] EncodeBoard(SoccerBoard b)
    {
        var p = new byte[BoardSize];
        p[0] = (byte)(b.Active ? 1 : 0); p[1] = (byte)b.Phase; p[2] = b.Home; p[3] = b.Away;
        var s = p.AsSpan(4);
        foreach (var v in new[] { b.ClockLeft, b.Centre.X, b.Centre.Y, b.Centre.Z, b.Yaw, b.Length, b.Width, b.GoalWidth, b.GoalHeight }) { BinaryPrimitives.WriteSingleLittleEndian(s, v); s = s[4..]; }
        return p;
    }

    public static SoccerBoard? DecodeBoard(ReadOnlySpan<byte> p)
    {
        if (p.Length != BoardSize || p[1] > (byte)SoccerPhase.FullTime) return null;
        var f = new float[9];
        for (var i = 0; i < 9; i++) f[i] = BinaryPrimitives.ReadSingleLittleEndian(p[(4 + i * 4)..]);
        if (!(f[5] > 0) || !(f[6] > 0) || !(f[7] > 0) || f[7] > f[6] || !(f[8] > 0)) return null;
        return new SoccerBoard((p[0] & 1) != 0, (SoccerPhase)p[1], p[2], p[3], f[0], new Vector3(f[1], f[2], f[3]), f[4], f[5], f[6], f[7], f[8]);
    }

    /// <summary>u8 kind, f32 x, y, z.</summary>
    public static byte[] EncodeFx(SoccerFx fx)
    {
        var p = new byte[13];
        p[0] = (byte)fx.Kind;
        BinaryPrimitives.WriteSingleLittleEndian(p.AsSpan(1), fx.At.X);
        BinaryPrimitives.WriteSingleLittleEndian(p.AsSpan(5), fx.At.Y);
        BinaryPrimitives.WriteSingleLittleEndian(p.AsSpan(9), fx.At.Z);
        return p;
    }

    public static SoccerFx? DecodeFx(ReadOnlySpan<byte> p) =>
        p.Length != 13 || p[0] > (byte)SoccerFxKind.Goal ? null
            : new SoccerFx((SoccerFxKind)p[0], new Vector3(BinaryPrimitives.ReadSingleLittleEndian(p[1..]), BinaryPrimitives.ReadSingleLittleEndian(p[5..]), BinaryPrimitives.ReadSingleLittleEndian(p[9..])));

    /// <summary>The Soccer event's entry on the intel board: where the pitch is, until full time.</summary>
    public const string IntelId = "soccer";

    public static IntelEvent Intel(double now, Vector2 where, double endsAt) => new(
        IntelId, "soccer", "Village football match",
        "The village teams are playing on the football pitch. Score a goal yourself: a shot or a car can put the ball in the net, and a lucky goal may turn up something rare.",
        new[] { "Footballers die to any hit", "Kill every player and the match is off" },
        now, where, EndsAt: endsAt);
}
