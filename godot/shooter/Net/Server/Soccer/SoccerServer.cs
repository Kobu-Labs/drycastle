using Godot;
using Drycastle.Shooter.Net.Server.CarPool;
using Drycastle.Shooter.Net.Server.Intel;
using Drycastle.ShooterCore.Chat;
using Drycastle.ShooterCore.Citizens;
using Drycastle.ShooterCore.Events;
using Drycastle.ShooterCore.Fsm;
using Drycastle.ShooterCore.Movement;
using Drycastle.ShooterCore.Match;
using Drycastle.ShooterCore.Net;
using Drycastle.ShooterCore.Soccer;
using Drycastle.ShooterCore.Weapons;
using Drycastle.ShooterCore.Wildlife;
using NVec2 = System.Numerics.Vector2;
using NVec3 = System.Numerics.Vector3;

namespace Drycastle.Shooter.Net.Server.Soccer;

/// <summary>
/// The Soccer event on the server (#509, GLOSSARY "Soccer event"): <c>/event soccer</c> puts two teams of Footballers (world entities 59) and a ball (62) on the map's Pitch and runs a
/// <see cref="SoccerMatch"/>. Players move the ball with their shots (<see cref="Shot"/>), blasts (<see cref="Blast"/>), vehicles and their feet (<see cref="AfterVehicles"/>). A goal whose last
/// touch was a player's may leave futbalitrine in the goal (<see cref="SoccerConfig.FutbalitrineChance"/>). There is no win: full time ends the event (the board stays a while), killing every
/// Footballer cancels it silently, and so does a new round. Footballers are hit like citizens (ids <see cref="CitizenRules.FirstFootballerHitId"/> up, any hit kills, a hit marker only).
/// <c>/soccer here</c> plays a test match on a pitch laid out where the admin stands, for a map without one.
/// </summary>
internal sealed class SoccerServer : ICitizenHits
{
    const string MineralId = "futbalitrine";
    /// <summary>The board and the players stay this long after full time, then the event ends.</summary>
    const float FullTimeLingerSeconds = 20;
    const float BoardResendSeconds = 10;
    /// <summary>A bullet through the ball adds this much speed along its path (and a little lift); a blast's push at its centre, less with distance.</summary>
    const float ShotPush = 7, ShotLift = 1.2f, BlastPush = 22;
    /// <summary>A player on foot moves the ball when it is this close to the feet.</summary>
    const float FootReachM = 0.6f;
    /// <summary>The pitch /soccer here lays out (metres).</summary>
    const float TestLength = 50, TestWidth = 30, TestGoalWidth = 5, TestGoalHeight = 2;

    readonly ServerContext _ctx;
    readonly SoccerFile _data;
    readonly EventBook _events;
    readonly IntelServer _intel;
    readonly Func<IReadOnlyList<Pitch>> _pitches;
    readonly Drycastle.MapLoader.MapLoader? _map;
    readonly Fleet _fleet;
    readonly Random _rng;
    readonly Action<MineralDrop> _drop;

    readonly List<FootballerEntity> _players = new();
    readonly Dictionary<ushort, FootballerEntity> _byHit = new();
    SoccerMatch? _match;
    SoccerBallEntity? _ball;
    float _sinceFullTime, _boardAge;
    Change<(SoccerPhase, int, int)> _board;

    /// <param name="pitches">The map's pitches (soccer_pitch.json); the first is played on.</param>
    /// <param name="drop">Leaves a mineral in the world (<c>MineralsServer.OnDropped</c>).</param>
    public SoccerServer(ServerContext ctx, SoccerFile data, EventBook events, IntelServer intel, Func<IReadOnlyList<Pitch>> pitches, Drycastle.MapLoader.MapLoader? map, Fleet fleet, Random rng, Action<MineralDrop> drop)
    {
        _ctx = ctx; _data = data; _events = events; _intel = intel; _pitches = pitches; _map = map; _fleet = fleet; _rng = rng; _drop = drop;
        FootballerRules.Register(WorldEntityRegistry.Shared);
        SoccerBallRules.Register(WorldEntityRegistry.Shared);
    }

    public bool Running => _match != null;

    // ---- the lifecycle ----

    /// <summary>"/event soccer": a match on the map's pitch.</summary>
    public void Start(ServerClient? admin)
    {
        if (_pitches().FirstOrDefault() is not { } pitch)
        {
            _ctx.ChatTo(admin, ChatLineKind.Error, "This map has no soccer pitch yet (edits.json soccer_pitches). /soccer here plays a test match where you stand.");
            return;
        }
        Begin(admin, pitch);
    }

    /// <summary>"/soccer here": a test pitch across the admin's view, its near touchline a few metres ahead. "/soccer end": the match ends now. "/soccer state": the phase and the score.</summary>
    public void Chat(ServerClient c, IReadOnlyList<string> args)
    {
        switch (args.Count > 0 ? args[0] : "state")
        {
            case "here":
            {
                var at = c.Body.GlobalPosition;
                var yaw = c.Body.Yaw; // Godot: 0 faces -Z
                var ahead = new NVec2(-Mathf.Sin(yaw), -Mathf.Cos(yaw));
                var centre = new NVec2(at.X, at.Z) + ahead * (TestWidth / 2 + 6);
                var mapYaw = Mathf.Atan2(-ahead.Y, ahead.X) + Mathf.Pi / 2; // the length runs across the view
                var y = Ground(centre.X, centre.Y, at.Y);
                Begin(c, new Pitch(new NVec3(centre.X, y, centre.Y), mapYaw, TestLength, TestWidth, TestGoalWidth, TestGoalHeight));
                break;
            }
            case "end":
                if (_match == null) { _ctx.ChatTo(c, ChatLineKind.Info, "No soccer match is on."); return; }
                Finish($"ended by {c.Name}");
                _ctx.ChatTo(c, ChatLineKind.Info, "The soccer match is over.");
                break;
            default:
                _ctx.ChatTo(c, ChatLineKind.Info, _match == null ? "No soccer match is on."
                    : $"Soccer: {_match.Phase}, {_match.Score(SoccerTeam.Home)}:{_match.Score(SoccerTeam.Away)}, {_match.ClockLeft:0} s left, {_match.AliveCount} Footballers alive.");
                break;
        }
    }

    void Begin(ServerClient? admin, Pitch pitch)
    {
        if (_events.WhyNotStart(EventBook.Soccer) is { } busy) { _ctx.ChatTo(admin, ChatLineKind.Error, busy); return; }
        if (_ctx.Match.Phase != MatchPhase.Running) { _ctx.ChatTo(admin, ChatLineKind.Error, "No round is running."); return; }
        var match = new SoccerMatch(_data.Match, pitch, _rng.Next());
        var centreY = pitch.Centre.Y;
        float GroundAt(float x, float z) => Ground(x, z, centreY);
        foreach (var f in match.Footballers)
        {
            var e = new FootballerEntity(match, f, (ushort)_rng.Next(1, ushort.MaxValue), (ushort)(CitizenRules.FirstFootballerHitId + f.Index), GroundAt);
            if (_ctx.Match.Entities.Spawn(e) == null) { Clear(); _ctx.ChatTo(admin, ChatLineKind.Error, "The world has no room for the Footballers (entity limit)."); return; }
            _players.Add(e);
            _byHit[e.HitId] = e;
        }
        _ball = new SoccerBallEntity(match, GroundAt);
        if (_ctx.Match.Entities.Spawn(_ball) == null) { Clear(); _ctx.ChatTo(admin, ChatLineKind.Error, "The world has no room for the ball (entity limit)."); return; }

        _match = match;
        match.Kicked += f => Fx(SoccerFxKind.Kick, BallWorld());
        match.Saved += k => Fx(SoccerFxKind.Save, BallWorld());
        match.Tackled += (t, _) => Fx(SoccerFxKind.Tackle, BallWorld());
        match.Whistled += w => Fx(w switch { SoccerWhistle.Goal => SoccerFxKind.WhistleGoal, SoccerWhistle.FullTime => SoccerFxKind.WhistleFullTime, _ => SoccerFxKind.WhistleKickOff }, pitch.Centre);
        match.Goal += OnGoal;
        _sinceFullTime = 0;
        _board.Reset();
        _events.Start(EventBook.Soccer, _ctx.Now);
        _intel.Announce(SoccerCodec.Intel(_ctx.Now, new NVec2(pitch.Centre.X, pitch.Centre.Z), _ctx.Now + _data.Match.MatchSeconds + 30));
        SendBoard();
        _ctx.ChatTo(admin, ChatLineKind.Info, $"{ServerContext.Starter(admin)} started the soccer match: {match.Footballers.Count} Footballers, {_data.Match.MatchSeconds / 60:0.#} minutes.");
        GD.Print($"server: soccer match started by {ServerContext.Starter(admin)} #{admin?.Id ?? 0} on a {pitch.Length:0}x{pitch.Width:0} m pitch at ({pitch.Centre.X:F0},{pitch.Centre.Y:F0},{pitch.Centre.Z:F0})");
    }

    /// <summary>"/event current end": the match is over now (there is no win to pay).</summary>
    public void End(ServerClient c)
    {
        if (_match == null) { _ctx.ChatTo(c, ChatLineKind.Info, "No event is running."); return; }
        _ctx.ChatTo(c, ChatLineKind.Info, $"{c.Name} ended the soccer match.");
        Finish($"ended by {c.Name}");
    }

    /// <summary>"/event current cancel": the same, nothing is paid either way.</summary>
    public void Cancel(ServerClient c)
    {
        if (_match == null) { _ctx.ChatTo(c, ChatLineKind.Info, "No event is running."); return; }
        _ctx.ChatTo(c, ChatLineKind.Info, $"{c.Name} cancelled the soccer match.");
        Finish($"cancelled by {c.Name}");
    }

    /// <summary>A new round: the match is over with the old one (the match already cleared the entities).</summary>
    public void RoundReset()
    {
        if (_match != null) Finish("the round ended");
    }

    void Finish(string why)
    {
        _events.End(EventBook.Soccer, EventPhase.Despawned, _ctx.Now);
        _intel.Withdraw(SoccerCodec.IntelId);
        var score = _match == null ? "" : $" at {_match.Score(SoccerTeam.Home)}:{_match.Score(SoccerTeam.Away)}";
        Clear();
        _ctx.Broadcast(EventKind.SoccerState, SoccerCodec.EncodeBoard(SoccerBoard.Off));
        GD.Print($"server: soccer match over{score}: {why}");
    }

    void Clear()
    {
        foreach (var p in _players) p.End();
        _ball?.End();
        _players.Clear();
        _byHit.Clear();
        _ball = null;
        _match = null;
    }

    /// <summary>Once a tick: the match, its end (full time, every Footballer dead), and the board.</summary>
    public void Tick(float dt)
    {
        if (_match is not { } m) return;
        m.Tick(dt);
        if (m.AllDead) { Finish("every Footballer was killed"); return; } // silently: no line to anybody
        if (m.Phase == SoccerPhase.FullTime && (_sinceFullTime += dt) >= FullTimeLingerSeconds) { Finish("full time"); return; }
        _boardAge += dt;
        if (_board.Update((m.Phase, m.Score(SoccerTeam.Home), m.Score(SoccerTeam.Away))) || _boardAge >= BoardResendSeconds) SendBoard();
    }

    void SendBoard()
    {
        _boardAge = 0;
        _ctx.Broadcast(EventKind.SoccerState, SoccerCodec.EncodeBoard(Board()));
    }

    SoccerBoard Board()
    {
        if (_match is not { } m) return SoccerBoard.Off;
        var p = m.Pitch;
        return new SoccerBoard(true, m.Phase, (byte)Math.Min(255, m.Score(SoccerTeam.Home)), (byte)Math.Min(255, m.Score(SoccerTeam.Away)), m.ClockLeft, p.Centre, p.Yaw, p.Length, p.Width, p.GoalWidth, p.GoalHeight);
    }

    /// <summary>The board to a joiner (only while a match is on: a client starts with none).</summary>
    public void SendOnJoin(ServerClient c)
    {
        if (_match != null) _ctx.SendEvent(c, EventKind.SoccerState, SoccerCodec.EncodeBoard(Board()));
    }

    void OnGoal(SoccerGoal g)
    {
        var m = _match!;
        var at = m.Pitch.ToWorld(g.Where, 0);
        at.Y = Ground(at.X, at.Z, m.Pitch.Centre.Y);
        Fx(SoccerFxKind.Goal, at);
        if (!g.ByPlayer) return;
        var who = _ctx.Players.TryGetValue(g.Player, out var c) ? c.Name : "A player";
        var team = g.For == SoccerTeam.Home ? "the home side" : "the away side";
        _ctx.Broadcast(EventKind.ChatLine, ChatEvents.EncodeLine(new ChatLine(ChatLineKind.Info, "", $"{who} scored a goal for {team}!")));
        if (_rng.NextDouble() >= _data.Match.FutbalitrineChance) { GD.Print($"server: soccer: #{g.Player} scored, no futbalitrine this time"); return; }
        _drop(new MineralDrop(MineralId, at + new NVec3(0, 0.05f, 0), 0));
        GD.Print($"server: soccer: #{g.Player} scored, futbalitrine lies in the goal at ({at.X:F0},{at.Y:F0},{at.Z:F0})");
    }

    // ---- what players do to the ball ----

    /// <summary>A bullet or pellet from <paramref name="from"/> along <paramref name="along"/> (unit) for <paramref name="length"/> metres: through the ball, it pushes it along its path.</summary>
    public void Shot(ushort shooter, NVec3 from, NVec3 along, float length)
    {
        if (_match is not { } m || _ball == null) return;
        var c = _ball.Centre;
        var r = m.Config.BallRadiusM * 1.6f; // a little forgiving: the ball is small and moving
        var t = NVec3.Dot(c - from, along);
        if (t < 0 || t > length || NVec3.DistanceSquared(from + along * t, c) > r * r) return;
        var dir = m.Pitch.ToLocalDir(new NVec2(along.X, along.Z));
        var lift = ShotLift + MathF.Max(0, along.Y) * ShotPush; // the most a shot lifts it: pellets of one blast do not stack it
        m.Push(dir * ShotPush, MathF.Max(0, lift - m.Ball.VerticalSpeed), shooter);
    }

    /// <summary>A blast at <paramref name="at"/> of <paramref name="radius"/>: the ball flies away from it, harder the nearer it is.</summary>
    public void Blast(NVec3 at, float radius)
    {
        if (_match is not { } m || _ball == null || !(radius > 0)) return;
        var c = _ball.Centre;
        var d = c - at;
        var dist = d.Length();
        if (dist > radius) return;
        var share = 1 - dist / radius;
        var flat = new NVec2(d.X, d.Z);
        var dir = flat.LengthSquared() > 1e-4f ? NVec2.Normalize(flat) : new NVec2(1, 0);
        m.Push(m.Pitch.ToLocalDir(dir) * BlastPush * share, BlastPush * 0.5f * share, 0);
    }

    /// <summary>After the vehicles moved: a vehicle that drives into the ball sends it on at its speed; a player on foot who runs into it nudges it on (a dribble of sorts).</summary>
    public void AfterVehicles()
    {
        if (_match is not { } m || _ball == null || m.Ball.Possession == BallPossession.Held) return;
        var c = _ball.Centre;
        var r = m.Config.BallRadiusM;
        var ballVel = m.Pitch.ToWorldDir(m.Ball.Velocity);
        foreach (var car in _fleet.Cars)
        {
            if (car.Destroyed || car.Retired || car.Flies || car.Afloat) continue;
            var v3 = CarPose.Velocity(car);
            var v = new NVec2(v3.X, v3.Z);
            if (v.LengthSquared() < 0.25f) continue;
            var p = car.GlobalPosition;
            if (c.Y < p.Y - 1 || c.Y > p.Y + 3) continue;
            var fwd = new NVec2(-Mathf.Sin(car.State.Yaw), -Mathf.Cos(car.State.Yaw));
            var right = new NVec2(-fwd.Y, fwd.X);
            var d = new NVec2(c.X - p.X, c.Z - p.Z);
            var a = NVec2.Dot(d, fwd); var s = NVec2.Dot(d, right);
            if (MathF.Abs(a) > car.HalfLength + r || MathF.Abs(s) > car.HalfWidth + r) continue;
            var normal = MathF.Abs(a) / car.HalfLength > MathF.Abs(s) / car.HalfWidth ? fwd * MathF.Sign(a) : right * MathF.Sign(s);
            var target = v * 1.25f + normal * 1.5f;
            if (NVec2.Dot(ballVel - v, normal) >= 1.5f) continue; // already leaving it
            var driver = _fleet.OccupantAt(car, 0)?.Id ?? 0;
            m.Push(m.Pitch.ToLocalDir(target - ballVel), 1 + v.Length() * 0.05f, driver);
            return;
        }
        foreach (var pl in _ctx.Players.Values)
        {
            if (!_ctx.IsAlive(pl.Id)) continue;
            var p = pl.Body.GlobalPosition;
            if (MathF.Abs(c.Y - r - p.Y) > 0.6f) continue;
            var d = new NVec2(c.X - p.X, c.Z - p.Z);
            if (d.LengthSquared() > FootReachM * FootReachM) continue;
            var v = new NVec2(pl.Body.Velocity.X, pl.Body.Velocity.Z);
            var speed = v.Length();
            if (speed < 0.5f) continue;
            var dir = d.LengthSquared() > 1e-4f ? NVec2.Normalize(d) : v / speed;
            var target = dir * MathF.Max(speed * 1.6f, 2.5f);
            if (NVec2.Dot(ballVel, dir) >= target.Length() * 0.8f) continue; // it is already rolling away from the feet
            m.Push(m.Pitch.ToLocalDir(target - ballVel), 0.3f, pl.Id);
            return;
        }
    }

    // ---- hits ----

    /// <summary>The living Footballers as hit targets (they move at a run: not rewound).</summary>
    public void AddTargets(List<HitTarget> into)
    {
        foreach (var p in _players)
            if (p.Footballer.Alive) into.Add(new HitTarget(p.HitId, p.Feet, p.Footballer.State == FootballerState.Collapsed ? Stance.Crouch : Stance.Stand, p.Yaw));
    }

    public DamageResult Hit(ushort hitId, ushort attacker, float amount)
    {
        if (_match == null || !_byHit.TryGetValue(hitId, out var p) || !p.Footballer.Alive || !(amount > 0)) return DamageResult.Ignored;
        p.OnDamage(amount, attacker);
        GD.Print($"server: #{attacker} killed a Footballer ({p.Footballer.Team} {p.Footballer.Role})");
        return DamageResult.Killed;
    }

    // ---- helpers ----

    NVec3 BallWorld() => _ball?.Centre ?? NVec3.Zero;

    void Fx(SoccerFxKind kind, NVec3 at) => _ctx.Broadcast(EventKind.SoccerFx, SoccerCodec.EncodeFx(new SoccerFx(kind, at)));

    float Ground(float x, float z, float fallback) => _map?.GroundHeight(x, z) is { } y && float.IsFinite(y) ? y : fallback;
}
