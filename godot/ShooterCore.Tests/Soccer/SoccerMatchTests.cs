using System.Numerics;
using Drycastle.ShooterCore.Data;
using Drycastle.ShooterCore.Fsm;
using Drycastle.ShooterCore.Soccer;
using Xunit;
using Xunit.Abstractions;

namespace Drycastle.ShooterCore.Tests.Soccer;

/// <summary>The Soccer event's match (#509): the pitch, the formation, kickoff, a simulated match, goals, saves, out of play, kills, full time and soccer.json.</summary>
public class SoccerMatchTests
{
    const float Dt = 1f / 30;
    readonly ITestOutputHelper _out;

    public SoccerMatchTests(ITestOutputHelper output)
    {
        _out = output;
        StateMachineDiagnostics.Strict = true;
    }

    static Pitch MakePitch(float yaw = 0) => new(new Vector3(100, 5, -40), yaw, 60, 36, 5, 2);

    static SoccerMatch Make(SoccerConfig? cfg = null, int seed = 1) => new(cfg ?? new SoccerConfig(), MakePitch(), seed);

    static void Run(SoccerMatch m, float seconds, Func<bool>? until = null)
    {
        for (var t = 0f; t < seconds; t += Dt)
        {
            m.Tick(Dt);
            if (until?.Invoke() == true) return;
        }
    }

    static void KillAll(SoccerMatch m, Func<Footballer, bool>? keep = null)
    {
        foreach (var f in m.Footballers) if (keep?.Invoke(f) != true) m.Kill(f.Index, 7);
    }

    // ---- pitch ----

    [Fact]
    public void PitchMapsLocalToWorldAndBack()
    {
        var p = MakePitch(0.7f);
        var w = p.ToWorld(new Vector2(12, -5), 3);
        Assert.Equal(3, w.Y);
        var back = p.ToLocal(w);
        Assert.Equal(12, back.X, 3);
        Assert.Equal(-5, back.Y, 3);
        var east = MakePitch().ToWorld(new Vector2(10, 0), 0);
        Assert.Equal(110, east.X, 3); // yaw 0: +x is east
        var north = MakePitch().ToWorld(new Vector2(0, 10), 0);
        Assert.Equal(-50, north.Z, 3); // +y is north (Godot -z)
        Assert.Equal(-MathF.PI / 2, MakePitch().WorldYaw(0), 3); // facing east
    }

    [Fact]
    public void GoalCrossingNeedsTheMouthBetweenThePosts()
    {
        var p = MakePitch();
        Assert.Equal(1, p.GoalCrossed(new Vector2(29.5f, 1), new Vector2(30.5f, 1)));
        Assert.Equal(-1, p.GoalCrossed(new Vector2(-29.5f, -2), new Vector2(-30.5f, -2)));
        Assert.Equal(0, p.GoalCrossed(new Vector2(29.5f, 4), new Vector2(30.5f, 4)));  // wide of the post
        Assert.Equal(0, p.GoalCrossed(new Vector2(30.5f, 1), new Vector2(31.5f, 1))); // already behind the line
    }

    [Fact]
    public void FivePlusKeeperLineUpInTheirOwnHalves()
    {
        var m = Make();
        Assert.Equal(12, m.Footballers.Count);
        foreach (var team in new[] { SoccerTeam.Home, SoccerTeam.Away })
        {
            var mine = m.Footballers.Where(f => f.Team == team).ToList();
            Assert.Equal(1, mine.Count(f => f.Role == FootballerRole.Keeper));
            Assert.Equal(2, mine.Count(f => f.Role == FootballerRole.Defender));
            Assert.Equal(2, mine.Count(f => f.Role == FootballerRole.Midfielder));
            Assert.Equal(1, mine.Count(f => f.Role == FootballerRole.Forward));
            Assert.All(mine, f => Assert.True(f.Position.X * SoccerTeams.Attack(team) <= 0.01f));
        }
    }

    // ---- play ----

    [Fact]
    public void KickOffIsAPassAndStartsPlay()
    {
        var m = Make();
        var kicks = new List<Footballer>();
        var whistles = new List<SoccerWhistle>();
        m.Kicked += kicks.Add;
        m.Whistled += whistles.Add;
        Run(m, 15, () => m.Phase == SoccerPhase.Play);
        Assert.Equal(SoccerPhase.Play, m.Phase);
        Assert.Equal(SoccerWhistle.KickOff, Assert.Single(whistles));
        Assert.Equal(SoccerTeam.Home, Assert.Single(kicks).Team);
    }

    [Fact]
    public void AMatchIsPlayed()
    {
        var m = Make(seed: 3);
        var kicks = new int[2];
        int passesHeld = 0, intercepted = 0, tackles = 0, saves = 0, outs = 0, resets = 0;
        var goals = new List<SoccerGoal>();
        SoccerTeam? lastKick = null;
        var wasControlled = false;
        m.Kicked += f => { kicks[(int)f.Team]++; lastKick = f.Team; };
        m.Tackled += (_, _) => tackles++;
        m.Saved += _ => saves++;
        m.Goal += goals.Add;
        m.BallReset += () => resets++;
        var phase = m.Phase;
        float maxOut = 0;
        for (var t = 0f; t < 300; t += Dt)
        {
            m.Tick(Dt);
            if (m.Phase == SoccerPhase.Out && phase != SoccerPhase.Out) outs++;
            phase = m.Phase;
            var controlled = m.Ball.Possession == BallPossession.Controlled;
            if (controlled && !wasControlled && m.Phase == SoccerPhase.Play && lastKick is { } k)
            {
                if (m.Footballers[m.Ball.Holder].Team == k) passesHeld++; else intercepted++;
            }
            wasControlled = controlled;
            maxOut = MathF.Max(maxOut, m.Pitch.DistanceOutside(m.Ball.Position));
            Assert.All(m.Footballers, f => Assert.True(float.IsFinite(f.Position.X) && float.IsFinite(f.Position.Y)));
        }
        _out.WriteLine($"kicks {kicks[0]}/{kicks[1]} held {passesHeld} intercepted {intercepted} tackles {tackles} saves {saves} outs {outs} resets {resets} goals {goals.Count} score {m.Score(SoccerTeam.Home)}:{m.Score(SoccerTeam.Away)} max out {maxOut:F1} m");
        Assert.Equal(SoccerPhase.FullTime, m.Phase);
        Assert.True(kicks[0] > 10 && kicks[1] > 10, "both teams play the ball");
        Assert.True(passesHeld > 5, "passes and loose balls reach teammates");
        Assert.True(intercepted > 5, "the other team wins the ball");
        Assert.True(tackles > 0);
        Assert.All(goals, g => Assert.False(g.ByPlayer));
        Assert.Equal(goals.Count, m.Score(SoccerTeam.Home) + m.Score(SoccerTeam.Away));
    }

    [Fact]
    public void TheSameSeedPlaysTheSameMatch()
    {
        var a = Make(seed: 9);
        var b = Make(seed: 9);
        Run(a, 40); Run(b, 40);
        for (var i = 0; i < a.Footballers.Count; i++) Assert.Equal(a.Footballers[i].Position, b.Footballers[i].Position);
        Assert.Equal(a.Ball.Position, b.Ball.Position);
    }

    // ---- goals and saves ----

    [Fact]
    public void APlayersShotIntoTheGoalIsAPlayersGoal()
    {
        var m = Make();
        KillAll(m);
        var goals = new List<SoccerGoal>();
        m.Goal += goals.Add;
        m.Push(new Vector2(25, 0.5f), 0, 42);
        Assert.Equal(SoccerPhase.Play, m.Phase);
        Run(m, 5, () => goals.Count > 0);
        var g = Assert.Single(goals);
        Assert.True(g.ByPlayer);
        Assert.Equal((ushort)42, g.Player);
        Assert.Equal(SoccerTeam.Away, g.Into);
        Assert.Equal(1, m.Score(SoccerTeam.Home));
        Assert.Equal(SoccerPhase.Goal, m.Phase);
        Run(m, m.Config.GoalSeconds + 0.5f);
        Assert.Equal(SoccerPhase.KickOff, m.Phase);
        Assert.Equal(Vector2.Zero, m.Ball.Position);
    }

    [Fact]
    public void AShotAtThePostBouncesBackAndIsNoGoal()
    {
        var m = Make();
        KillAll(m);
        var goals = 0;
        m.Goal += _ => goals++;
        var post = new Vector2(m.Pitch.HalfLength, m.Pitch.GoalWidth / 2 + PitchMarkings.PostSize / 2);
        m.Push(Vector2.Normalize(post) * 25, 0, 42);
        var strikes = m.Ball.Strikes;
        var furthest = 0f;
        Run(m, 3, () => { furthest = MathF.Max(furthest, m.Ball.Position.X); return false; });
        Assert.Equal(0, goals);
        Assert.True(furthest < m.Pitch.HalfLength, $"the ball got to x {furthest}");
        Assert.True(m.Ball.Velocity.X <= 0 || m.Ball.Velocity == Vector2.Zero);
        Assert.True(m.Ball.Strikes > strikes); // the rebound is a strike of its own
    }

    [Fact]
    public void TheCrossbarSendsAHighBallBackAndDown()
    {
        var p = MakePitch();
        const float r = 0.11f;
        var at = new Vector2(p.HalfLength - 0.12f, 0);
        var v = new Vector2(20, 0);
        var h = p.GoalHeight + PitchMarkings.PostSize / 2 - r + 0.05f; // its centre a little over the bar's
        var vz = 0f;
        Assert.True(p.BounceOffFrame(ref at, ref v, ref h, ref vz, r, 0.6f));
        Assert.True(v.X < 0);
        Assert.True(vz > 0);
        var wide = new Vector2(p.HalfLength - 0.12f, p.GoalWidth); // nowhere near the frame
        Assert.False(p.BounceOffFrame(ref wide, ref v, ref h, ref vz, r, 0.6f));
    }

    [Theory]
    [InlineData(1f, true)]
    [InlineData(0f, false)]
    public void TheKeeperSavesByItsChance(float chance, bool saved)
    {
        var m = Make(new SoccerConfig { KeeperSaveChance = chance });
        KillAll(m, f => f.IsKeeper && f.Team == SoccerTeam.Away);
        var saves = 0; var goals = 0;
        m.Saved += _ => saves++;
        m.Goal += _ => goals++;
        Run(m, 3); // the keeper takes its place
        m.Push(new Vector2(20, 0), 0, 5);
        Run(m, 4, () => saves + goals > 0);
        Assert.Equal(saved ? 1 : 0, saves);
        Assert.Equal(saved ? 0 : 1, goals);
        if (saved) Assert.Equal(BallPossession.Held, m.Ball.Possession);
    }

    [Fact]
    public void PlayersPushesDoNotAddUpPastTheMaxSpeed()
    {
        var m = Make();
        for (var i = 0; i < 8; i++) m.Push(new Vector2(7, 0), 0, 1); // a shotgun's pellets
        Assert.Equal(m.Config.BallMaxSpeed, m.Ball.Velocity.Length(), 3);
    }

    // ---- out of play ----

    [Fact]
    public void ABallOutIsFetchedAndPassedIn()
    {
        var m = Make(seed: 4);
        Run(m, 15, () => m.Phase == SoccerPhase.Play);
        m.Push(new Vector2(0, 14) - m.Ball.Velocity, 0, 3);
        Run(m, 5, () => m.Phase == SoccerPhase.Out);
        Assert.Equal(SoccerPhase.Out, m.Phase);
        Run(m, 25, () => m.Phase != SoccerPhase.Out);
        Assert.Equal(SoccerPhase.Play, m.Phase);
        Assert.True(m.Pitch.Inside(m.Ball.Position, 1));
    }

    [Fact]
    public void ABallFarAwayGoesBackToTheCentreSpot()
    {
        var m = Make();
        var resets = 0;
        m.BallReset += () => resets++;
        m.Push(new Vector2(0, 40), 8, 3);
        Run(m, 10, () => resets > 0);
        Assert.Equal(1, resets);
        Assert.Equal(SoccerPhase.KickOff, m.Phase);
        Assert.Equal(Vector2.Zero, m.Ball.Position);
    }

    // ---- kills and full time ----

    [Fact]
    public void AKilledFootballerIsOutOfTheGame()
    {
        var m = Make();
        Assert.True(m.Kill(3, 9));
        Assert.False(m.Kill(3, 9));
        Assert.Equal(FootballerState.Dead, m.Footballers[3].State);
        Assert.Equal((ushort)9, m.Footballers[3].Killer);
        var at = m.Footballers[3].Position;
        Run(m, 20);
        Assert.Equal(at, m.Footballers[3].Position);
        KillAll(m);
        Assert.True(m.AllDead);
    }

    [Fact]
    public void AtFullTimeWinnersCelebrateAndLosersCollapse()
    {
        var m = Make(new SoccerConfig { MatchSeconds = 8, KeeperSaveChance = 0 });
        KillAll(m, f => f.Team == SoccerTeam.Home); // nobody of Away can stop it
        m.Push(new Vector2(30, 0), 0, 1);
        var whistles = new List<SoccerWhistle>();
        m.Whistled += whistles.Add;
        Run(m, 9);
        Assert.Equal(SoccerPhase.FullTime, m.Phase);
        Assert.Equal(SoccerWhistle.FullTime, whistles[^1]);
        Assert.Equal(SoccerTeam.Home, m.Winner);
        Assert.All(m.Footballers.Where(f => f.Alive), f => Assert.Equal(FootballerState.Celebrating, f.State));

        var draw = Make(new SoccerConfig { MatchSeconds = 3 });
        Run(draw, 4);
        Assert.Null(draw.Winner);
        Assert.All(draw.Footballers, f => Assert.Equal(FootballerState.Standing, f.State));
    }

    // ---- data ----

    [Fact]
    public void TheShippedFileLoads()
    {
        var shipped = GameData.Load(Path.Combine(AppContext.BaseDirectory, "data")).Soccer;
        Assert.Equal(6, shipped.Match.TeamSize);
        Assert.Equal(0.5f, shipped.Match.KeeperSaveChance);
        Assert.Throws<DataFileException>(() => SoccerFile.Parse("""{ "version": 1, "match": { "team_size": 0 } }"""));
    }
}
