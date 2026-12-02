using Drycastle.ShooterCore.Data;
using Drycastle.ShooterCore.Fsm;

namespace Drycastle.ShooterCore.Events;

/// <summary>
/// events.json: when the server starts an Event by itself (GLOSSARY "Event schedule"). Times are minutes but <see cref="RetrySeconds"/>. The first Event of a round comes
/// <see cref="FirstMinMinutes"/>..<see cref="FirstMaxMinutes"/> after its start, each later one <see cref="GapMinMinutes"/>..<see cref="GapMaxMinutes"/> after the last one ended
/// (whoever started that: the schedule, an admin, the harvester's own clock). <see cref="Weights"/> is the draw: a kind's share of the starts, 0 or absent: never drawn.
/// </summary>
public sealed class EventScheduleFile : IVersioned
{
    /// <summary>The kinds the schedule may draw. Not the harvester (its own clock, <see cref="HarvesterDirector"/>) and not the demon (part of the Holy Mass).</summary>
    public static readonly IReadOnlyList<string> Schedulable = new[] { EventBook.Bigfoot, EventBook.Thieves, EventBook.Scud, EventBook.Soccer, EventBook.Mass };

    public int Version { get; set; } = 1;
    /// <summary>Off: only an admin starts Events (<c>/event schedule on</c> turns it on for the session).</summary>
    public bool Enabled { get; set; } = true;
    public float FirstMinMinutes { get; set; } = 3;
    public float FirstMaxMinutes { get; set; } = 6;
    public float GapMinMinutes { get; set; } = 10;
    public float GapMaxMinutes { get; set; } = 20;
    /// <summary>A drawn kind that could not start (no pitch on the map, a Scud truck still out): another draw after this long.</summary>
    public float RetrySeconds { get; set; } = 30;
    /// <summary>The clock only runs with at least this many humans on the server.</summary>
    public int MinHumans { get; set; } = 1;
    public Dictionary<string, double> Weights { get; set; } = Schedulable.ToDictionary(k => k, _ => 1.0);

    public static EventScheduleFile Load(string path) => Validate(DataFile.Load<EventScheduleFile>(path));

    public static EventScheduleFile Parse(string json) => Validate(DataFile.Parse<EventScheduleFile>(json, "events.json"));

    public static EventScheduleFile Validate(EventScheduleFile f)
    {
        const string F = "events.json";
        if (!(f.FirstMinMinutes >= 0) || !(f.FirstMaxMinutes >= f.FirstMinMinutes)) throw new DataFileException($"{F}: first_min_minutes is 0 or more and not above first_max_minutes");
        if (!(f.GapMinMinutes >= 0) || !(f.GapMaxMinutes >= f.GapMinMinutes)) throw new DataFileException($"{F}: gap_min_minutes is 0 or more and not above gap_max_minutes");
        if (!(f.RetrySeconds >= 1)) throw new DataFileException($"{F}: retry_seconds is at least 1");
        if (f.MinHumans < 0) throw new DataFileException($"{F}: min_humans is 0 or more");
        foreach (var (kind, w) in f.Weights)
        {
            if (!Schedulable.Contains(kind)) throw new DataFileException($"{F}: weights.{kind} is not an event the schedule can start (it starts: {string.Join(", ", Schedulable)})");
            if (!double.IsFinite(w) || w < 0) throw new DataFileException($"{F}: weights.{kind} must be 0 or more");
        }
        return f;
    }
}

/// <summary>
/// The Event schedule (GLOSSARY): which Event the server starts by itself, and when. One clock: it runs while a round runs, enough humans play and no Event runs; when it runs out a
/// kind is drawn by weight (not the kind that ran last, when another can be drawn) and the host tries to start it. Pure: the host feeds it the tick and what the
/// <see cref="EventBook"/> says, and tells it when a drawn kind refused (<see cref="Refused"/>).
/// </summary>
public sealed class EventScheduler
{
    readonly EventScheduleFile _cfg;
    readonly Random _rng;
    readonly HashSet<string> _refused = new();
    Countdown _wait;
    Change<string?> _running;
    string? _last;

    public EventScheduler(EventScheduleFile cfg, Random rng)
    {
        _cfg = cfg; _rng = rng;
        On = cfg.Enabled;
        Reset();
    }

    /// <summary>Whether the schedule starts Events (events.json <c>enabled</c>, or an admin's <c>/event schedule on|off</c>).</summary>
    public bool On { get; set; }

    /// <summary>Seconds of its clock left before the next draw (it stands still while an Event runs, no round runs or too few humans play).</summary>
    public float Left => _wait.Left;

    public int MinHumans => _cfg.MinHumans;

    /// <summary>A new round: the first Event comes after the first delay again.</summary>
    public void Reset()
    {
        _wait.Start(Draw(_cfg.FirstMinMinutes, _cfg.FirstMaxMinutes));
        _running.Reset();
        _refused.Clear();
    }

    /// <summary>The next draw is due on the next tick the clock runs (<c>/event schedule now</c>).</summary>
    public void Hurry() => _wait.Cancel();

    /// <summary>The kind <see cref="Tick"/> drew could not start: it is left out of the draws until an Event has run.</summary>
    public void Refused(string kind) => _refused.Add(kind);

    /// <summary>One tick. <paramref name="running"/> is the kind of the running Event (null: none). Returns the kind to start now, or null.</summary>
    public string? Tick(float dt, bool roundRunning, int humans, string? running)
    {
        if (_running.Update(running, out var before))
        {
            if (running != null) { _last = running; _refused.Clear(); }
            else if (before != null) _wait.Start(Draw(_cfg.GapMinMinutes, _cfg.GapMaxMinutes)); // an Event ended, whoever started it
        }
        if (running != null || !On || !roundRunning || humans < _cfg.MinHumans) return null;
        if (_wait.Running && !_wait.Tick(dt)) return null;
        _wait.Start(_cfg.RetrySeconds); // if the start is refused; a start that works replaces it with the gap when that Event ends
        return Pick();
    }

    string? Pick()
    {
        var pool = _cfg.Weights.Where(w => w.Value > 0 && !_refused.Contains(w.Key)).OrderBy(w => w.Key, StringComparer.Ordinal).ToList();
        if (pool.Count == 0) { _refused.Clear(); return null; } // every kind refused: all of them again at the next retry
        if (pool.Count > 1) pool.RemoveAll(w => w.Key == _last);
        var roll = _rng.NextDouble() * pool.Sum(w => w.Value);
        foreach (var (kind, weight) in pool)
        {
            roll -= weight;
            if (roll < 0) return kind;
        }
        return pool[^1].Key;
    }

    float Draw(float minMinutes, float maxMinutes) => (minMinutes + (float)_rng.NextDouble() * (maxMinutes - minMinutes)) * 60f;
}
