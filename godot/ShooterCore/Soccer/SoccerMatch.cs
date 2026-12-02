using System.Numerics;
using Drycastle.ShooterCore.Fsm;

namespace Drycastle.ShooterCore.Soccer;

/// <summary>Where a match is: lining up for a kickoff, in play, the ball out of play, a goal being celebrated, or over.</summary>
public enum SoccerPhase : byte { KickOff = 0, Play = 1, Out = 2, Goal = 3, FullTime = 4 }

/// <summary>The referee's whistle: a kickoff, a goal, the end of the match.</summary>
public enum SoccerWhistle : byte { KickOff = 0, Goal = 1, FullTime = 2 }

/// <summary>
/// A goal: into the goal <paramref name="Into"/> defends, counted for <paramref name="For"/>, and who touched the ball last. Only a goal whose last touch was a player's
/// (<see cref="ByPlayer"/>) can leave futbalitrine (<see cref="SoccerConfig.FutbalitrineChance"/>).
/// </summary>
public readonly record struct SoccerGoal(SoccerTeam Into, SoccerTeam For, BallToucher By, ushort Player, Vector2 Where)
{
    public bool ByPlayer => By == BallToucher.Player;
}

/// <summary>
/// One match of the Soccer event (GLOSSARY "Soccer event"): two teams of Footballers, a ball, a clock and a score, in the pitch's flat frame. Godot-free and
/// deterministic for a seed; the server calls <see cref="Tick"/> every tick and turns players' shots and vehicles into <see cref="Push"/>.
/// <para>
/// Each tick the ball's path over the next 3 s is forecast, and in each team the Footballer that can reach it soonest goes for it (the chaser); the rest keep their
/// spots in the formation, shifted with the ball. A ball within reach is trapped (a roll on skill and speed; a failed one is a heavy touch) and dribbled; the dribbler
/// shoots, passes, clears or goes on. Every kick has errors from skill and pressure. Keepers guard the goal, save (one roll per strike), pick up and distribute.
/// </para>
/// </summary>
public sealed class SoccerMatch
{
    public static readonly StateMachineSpec<SoccerPhase> Spec = StateMachineSpec<SoccerPhase>.Define("Soccer.Phase", "Where a match of the Soccer event is: kickoff, play, ball out, goal, full time.", SoccerPhase.KickOff)
        .Allow(SoccerPhase.KickOff, SoccerPhase.Play, SoccerPhase.FullTime)
        .Allow(SoccerPhase.Play, SoccerPhase.Out, SoccerPhase.Goal, SoccerPhase.FullTime)
        .Allow(SoccerPhase.Out, SoccerPhase.Play, SoccerPhase.Goal, SoccerPhase.KickOff, SoccerPhase.FullTime)
        .Allow(SoccerPhase.Goal, SoccerPhase.KickOff, SoccerPhase.FullTime)
        .Note(SoccerPhase.KickOff, "The ball on the centre spot, both teams walk to their halves; the taker passes when all are in place (kick_off_min_seconds) or at kick_off_max_seconds. A player's push starts play at once.")
        .Note(SoccerPhase.Play, "Chasers go for the ball, dribblers shoot, pass or clear, the rest keep the formation, keepers guard.")
        .Note(SoccerPhase.Out, "The ball left the pitch: the nearest outfield Footballer fetches it, carries it back to where it went out and passes it in. Too far (fetch_max_m) or too long (out_max_seconds): back to the centre spot and a kickoff.")
        .Note(SoccerPhase.Goal, "The ball crossed a goal line between the posts under the bar: the scorers celebrate for goal_seconds, then the team that conceded kicks off.")
        .Note(SoccerPhase.FullTime, "The clock ran out: the winners celebrate, the losers collapse; a draw stands.")
        .Build();

    const int ForecastSteps = 31;
    const float ForecastStep = 0.1f;
    const float ChaseBias = 0.3f, ReceiverBias = 0.6f;
    const float PassThreshold = 3.8f; // an open forward pass scores about 4-5: a dribbler passes when one is on, or when pressed

    readonly SoccerConfig _cfg;
    readonly Random _rng;
    readonly StateMachine<SoccerPhase> _fsm = new(Spec);
    readonly List<Footballer> _all = new();
    readonly Vector2[] _forecast = new Vector2[ForecastSteps];
    readonly int[] _chaser = { -1, -1 };
    readonly int[] _saveStrike = { -1, -1 };
    readonly int[] _score = new int[2];
    Vector2 _ballBefore;
    Vector2 _restart;
    SoccerTeam _kickOffTeam;
    int _taker = -1, _fetcher = -1, _receiver = -1;
    float _time;

    public SoccerMatch(SoccerConfig cfg, Pitch pitch, int seed = 0)
    {
        _cfg = cfg; Pitch = pitch;
        _rng = new Random(seed);
        foreach (var team in new[] { SoccerTeam.Home, SoccerTeam.Away })
        {
            var s = SoccerTeams.Attack(team);
            foreach (var (role, home) in Formation(cfg.TeamSize, pitch))
            {
                var f = new Footballer(_all.Count, team, role, home, 1 + Jitter(cfg.SpeedJitter), cfg.SkillMin + (float)_rng.NextDouble() * (cfg.SkillMax - cfg.SkillMin));
                f.Position = home * s;
                _all.Add(f);
            }
        }
        ClockLeft = cfg.MatchSeconds;
        BeginKickOff(SoccerTeam.Home);
        foreach (var f in _all) f.Position = cfg.WalkOnM > 0 ? WalkOnSpot(f) : KickOffSpot(f);
    }

    /// <summary>Where a Footballer starts when the teams run on: in line along the +y touchline (the stand side), outside it, level with its spot in the formation.</summary>
    Vector2 WalkOnSpot(Footballer f)
    {
        var s = SoccerTeams.Attack(f.Team);
        var spot = f.Home * s;
        return new Vector2(Math.Clamp(spot.X + spot.Y * 0.3f, -Pitch.HalfLength + 1, Pitch.HalfLength - 1), Pitch.HalfWidth + _cfg.WalkOnM);
    }

    public SoccerConfig Config => _cfg;
    public Pitch Pitch { get; }
    public SoccerBall Ball { get; } = new();
    public IReadOnlyList<Footballer> Footballers => _all;
    public SoccerPhase Phase => _fsm.Current;
    /// <summary>Seconds of the match left (the scoreboard's clock).</summary>
    public float ClockLeft { get; private set; }
    public int Score(SoccerTeam team) => _score[(int)team];
    public int AliveCount => _all.Count(f => f.Alive);
    /// <summary>Every Footballer is dead: the event is cancelled silently.</summary>
    public bool AllDead => AliveCount == 0;
    /// <summary>At full time: the team that scored more; null for a draw or while the match runs.</summary>
    public SoccerTeam? Winner => Phase != SoccerPhase.FullTime || _score[0] == _score[1] ? null : _score[0] > _score[1] ? SoccerTeam.Home : SoccerTeam.Away;
    /// <summary>The team's chaser this tick (-1: none), for tests and debugging.</summary>
    public int ChaserOf(SoccerTeam team) => _chaser[(int)team];

    public event Action<SoccerGoal>? Goal;
    public event Action<Footballer>? Kicked;
    /// <summary>A keeper saved a shot (the ball is in its hands).</summary>
    public event Action<Footballer>? Saved;
    /// <summary>A tackle won the ball: the tackler and the dribbler who lost it.</summary>
    public event Action<Footballer, Footballer>? Tackled;
    public event Action<SoccerWhistle>? Whistled;
    /// <summary>The ball was put back on the centre spot (after a goal, or lost out of play).</summary>
    public event Action? BallReset;

    // ---- outside ----

    /// <summary>A player's shot or vehicle hit the ball: <paramref name="dv"/> is added to its velocity (pitch frame), <paramref name="up"/> to its upward speed. Knocks it from feet or hands; starts play during a kickoff.</summary>
    public void Push(Vector2 dv, float up, ushort player)
    {
        if (!Ball.Loose && Ball.Holder >= 0)
        {
            var h = _all[Ball.Holder];
            if (h.Alive && h.State is FootballerState.Dribbling or FootballerState.Holding) h.Enter(FootballerState.Standing);
            h.Recover.Start(0.6f);
        }
        Ball.Push(dv, up, player, _cfg.BallMaxSpeed);
        _receiver = -1;
        if (Phase == SoccerPhase.KickOff) _fsm.Enter(SoccerPhase.Play);
    }

    /// <summary>The ball moves, in steps of at most &lt;see cref="BallSubstepM"/&gt; so a hard shot cannot pass through a post or the crossbar, and rebounds off them.</summary>
    void StepBall(float dt)
    {
        var speed = Ball.Loose ? MathF.Sqrt(Ball.Velocity.LengthSquared() + Ball.VerticalSpeed * Ball.VerticalSpeed) : 0;
        var n = Math.Clamp((int)MathF.Ceiling(speed * dt / BallSubstepM), 1, 32);
        for (var i = 0; i < n; i++)
        {
            Ball.Step(dt / n, _cfg);
            Ball.Rebound(Pitch, _cfg);
        }
    }

    const float BallSubstepM = 0.08f;

    /// <summary>A hit killed the Footballer. False when it was already dead.</summary>
    public bool Kill(int index, ushort by)
    {
        var f = _all[index];
        if (!f.Alive) return false;
        if (Ball.Holder == index) Ball.Release();
        f.Die(by);
        if (_taker == index) _taker = -1;
        if (_fetcher == index) _fetcher = -1;
        if (_receiver == index) _receiver = -1;
        for (var t = 0; t < 2; t++) if (_chaser[t] == index) _chaser[t] = -1;
        return true;
    }

    public void Tick(float dt)
    {
        if (dt <= 0) return;
        _time += dt;
        _fsm.Tick(dt);
        foreach (var f in _all) f.Tick(dt);
        StepBall(dt);
        if (Phase is SoccerPhase.KickOff or SoccerPhase.Play or SoccerPhase.Out && Ball.Possession != BallPossession.Held && Ball.Height < Pitch.GoalHeight)
        {
            var side = Pitch.GoalCrossed(_ballBefore, Ball.Position);
            if (side != 0) ScoreGoal(side);
        }
        _ballBefore = Ball.Position;
        if (Phase != SoccerPhase.FullTime)
        {
            ClockLeft = MathF.Max(0, ClockLeft - dt);
            if (ClockLeft <= 0) EndMatch();
        }
        switch (Phase)
        {
            case SoccerPhase.KickOff: TickKickOff(dt); break;
            case SoccerPhase.Play: TickPlay(dt); break;
            case SoccerPhase.Out: TickOut(dt); break;
            case SoccerPhase.Goal: if (_fsm.Expired) BeginKickOff(_kickOffTeam); break;
        }
        PlaceBall();
    }

    // ---- phases ----

    void BeginKickOff(SoccerTeam team)
    {
        _kickOffTeam = team;
        Ball.Reset(Vector2.Zero);
        _ballBefore = Ball.Position;
        _fsm.Enter(SoccerPhase.KickOff);
        _taker = PickTaker(team);
        _fetcher = _receiver = -1;
        BallReset?.Invoke();
    }

    int PickTaker(SoccerTeam team)
    {
        var best = -1; var bestD = float.MaxValue;
        foreach (var f in _all)
        {
            if (!f.Alive || f.Team != team || f.IsKeeper) continue;
            var d = f.Position.Length() - (f.Role == FootballerRole.Forward ? 10 : 0);
            if (d < bestD) { bestD = d; best = f.Index; }
        }
        return best;
    }

    Vector2 KickOffSpot(Footballer f)
    {
        var s = SoccerTeams.Attack(f.Team);
        if (f.Index == _taker) return new Vector2(-s * 0.5f, 0);
        var spot = f.Home * s;
        var r = _cfg.CentreCircleM + 0.5f;
        if (!f.IsKeeper && spot.Length() < r) spot = spot.Length() > 0.1f ? Vector2.Normalize(spot) * r : new Vector2(-s * r, 0);
        return spot;
    }

    void TickKickOff(float dt)
    {
        if (_taker < 0 || !_all[_taker].Alive) _taker = PickTaker(_kickOffTeam);
        if (_taker < 0) _taker = PickTaker(SoccerTeams.Other(_kickOffTeam));
        var ready = true;
        foreach (var f in _all)
        {
            if (!f.Alive) continue;
            var spot = KickOffSpot(f);
            var far = Vector2.Distance(f.Position, spot);
            if (far > 1.2f) ready = false;
            MoveTo(f, spot, far > 8 ? _cfg.RunSpeed : _cfg.JogSpeed, dt);
        }
        Separate(dt);
        var late = _fsm.Elapsed >= _cfg.KickOffMaxSeconds;
        if (!(ready && _fsm.Elapsed >= _cfg.KickOffMinSeconds) && !late) return;
        if (_taker >= 0 && Vector2.Distance(_all[_taker].Position, Ball.Position) <= _cfg.ReachM + 0.6f)
        {
            var t = _all[_taker];
            var (mate, _) = BestPass(t, kickOff: true);
            if (mate != null) Pass(t, mate);
            else Kick(t, new Vector2(SoccerTeams.Attack(t.Team), 0), _cfg.DribbleSpeed, 0);
        }
        else if (!late) return;
        Whistled?.Invoke(SoccerWhistle.KickOff);
        _fsm.Enter(SoccerPhase.Play);
    }

    void TickPlay(float dt)
    {
        if (Ball.Loose && !Pitch.Inside(Ball.Position, _cfg.BallRadiusM)) { EnterOut(); TickOut(dt); return; }
        ChooseChasers();
        KeeperSaves();
        TryTrap();
        foreach (var f in _all) if (f.Alive) Act(f, dt);
        Separate(dt);
    }

    void EnterOut()
    {
        _restart = Pitch.Clamp(Ball.Position, 0.5f);
        _fsm.Enter(SoccerPhase.Out);
        _fetcher = Nearest(Ball.Position, outfieldOnly: true);
        _receiver = -1;
        _chaser[0] = _chaser[1] = -1;
    }

    void TickOut(float dt)
    {
        if (Ball.Loose && Pitch.Inside(Ball.Position, -0.2f)) { _fsm.Enter(SoccerPhase.Play); return; } // a player put it back in
        if (Pitch.DistanceOutside(Ball.Position) > _cfg.FetchMaxM || _fsm.Elapsed > _cfg.OutMaxSeconds) { LostBall(); return; }
        if (_fetcher < 0 || !_all[_fetcher].Alive) _fetcher = Nearest(Ball.Position, outfieldOnly: true);
        foreach (var f in _all)
        {
            if (!f.Alive || f.Index == _fetcher) continue;
            if (f.IsKeeper) Guard(f, dt); else Support(f, dt);
        }
        if (_fetcher >= 0)
        {
            var f = _all[_fetcher];
            if (Ball.Holder == f.Index)
            {
                MoveTo(f, _restart, _cfg.JogSpeed, dt, FootballerState.Dribbling);
                if (Vector2.Distance(f.Position, _restart) < 0.5f)
                {
                    var (mate, _) = BestPass(f, kickOff: true);
                    if (mate != null) Pass(f, mate);
                    else Kick(f, -Ball.Position, _cfg.PassSpeedMin, 0); // towards the middle
                    _fsm.Enter(SoccerPhase.Play);
                }
            }
            else if (Ball.Loose && !f.Swinging)
            {
                MoveTo(f, Ball.Position, _cfg.RunSpeed, dt);
                if (Vector2.Distance(f.Position, Ball.Position) <= _cfg.ReachM && Ball.Height <= _cfg.KickHeightM)
                {
                    Ball.Take(f.Index, BallPossession.Controlled, f.Team);
                    f.Enter(FootballerState.Dribbling);
                }
            }
        }
        Separate(dt);
    }

    /// <summary>Too far or out too long: a fresh ball on the centre spot, the other team (than the one that touched it last) kicks off.</summary>
    void LostBall() =>
        BeginKickOff(Ball.LastTouch == BallToucher.Footballer ? SoccerTeams.Other(Ball.LastTeam) : SoccerTeams.Other(_kickOffTeam));

    void ScoreGoal(int side)
    {
        var into = SoccerTeams.Defending(side);
        var forTeam = SoccerTeams.Other(into);
        _score[(int)forTeam]++;
        if (!Ball.Loose) Ball.Release();
        Ball.Position = new Vector2(side * (Pitch.HalfLength + 0.6f), Math.Clamp(Ball.Position.Y, -Pitch.GoalWidth / 2, Pitch.GoalWidth / 2));
        Ball.Stop();
        var goal = new SoccerGoal(into, forTeam, Ball.LastTouch, Ball.LastPlayer, Ball.Position);
        _fsm.Enter(SoccerPhase.Goal, _cfg.GoalSeconds);
        _kickOffTeam = into;
        _receiver = _fetcher = -1;
        foreach (var f in _all)
        {
            if (!f.Alive) continue;
            f.Velocity = Vector2.Zero;
            f.Enter(f.Team == forTeam ? FootballerState.Celebrating : FootballerState.Standing);
        }
        Whistled?.Invoke(SoccerWhistle.Goal);
        Goal?.Invoke(goal);
    }

    void EndMatch()
    {
        _fsm.Enter(SoccerPhase.FullTime);
        Ball.Release();
        var winner = Winner;
        foreach (var f in _all)
        {
            if (!f.Alive) continue;
            f.Velocity = Vector2.Zero;
            f.Enter(winner == null ? FootballerState.Standing : f.Team == winner ? FootballerState.Celebrating : FootballerState.Collapsed);
        }
        Whistled?.Invoke(SoccerWhistle.FullTime);
    }

    // ---- play ----

    void Act(Footballer f, float dt)
    {
        if (f.Swinging) { f.Velocity = Vector2.Zero; return; }
        if (Ball.Holder == f.Index)
        {
            if (Ball.Possession == BallPossession.Held)
            {
                f.Velocity = Vector2.Zero;
                TurnTo(f, new Vector2(SoccerTeams.Attack(f.Team), 0), dt);
                if (f.HoldDone) Distribute(f);
            }
            else Dribble(f, dt);
            return;
        }
        if (_chaser[(int)f.Team] == f.Index) { Chase(f, dt); return; }
        if (f.IsKeeper) Guard(f, dt); else Support(f, dt);
    }

    /// <summary>In each team, the Footballer that reaches the forecast ball soonest (the current chaser and the pass's receiver keep a head start).</summary>
    void ChooseChasers()
    {
        Ball.Forecast(_forecast, ForecastStep, _cfg);
        for (var t = 0; t < 2; t++)
        {
            var team = (SoccerTeam)t;
            var before = _chaser[t];
            _chaser[t] = -1;
            if (Ball.Possession == BallPossession.Held) continue;
            if (Ball.Possession == BallPossession.Controlled && _all[Ball.Holder].Team == team) { _chaser[t] = Ball.Holder; continue; }
            var best = -1; var bestEta = float.MaxValue;
            foreach (var f in _all)
            {
                if (!f.Alive || f.Team != team || f.Recover.Running || f.Swinging) continue;
                ComputeEta(f);
                if (f.IsKeeper && !InOwnBox(team, _forecast[f.Intercept])) continue;
                var eta = f.Eta - (f.Index == before ? ChaseBias : 0) - (f.Index == _receiver ? ReceiverBias : 0);
                if (eta < bestEta) { bestEta = eta; best = f.Index; }
            }
            _chaser[t] = best;
        }
    }

    void ComputeEta(Footballer f)
    {
        var speed = _cfg.RunSpeed * f.SpeedFactor;
        for (var k = 0; k < ForecastSteps; k++)
        {
            var t = k * ForecastStep;
            if (Vector2.Distance(f.Position, _forecast[k]) <= speed * t + _cfg.ReachM) { f.Intercept = k; f.Eta = t; return; }
        }
        f.Intercept = ForecastSteps - 1;
        f.Eta = (ForecastSteps - 1) * ForecastStep + Vector2.Distance(f.Position, _forecast[^1]) / speed;
    }

    bool InOwnBox(SoccerTeam team, Vector2 p)
    {
        var own = Pitch.OwnGoal(team);
        var ahead = (p.X - own.X) * SoccerTeams.Attack(team);
        return ahead >= -1 && ahead <= _cfg.KeeperBoxM && MathF.Abs(p.Y) <= Pitch.GoalWidth / 2 + _cfg.KeeperBoxM * 0.8f;
    }

    void Chase(Footballer f, float dt)
    {
        if (Ball.Possession == BallPossession.Controlled)
        {
            var victim = _all[Ball.Holder];
            MoveTo(f, Ball.Position, _cfg.RunSpeed, dt);
            if (f.Recover.Ready && Vector2.Distance(f.Position, Ball.Position) <= _cfg.ReachM) Tackle(f, victim);
            return;
        }
        MoveTo(f, _forecast[f.Intercept], _cfg.RunSpeed, dt);
    }

    void Tackle(Footballer f, Footballer victim)
    {
        var chance = _cfg.TackleChance + (f.Skill - victim.Skill);
        if (_rng.NextDouble() < chance)
        {
            var away = Dir(Ball.Position - victim.Position, f.Facing);
            Ball.Kick(Rotate(away, Jitter(1f)) * (3 + 2 * (float)_rng.NextDouble()), 0, f.Team);
            victim.Enter(FootballerState.Standing);
            victim.Recover.Start(0.8f);
            f.Recover.Start(0.25f);
            _receiver = -1;
            Tackled?.Invoke(f, victim);
        }
        else f.Recover.Start(_cfg.TackleCooldownSeconds);
    }

    /// <summary>A keeper in reach of a fast ball coming at its goal dives: one roll per strike.</summary>
    void KeeperSaves()
    {
        if (!Ball.Loose) return;
        foreach (var k in _all)
        {
            if (!k.Alive || !k.IsKeeper || k.Swinging || k.Recover.Running) continue;
            var t = (int)k.Team;
            if (_saveStrike[t] == Ball.Strikes) continue;
            if (-SoccerTeams.Attack(k.Team) * Ball.Velocity.X < 3) continue; // not coming at its goal
            if (Vector2.Distance(k.Position, Ball.Position) > _cfg.KeeperDiveM || Ball.Height > Pitch.GoalHeight + 0.3f) continue;
            _saveStrike[t] = Ball.Strikes;
            var chance = Ball.LastTouch == BallToucher.Player ? _cfg.KeeperSaveChance : _cfg.KeeperSaveChanceFootballer;
            if (_rng.NextDouble() < chance)
            {
                Ball.Take(k.Index, BallPossession.Held, k.Team);
                k.Enter(FootballerState.Holding, _cfg.KeeperHoldSeconds);
                k.Velocity = Vector2.Zero;
                _receiver = -1;
                Saved?.Invoke(k);
                return;
            }
            k.Recover.Start(0.8f); // dived the wrong way
        }
    }

    /// <summary>The nearest Footballer in reach of a low loose ball tries to control it (one roll per strike each); a keeper in its box picks it up.</summary>
    void TryTrap()
    {
        if (!Ball.Loose || Ball.Height > _cfg.KickHeightM) return;
        Footballer? best = null; var bestD = _cfg.ReachM;
        foreach (var f in _all)
        {
            if (!f.Alive || f.Recover.Running || f.Swinging || f.TrappedStrike == Ball.Strikes) continue;
            var d = Vector2.Distance(f.Position, Ball.Position);
            if (d <= bestD) { bestD = d; best = f; }
        }
        if (best == null) return;
        best.TrappedStrike = Ball.Strikes;
        var speed = Ball.Velocity.Length();
        if (best.IsKeeper && InOwnBox(best.Team, Ball.Position))
        {
            Ball.Take(best.Index, BallPossession.Held, best.Team);
            best.Enter(FootballerState.Holding, _cfg.KeeperHoldSeconds);
            _receiver = -1;
            return;
        }
        var chance = Math.Clamp(best.Skill * _cfg.TrapBase - MathF.Max(0, speed - _cfg.TrapEasySpeed) * _cfg.TrapSpeedPenalty, 0.05f, 0.98f);
        if (_rng.NextDouble() < chance)
        {
            Ball.Take(best.Index, BallPossession.Controlled, best.Team);
            best.Enter(FootballerState.Dribbling);
            best.Decide.Start(DecideDelay());
            _receiver = -1;
           
            return;
        }
       
        // heavy touch: it bounces off somewhere ahead
        var dir = Rotate(Dir(Ball.Velocity, best.Facing), Jitter(1f));
        Ball.Kick(dir * (speed * 0.45f + 1.5f), 0, best.Team);
        best.Recover.Start(0.5f);
        _receiver = -1;
    }

    void Dribble(Footballer f, float dt)
    {
       
        var s = SoccerTeams.Attack(f.Team);
        var goal = Pitch.GoalCentre((int)s);
        var (opp, dOpp) = NearestOpponent(f, f.Position);
        if (f.Decide.Ready)
        {
            // pressed, it chooses sooner and most times gets rid of the ball; the rest of the time it tries to dribble past (and may lose it to a tackle)
            var pressed = dOpp < _cfg.PressureM;
           
            f.Decide.Start(DecideDelay() * (pressed ? 0.5f : 1));
            if (OnTheBall(f, mustPlay: pressed && _rng.NextDouble() < 0.6)) return;
        }
        var dir = Dir(goal - f.Position, f.Facing);
        if (opp != null && dOpp < 5) dir = Dir(dir + Dir(f.Position - opp.Position, 0) * ((5 - dOpp) / 5 * 1.2f), f.Facing);
        if (MathF.Abs(f.Position.Y) > Pitch.HalfWidth - 3) dir = Dir(dir - new Vector2(0, MathF.Sign(f.Position.Y) * 0.8f), f.Facing);
        MoveTo(f, Pitch.Clamp(f.Position + dir * 2, 1), _cfg.DribbleSpeed, dt, FootballerState.Dribbling);
    }

    /// <summary>A dribbler's choice: shoot, pass, clear, or (false) go on dribbling.</summary>
    bool OnTheBall(Footballer f, bool mustPlay)
    {
        var s = SoccerTeams.Attack(f.Team);
        var toGoal = Vector2.Distance(Ball.Position, Pitch.GoalCentre((int)s));
        var angleOk = MathF.Abs(Ball.Position.Y) < Pitch.HalfWidth * 0.7f || toGoal < 12;
        if (toGoal < _cfg.ShootRangeM && angleOk && (toGoal < _cfg.ShootRangeM * 0.6f || _rng.NextDouble() < 0.5)) { Shoot(f); return true; }
        var (mate, score) = BestPass(f, kickOff: false);
        if (mate != null && (score > PassThreshold || mustPlay)) { Pass(f, mate); return true; }
        if (!mustPlay) return false;
        if (toGoal < _cfg.ShootRangeM * 1.3f) { Shoot(f); return true; }
        if (Ball.Position.X * s < -Pitch.HalfLength / 3) { Clear(f); return true; }
        return false;
    }

    void Distribute(Footballer k)
    {
       
        var (mate, score) = BestPass(k, kickOff: false);
        if (mate != null && score > 0.5f && Vector2.Distance(mate.Position, k.Position) < 30) Pass(k, mate);
        else Clear(k);
    }

    /// <summary>The teammate to pass to and how good the pass is: forward, an open lane, nobody marking the receiver, not too long. A kickoff or kick-in takes any teammate.</summary>
    (Footballer? Mate, float Score) BestPass(Footballer f, bool kickOff)
    {
        var s = SoccerTeams.Attack(f.Team);
        Footballer? best = null; var bestScore = float.MinValue;
        foreach (var t in _all)
        {
            if (!t.Alive || t.Team != f.Team || t == f || (t.IsKeeper && !kickOff)) continue;
            var aim = PassAim(t);
            var d = Vector2.Distance(Ball.Position, aim);
            if (d < 4 || d > _cfg.PassMaxM) continue;
            var progress = (aim.X - Ball.Position.X) * s;
            float lane = 6, marker = 6;
            foreach (var o in _all)
            {
                if (!o.Alive || o.Team == f.Team) continue;
                lane = MathF.Min(lane, DistanceToSegment(o.Position, Ball.Position, aim));
                marker = MathF.Min(marker, Vector2.Distance(o.Position, aim));
            }
            if (d > _cfg.PassLongM) lane = MathF.Max(lane, 3); // lofted: over their heads
            var score = (kickOff ? 0 : progress * 0.12f) + lane * 0.5f + marker * 0.35f - d * 0.03f + (float)_rng.NextDouble() * 0.6f;
            if (lane < 1 && d <= _cfg.PassLongM) score -= 2;
            if (score > bestScore) { bestScore = score; best = t; }
        }
        return (best, bestScore);
    }

    /// <summary>Where a pass to <paramref name="t"/> goes: a step ahead of it, into space.</summary>
    Vector2 PassAim(Footballer t) => Pitch.Clamp(t.Position + new Vector2(SoccerTeams.Attack(t.Team) * 1.2f, 0), 1);

    void Pass(Footballer f, Footballer mate)
    {
        var aim = PassAim(mate);
        var d = Vector2.Distance(Ball.Position, aim);
        if (d > _cfg.PassLongM)
        {
            var flight = 2 * _cfg.LobLift / _cfg.Gravity;
            Kick(f, aim - Ball.Position, Math.Clamp(d / (flight * 1.25f), _cfg.PassSpeedMin, _cfg.PassSpeedMax), _cfg.LobLift);
        }
        else Kick(f, aim - Ball.Position, Math.Clamp(MathF.Sqrt(3.5f * 3.5f + 2 * _cfg.BallRollDecel * d), _cfg.PassSpeedMin, _cfg.PassSpeedMax), 0);
        _receiver = mate.Index;
    }

    void Shoot(Footballer f)
    {
        var s = SoccerTeams.Attack(f.Team);
        var keeper = _all.FirstOrDefault(k => k.Alive && k.IsKeeper && k.Team != f.Team);
        var side = keeper == null ? (_rng.NextDouble() < 0.5 ? 1 : -1) : keeper.Position.Y > 0 ? -1 : 1;
        var aim = new Vector2(s * Pitch.HalfLength, side * (0.2f + 0.65f * (float)_rng.NextDouble()) * Pitch.GoalWidth / 2);
        var up = (float)_rng.NextDouble() * _cfg.ShootLiftMax * (1.5f - f.Skill) * 0.8f;
        Kick(f, aim - Ball.Position, _cfg.ShootSpeed * (0.85f + 0.3f * f.Skill), up);
    }

    void Clear(Footballer f)
    {
        var s = SoccerTeams.Attack(f.Team);
        Kick(f, new Vector2(s, Jitter(0.6f)), _cfg.ClearSpeed, _cfg.ClearLift * (f.IsKeeper ? 1.2f : 1));
    }

    /// <summary>A kick with its errors: aim and power off by skill and pressure, now and then a miskick (weak and wild).</summary>
    void Kick(Footballer f, Vector2 dir, float speed, float up)
    {
        var weak = 1.5f - f.Skill;
        var pressure = Pressure(f);
        var err = _cfg.AimErrorDeg * MathF.PI / 180 * weak * (1 + pressure);
        var angle = ((float)_rng.NextDouble() + (float)_rng.NextDouble() - 1) * err;
        var power = speed * (1 + Jitter(_cfg.PowerError * weak * (1 + pressure)));
        if (_rng.NextDouble() < _cfg.MiskickChance * weak * (1 + pressure))
        {
            angle += Jitter(1.4f);
            power *= 0.4f + 0.3f * (float)_rng.NextDouble();
            up *= (float)_rng.NextDouble();
        }
        var d = Rotate(Dir(dir, f.Facing), angle);
        Ball.Kick(d * power, up, f.Team);
        f.Facing = MathF.Atan2(d.Y, d.X);
        f.Velocity = Vector2.Zero;
        f.Enter(FootballerState.Kicking, _cfg.KickSeconds);
        f.Recover.Start(_cfg.KickRecoverSeconds);
        _receiver = -1;
        Kicked?.Invoke(f);
    }

    /// <summary>A keeper on the line between the ball and the middle of its goal, a little off the line.</summary>
    void Guard(Footballer k, float dt)
    {
        var s = SoccerTeams.Attack(k.Team);
        var own = Pitch.OwnGoal(k.Team);
        var v = Ball.Position - own;
        var len = v.Length();
        var depth = MathF.Min(_cfg.KeeperDepthM, len * 0.3f);
        var target = len > 0.01f ? own + v / len * depth : own + new Vector2(s * depth, 0);
        target.Y = Math.Clamp(target.Y, -Pitch.GoalWidth / 2 + 0.2f, Pitch.GoalWidth / 2 - 0.2f);
        target.X = s > 0 ? MathF.Max(target.X, -Pitch.HalfLength + 0.3f) : MathF.Min(target.X, Pitch.HalfLength - 0.3f);
        MoveTo(k, target, Vector2.Distance(k.Position, target) > 2 ? _cfg.RunSpeed : _cfg.JogSpeed, dt);
    }

    /// <summary>Off the ball: the spot in the formation, shifted with the ball (and forward while the team has it).</summary>
    void Support(Footballer f, float dt)
    {
        var s = SoccerTeams.Attack(f.Team);
        var hl = Pitch.HalfLength;
        var ours = Ball.LastTouch == BallToucher.Footballer && Ball.LastTeam == f.Team;
        var x = f.Home.X + Ball.Position.X * s * 0.5f + hl * 0.12f + (ours ? hl * 0.15f : -hl * 0.05f);
        var maxX = f.Role switch { FootballerRole.Forward => hl - 5, FootballerRole.Midfielder => hl - 9, _ => hl * 0.3f };
        x = Math.Clamp(x, -hl + 2, maxX);
        var y = Math.Clamp(f.Home.Y * s * 0.8f + Ball.Position.Y * 0.3f, -Pitch.HalfWidth + 1, Pitch.HalfWidth - 1);
        var spot = new Vector2(x * s, y);
        MoveTo(f, spot, Vector2.Distance(f.Position, spot) > 10 ? _cfg.RunSpeed : _cfg.JogSpeed, dt);
    }

    // ---- movement ----

    void MoveTo(Footballer f, Vector2 target, float speed, float dt, FootballerState? moving = null)
    {
        if (f.Swinging) { f.Velocity = Vector2.Zero; return; }
        var d = target - f.Position;
        var dist = d.Length();
        if (dist <= 0.25f)
        {
            f.Velocity = Vector2.Zero;
            if (moving == null && f.State is not (FootballerState.Holding or FootballerState.Celebrating or FootballerState.Collapsed)) f.Enter(FootballerState.Standing);
            TurnTo(f, Ball.Position - f.Position, dt);
            return;
        }
        var step = MathF.Min(dist, speed * f.SpeedFactor * dt);
        var dir = d / dist;
        f.Position += dir * step;
        f.Velocity = dir * (step / dt);
        TurnTo(f, dir, dt);
        f.Enter(moving ?? (speed > _cfg.JogSpeed + 0.2f ? FootballerState.Running : FootballerState.Jogging));
    }

    void TurnTo(Footballer f, Vector2 dir, float dt)
    {
        if (dir.LengthSquared() < 1e-4f) return;
        var target = MathF.Atan2(dir.Y, dir.X);
        var diff = MathF.IEEERemainder(target - f.Facing, 2 * MathF.PI);
        var max = _cfg.TurnRateDegPerS * MathF.PI / 180 * dt;
        f.Facing += MathF.Abs(diff) <= max ? diff : MathF.Sign(diff) * max;
    }

    /// <summary>Footballers closer than spacing_m step apart.</summary>
    void Separate(float dt)
    {
        var k = MathF.Min(1, dt * 6);
        for (var i = 0; i < _all.Count; i++)
        {
            var a = _all[i];
            if (!a.Alive) continue;
            for (var j = i + 1; j < _all.Count; j++)
            {
                var b = _all[j];
                if (!b.Alive) continue;
                var d = b.Position - a.Position;
                var len = d.Length();
                if (len >= _cfg.SpacingM) continue;
                var push = (len > 1e-3f ? d / len : new Vector2(1, 0)) * ((_cfg.SpacingM - len) / 2 * k);
                a.Position -= push; b.Position += push;
            }
        }
    }

    /// <summary>A controlled ball rides ahead of the dribbler's feet, wobbling; a held one is in the keeper's hands.</summary>
    void PlaceBall()
    {
        if (Ball.Loose) return;
        var h = _all[Ball.Holder];
        if (!h.Alive) { Ball.Release(); return; }
        var dir = new Vector2(MathF.Cos(h.Facing), MathF.Sin(h.Facing));
        if (Ball.Possession == BallPossession.Held)
        {
            Ball.Position = h.Position + dir * 0.3f;
            Ball.Height = 1;
        }
        else
        {
            var side = new Vector2(-dir.Y, dir.X) * (MathF.Sin(_time * 7 + h.Index) * _cfg.DribbleWobbleM);
            Ball.Position = h.Position + dir * _cfg.DribbleAheadM + side;
            Ball.Height = 0;
        }
        Ball.Velocity = h.Velocity;
    }

    // ---- helpers ----

    int Nearest(Vector2 p, bool outfieldOnly)
    {
        var best = -1; var bestD = float.MaxValue;
        foreach (var f in _all)
        {
            if (!f.Alive || (outfieldOnly && f.IsKeeper)) continue;
            var d = Vector2.Distance(f.Position, p);
            if (d < bestD) { bestD = d; best = f.Index; }
        }
        return best < 0 && outfieldOnly ? Nearest(p, false) : best;
    }

    (Footballer? Who, float Distance) NearestOpponent(Footballer f, Vector2 p)
    {
        Footballer? best = null; var bestD = float.MaxValue;
        foreach (var o in _all)
        {
            if (!o.Alive || o.Team == f.Team) continue;
            var d = Vector2.Distance(o.Position, p);
            if (d < bestD) { bestD = d; best = o; }
        }
        return (best, bestD);
    }

    /// <summary>0 with nobody near, 1 with an opponent at the feet.</summary>
    float Pressure(Footballer f) => Math.Clamp((_cfg.PressureM - NearestOpponent(f, f.Position).Distance) / _cfg.PressureM, 0, 1);

    float DecideDelay() => _cfg.DecideMinSeconds + (float)_rng.NextDouble() * (_cfg.DecideMaxSeconds - _cfg.DecideMinSeconds);

    float Jitter(float share) => ((float)_rng.NextDouble() * 2 - 1) * share;

    static Vector2 Dir(Vector2 v, float fallbackAngle) =>
        v.LengthSquared() > 1e-6f ? Vector2.Normalize(v) : new Vector2(MathF.Cos(fallbackAngle), MathF.Sin(fallbackAngle));

    static Vector2 Rotate(Vector2 v, float a)
    {
        var (sin, cos) = MathF.SinCos(a);
        return new Vector2(v.X * cos - v.Y * sin, v.X * sin + v.Y * cos);
    }

    static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        var t = ab.LengthSquared() < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / ab.LengthSquared(), 0, 1);
        return Vector2.Distance(p, a + ab * t);
    }

    /// <summary>
    /// The kickoff spots of a team of <paramref name="size"/> in its own frame (x towards the goal it attacks, own half negative): the keeper on its line, then
    /// defenders (about 40 %), midfielders and forwards (about 25 %) in lines, spread across the pitch.
    /// </summary>
    public static List<(FootballerRole Role, Vector2 Home)> Formation(int size, Pitch p)
    {
        var list = new List<(FootballerRole, Vector2)> { (FootballerRole.Keeper, new Vector2(-p.HalfLength + 1, 0)) };
        var n = size - 1;
        if (n <= 0) return list;
        var fw = n >= 3 ? Math.Max(1, (int)MathF.Round(n * 0.25f)) : n >= 2 ? 1 : 0;
        var df = Math.Min(Math.Max(1, (int)MathF.Round(n * 0.4f)), n - fw);
        var mf = n - df - fw;
        Line(FootballerRole.Defender, df, -0.62f);
        Line(FootballerRole.Midfielder, mf, -0.35f);
        Line(FootballerRole.Forward, fw, -0.12f);
        return list;

        void Line(FootballerRole role, int count, float x)
        {
            for (var i = 0; i < count; i++)
                list.Add((role, new Vector2(x * p.HalfLength, ((i + 1f) / (count + 1) - 0.5f) * p.Width * 0.85f)));
        }
    }
}
