using Drycastle.ShooterCore.Data;
using Drycastle.ShooterCore.Events;
using Xunit;

namespace Drycastle.ShooterCore.Tests.Events;

/// <summary>The Event schedule (GLOSSARY): when the server starts an Event by itself, and which.</summary>
public class EventScheduleTests
{
    static EventScheduleFile Cfg(float first = 1, float gap = 2, params string[] kinds) => EventScheduleFile.Validate(new EventScheduleFile
    {
        FirstMinMinutes = first, FirstMaxMinutes = first, GapMinMinutes = gap, GapMaxMinutes = gap, RetrySeconds = 30,
        Weights = (kinds.Length == 0 ? EventScheduleFile.Schedulable : kinds).ToDictionary(k => k, _ => 1.0),
    });

    /// <summary>Ticks a second at a time until a kind is drawn; the seconds it took, or -1 after <paramref name="max"/>.</summary>
    static (int Seconds, string? Kind) Until(EventScheduler s, int max, bool round = true, int humans = 1, string? running = null)
    {
        for (var t = 1; t <= max; t++)
            if (s.Tick(1, round, humans, running) is { } kind) return (t, kind);
        return (-1, null);
    }

    [Fact]
    public void The_shipped_file_loads_and_draws_every_schedulable_kind()
    {
        var f = EventScheduleFile.Load(Path.Combine(AppContext.BaseDirectory, "data", "events.json"));
        Assert.True(f.Enabled);
        Assert.Equal(EventScheduleFile.Schedulable.OrderBy(k => k), f.Weights.Where(w => w.Value > 0).Select(w => w.Key).OrderBy(k => k));
        Assert.All(EventScheduleFile.Schedulable, k => Assert.True(EventBook.IsStartable(k)));
    }

    [Theory]
    [InlineData("""{"version":1,"weights":{"harvester":1}}""", "weights.harvester")]
    [InlineData("""{"version":1,"weights":{"bigfoot":-1}}""", "weights.bigfoot")]
    [InlineData("""{"version":1,"gap_min_minutes":5,"gap_max_minutes":4}""", "gap_min_minutes")]
    [InlineData("""{"version":1,"first_min_minutes":-1}""", "first_min_minutes")]
    [InlineData("""{"version":1,"retry_seconds":0}""", "retry_seconds")]
    public void A_bad_file_is_refused_with_the_field(string json, string field)
    {
        Assert.Contains(field, Assert.Throws<DataFileException>(() => EventScheduleFile.Parse(json)).Message);
    }

    [Fact]
    public void The_first_event_comes_after_the_first_delay_and_the_next_a_gap_after_it_ended()
    {
        var s = new EventScheduler(Cfg(first: 1, gap: 2), new Random(1));
        var (t, kind) = Until(s, 100);
        Assert.Equal(60, t);
        Assert.NotNull(kind);
        for (var i = 0; i < 1000; i++) Assert.Null(s.Tick(1, true, 1, kind)); // never while one runs, however long
        var (t2, kind2) = Until(s, 200);
        Assert.Equal(120, t2);
        Assert.NotEqual(kind, kind2); // not the same kind twice in a row
    }

    [Fact]
    public void The_clock_stands_still_without_a_round_or_a_human_or_when_off()
    {
        var s = new EventScheduler(Cfg(first: 1), new Random(1));
        Assert.Equal(-1, Until(s, 500, round: false).Seconds);
        Assert.Equal(-1, Until(s, 500, humans: 0).Seconds);
        s.On = false;
        Assert.Equal(-1, Until(s, 500).Seconds);
        s.On = true;
        Assert.Equal(60, Until(s, 100).Seconds);
    }

    [Fact]
    public void An_event_someone_else_started_counts_too()
    {
        var s = new EventScheduler(Cfg(first: 1, gap: 2, EventBook.Bigfoot, EventBook.Soccer), new Random(1));
        Assert.Null(s.Tick(1, true, 1, EventBook.Bigfoot)); // an admin's Bigfoot
        var (t, kind) = Until(s, 200);
        Assert.Equal(120, t); // the gap from its end, not what was left of the first delay
        Assert.Equal(EventBook.Soccer, kind);
    }

    [Fact]
    public void A_refused_kind_is_left_out_and_another_is_drawn_after_the_retry()
    {
        var s = new EventScheduler(Cfg(first: 1, gap: 2, EventBook.Scud, EventBook.Soccer), new Random(3));
        var first = Until(s, 100).Kind!;
        s.Refused(first);
        var (t, second) = Until(s, 100);
        Assert.Equal(30, t);
        Assert.NotEqual(first, second);
        s.Refused(second!);
        Assert.Equal(-1, Until(s, 30).Seconds); // both refused: that draw is empty, and everything is back in
        Assert.Equal(30, Until(s, 100).Seconds);
    }

    [Fact]
    public void A_new_round_starts_the_first_delay_again_and_now_skips_the_wait()
    {
        var s = new EventScheduler(Cfg(first: 1, gap: 9), new Random(1));
        Assert.Null(s.Tick(1, true, 1, EventBook.Thieves));
        s.Reset(); // the round ended the Thieves
        Assert.Equal(60, Until(s, 1000).Seconds);
        s.Reset();
        s.Hurry();
        Assert.Equal(1, Until(s, 10).Seconds);
    }

    [Fact]
    public void Weights_are_the_share_of_the_draws_and_zero_is_never()
    {
        var cfg = Cfg(first: 0, gap: 0);
        cfg.Weights = new() { [EventBook.Bigfoot] = 3, [EventBook.Soccer] = 1, [EventBook.Mass] = 0 };
        var rng = new Random(5);
        var counts = new Dictionary<string, int>();
        for (var i = 0; i < 4000; i++)
        {
            var kind = Until(new EventScheduler(cfg, rng), 5).Kind!; // a new schedule each time, so "not the last kind" does not shape the share
            counts[kind] = counts.GetValueOrDefault(kind) + 1;
        }
        Assert.False(counts.ContainsKey(EventBook.Mass));
        Assert.InRange(counts[EventBook.Bigfoot] / 4000.0, 0.70, 0.80);
    }
}
