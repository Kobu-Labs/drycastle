using System.Numerics;
using Drycastle.ShooterCore.Buildings.Destruction;
using Drycastle.ShooterCore.Ice;
using Drycastle.ShooterCore.Net;
using Xunit;

namespace Drycastle.ShooterCore.Tests.Ice;

/// <summary>The server's ice and a client's copy of it, joined by the events the server says: the same cells whatever the carves and the plan's ticks do in between.</summary>
public class IceReplicaTests
{
    static readonly DestructionConfig Cfg = DestructionConfig.Default;
    const int FirstIndex = 7;

    sealed class Server
    {
        public readonly IceSheet Sheet = IceSheet.Build(IceWorlds.Lake(), FirstIndex);
        public readonly IceCycle Cycle;
        public readonly IceStream Stream;
        public readonly List<(EventKind Kind, byte[] Payload)> Said = [];
        public bool Snowing = true;
        readonly Random _rng = new(11);

        public Server()
        {
            Cycle = new IceCycle(Sheet, 3, IceCycle.Inline(Cfg.Ice), authoritative: true);
            Stream = new IceStream(Cycle);
            Stream.Said += (k, p) => Said.Add((k, p));
        }

        public void Run(double seconds, int carvesPerSecond = 3)
        {
            for (var t = 0.0; t < seconds; t += 0.1)
            {
                Cycle.Update(0.1, Snowing);
                if (_rng.NextDouble() < carvesPerSecond * 0.1) Carve();
            }
        }

        /// <summary>A sphere on a random cell of a random tile: as a blast or a bullet would, one 242 (an op that takes nothing is still counted: the clients count it too).</summary>
        void Carve()
        {
            var t = Sheet.Tiles[_rng.Next(Sheet.Tiles.Count)];
            int i;
            do i = _rng.Next(t.Grid.Count); while (!t.Grid.Original(i));
            var (x, y, _) = t.Grid.Coords(i);
            var op = CarveOp.From(t.Grid, t.Grid.ToMap(new Vector3(x + 0.5f, y + 0.5f, 0.5f)), 0.3f + (float)_rng.NextDouble() * 3f)!.Value;
            var r = t.Cells.Apply(op, Cfg);
            Stream.Carved(new HouseCarveMsg(t.Grid.Index, t.Cells.OpSeq, op, r.Hash));
        }
    }

    static IceReplica Client(List<ushort> resyncs)
    {
        var sheet = IceSheet.Build(IceWorlds.Lake(), FirstIndex);
        return new IceReplica(sheet, Cfg) { RequestResync = resyncs.Add };
    }

    /// <summary>Feeds the events and waits for the plans (they are made on workers) until everything is applied.</summary>
    static void Feed(IceReplica c, IEnumerable<(EventKind Kind, byte[] Payload)> events)
    {
        foreach (var (k, p) in events) { Assert.True(c.Accepts(k, p)); c.Enqueue(k, p); }
        var changed = new List<int>();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (c.Queued > 0 || c.Cycle.Pending)
        {
            c.Drain(changed, 50);
            Assert.True(DateTime.UtcNow < until, "the client did not catch up");
            Thread.Sleep(1);
        }
    }

    static void AssertSame(IceSheet server, IceSheet client)
    {
        Assert.Equal(server.Hash(), client.Hash());
        for (var i = 0; i < server.Tiles.Count; i++) Assert.Equal(server.Tiles[i].Cells.OpSeq, client.Tiles[i].Cells.OpSeq);
    }

    [Fact]
    public void A_client_that_follows_the_stream_has_the_servers_ice_through_a_freeze_a_thaw_and_a_freeze_with_carves_in_between()
    {
        var s = new Server();
        var resyncs = new List<ushort>();
        var c = Client(resyncs);
        s.Run(30);
        Feed(c, s.Said); s.Said.Clear();
        AssertSame(s.Sheet, c.Sheet);
        Assert.Equal(IcePhase.Freezing, c.Cycle.Phase);
        s.Run(80);
        s.Snowing = false;
        s.Run(60);                     // frozen, then a thaw under way
        s.Snowing = true;
        s.Run(30);                     // snow back in the middle of it
        Feed(c, s.Said); s.Said.Clear();
        AssertSame(s.Sheet, c.Sheet);
        Assert.Equal(s.Cycle.Phase, c.Cycle.Phase);
        s.Run(120);
        Feed(c, s.Said); s.Said.Clear();
        AssertSame(s.Sheet, c.Sheet);
        Assert.Empty(resyncs);         // no op ever landed on a state unlike the server's: the hashes held all along
    }

    [Theory]
    [InlineData(25.0)]    // a joiner in the middle of the freeze
    [InlineData(140.0)]   // a joiner while it is Frozen
    [InlineData(1000.0)]  // a joiner in the middle of a thaw (the snow stopped at 140 s)
    public void A_joiner_gets_the_state_and_the_stream_and_then_follows_it(double seconds)
    {
        var s = new Server();
        s.Run(Math.Min(seconds, 140));
        if (seconds > 140) { s.Snowing = false; s.Run(60); }
        var job = s.Stream.BeginJoin();
        Assert.NotNull(job);
        s.Said.Clear();
        var encoded = job!.Join.Encode();
        s.Run(40);                    // the server goes on while the catch-up is encoded
        var catchUp = s.Stream.Complete(job, encoded);
        Assert.NotNull(catchUp);
        var resyncs = new List<ushort>();
        var c = Client(resyncs);
        s.Said.Clear();
        Feed(c, catchUp!);
        Assert.Equal(s.Cycle.Phase, c.Cycle.Phase);
        AssertSame(s.Sheet, c.Sheet);
        s.Run(30);
        Feed(c, s.Said); s.Said.Clear();
        AssertSame(s.Sheet, c.Sheet);
        Assert.Empty(resyncs);
    }

    [Fact]
    public void A_catch_up_taken_before_a_phase_change_is_stale()
    {
        var s = new Server();
        s.Run(20);
        var job = s.Stream.BeginJoin()!;
        var encoded = job.Join.Encode();
        s.Snowing = false;
        s.Run(2);   // the freeze turns to a thaw
        Assert.Null(s.Stream.Complete(job, encoded));
        Assert.NotNull(s.Stream.BeginJoin());
    }

    [Fact]
    public void An_open_ice_has_nothing_to_send_a_joiner_and_a_round_reset_melts_the_client()
    {
        var s = new Server();
        Assert.Null(s.Stream.BeginJoin());
        var c = Client([]);
        s.Run(30);
        Feed(c, s.Said); s.Said.Clear();
        Assert.True(c.Sheet.Tiles.Any(t => t.Cells.Damaged && t.Cells.RemovedCount < t.CellCount));
        s.Cycle.RoundReset();
        Feed(c, s.Said); s.Said.Clear();
        Assert.All(c.Sheet.Tiles, t => { Assert.Equal(t.CellCount, t.Cells.RemovedCount); Assert.Equal(0, t.Cells.OpSeq); });
        Assert.Equal(IcePhase.Open, c.Cycle.Phase);
    }

    [Fact]
    public void The_codecs_round_trip_and_refuse_bad_sizes()
    {
        var m = new IcePhaseMsg(IcePhase.Thawing, 0xDEADBEEF, IcePhaseFlags.Join | IcePhaseFlags.Removed, 1234);
        Assert.Equal(m, IceCodec.DecodePhase(IceCodec.EncodePhase(m)));
        Assert.Null(IceCodec.DecodePhase(new byte[9]));
        Assert.Null(IceCodec.DecodePhase(new byte[] { 9, 0, 0, 0, 0, 0, 0, 0, 0, 0 }));
        Assert.Equal(777, IceCodec.DecodeTick(IceCodec.EncodeTick(777)));
        Assert.Null(IceCodec.DecodeTick(new byte[3]));
    }

    [Fact]
    public void Only_the_ice_tiles_grid_indexes_are_the_ices()
    {
        var c = Client([]);
        var op = HouseCodec.EncodeCarve(new HouseCarveMsg(FirstIndex + 1, 1, new CarveOp(0, 0, 0, 4), 0));
        Assert.True(c.Accepts(EventKind.HouseCarve, op));
        Assert.False(c.Accepts(EventKind.HouseCarve, HouseCodec.EncodeCarve(new HouseCarveMsg(FirstIndex - 1, 1, new CarveOp(0, 0, 0, 4), 0))));
        Assert.False(c.Accepts(EventKind.HouseCarve, HouseCodec.EncodeCarve(new HouseCarveMsg((ushort)(FirstIndex + c.Sheet.Tiles.Count), 1, new CarveOp(0, 0, 0, 4), 0))));
        Assert.False(c.Accepts(EventKind.HouseSettings, [0, 0]));
    }
}
