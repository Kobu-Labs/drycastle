using System.Numerics;
using Drycastle.ShooterCore.Data;
using Drycastle.ShooterCore.Fsm;
using Drycastle.ShooterCore.Net;
using Drycastle.ShooterCore.Soccer;
using Xunit;
using Xunit.Abstractions;

namespace Drycastle.ShooterCore.Tests.Soccer;

/// <summary>A started match as a client sees it (#509): the shipped soccer.json, the world entities, the snapshot codec and the replica, a few seconds of 30 Hz ticks.</summary>
public class SoccerWorldTests
{
    const float Dt = 1f / 30;
    readonly ITestOutputHelper _out;

    public SoccerWorldTests(ITestOutputHelper output)
    {
        _out = output;
        StateMachineDiagnostics.Strict = true;
    }

    [Fact]
    public void AStartedMatchMovesTheFootballersOnTheClient()
    {
        var shipped = GameData.Load(Path.Combine(AppContext.BaseDirectory, "data")).Soccer;
        var types = new WorldEntityRegistry();
        FootballerRules.Register(types);
        SoccerBallRules.Register(types);
        var entities = new WorldEntityManager(types);
        var replica = new WorldReplica(types);
        entities.Spawned += s => replica.OnEvent(EventKind.WorldSpawn, WorldCodec.EncodeSpawn(s.Id, s.Type, s.State));
        var match = new SoccerMatch(shipped.Match, new Pitch(new Vector3(364.4f, 187.2f, 75f), 0.075f, 82.3f, 40.5f, 7.32f, 2.44f), 11);
        var players = new List<(ushort Id, FootballerEntity E)>();
        foreach (var f in match.Footballers)
        {
            var e = new FootballerEntity(match, f, (ushort)(f.Index + 1), (ushort)(100 + f.Index), (_, _) => 5f);
            players.Add((entities.Spawn(e)!.Value, e));
        }
        var ball = new SoccerBallEntity(match, (_, _) => 5f);
        var ballId = entities.Spawn(ball)!.Value;

        var encoder = new WorldSnapshotEncoder();
        var start = players.ToDictionary(p => p.Id, p => replica.Entities[p.Id].State.Position);
        var seenStates = new HashSet<byte>();
        var moved = new HashSet<ushort>();
        var firstMoves = new List<float>();
        var ballStart = replica.Entities[ballId].State.Position;
        var movedAtOnce = 0;
        for (uint tick = 1; tick <= 8 * 30; tick++)
        {
            match.Tick(Dt);
            entities.Tick(Dt);
            foreach (var p in encoder.Encode(tick, replica.AckTick, entities.Snapshot())) replica.Apply(p);
            if (tick == 30) movedAtOnce = moved.Count;
            foreach (var (id, _) in players)
            {
                var s = replica.Entities[id].State;
                seenStates.Add(s.State);
                if (Vector3.Distance(s.Position, start[id]) > 1f && moved.Add(id)) firstMoves.Add(tick / 30f);
            }
        }
        _out.WriteLine($"first moves at {string.Join(" ", firstMoves.Select(t => t.ToString("F1")))} s; moved {moved.Count}/{players.Count}, states seen {string.Join(",", seenStates.Order())}, ball moved {Vector3.Distance(replica.Entities[ballId].State.Position, ballStart):F1} m, phase {match.Phase}");
        Assert.True(movedAtOnce >= players.Count - 1, "the teams run onto the pitch from the first second, not stand until the kickoff");
        Assert.True(moved.Count >= players.Count - 2, "after 8 s the Footballers are not where they started");
        Assert.Contains((byte)FootballerState.Jogging, seenStates);
        Assert.True(Vector3.Distance(replica.Entities[ballId].State.Position, ballStart) > 1f, "the ball moved");
    }
}
