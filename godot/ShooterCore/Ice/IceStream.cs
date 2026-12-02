using Drycastle.ShooterCore.Buildings.Destruction;
using Drycastle.ShooterCore.Net;

namespace Drycastle.ShooterCore.Ice;

/// <summary>A joiner's catch-up in the making: <see cref="IceStream.BeginJoin"/> takes it, a worker encodes it, <see cref="IceStream.Complete"/> turns it into the events to send.</summary>
public sealed class IceJoinJob
{
    internal IceJoinJob(IceJoin join, int generation, int mark) { Join = join; Generation = generation; Mark = mark; }
    public IceJoin Join { get; }
    internal int Generation { get; }
    internal int Mark { get; }
}

/// <summary>
/// Everything the ice sheet says, in order (docs/ice.md): the phase messages and plan ticks of an <see cref="IceCycle"/> and the carve ops the server hands to
/// <see cref="Carved"/>. A listener sends <see cref="Said"/> to everyone who is up to date. It also keeps what a joiner needs to be up to date: the stream since the
/// running plan started (Freezing, Thawing), or since the joiner's capture (Frozen), which a joiner replays after the state the plan began from. Each plan's stream is
/// short (ten ticks a second for at most a few minutes, and the ops), cleared at the next phase.
/// </summary>
public sealed class IceStream
{
    readonly IceCycle _cycle;
    readonly List<(EventKind Kind, byte[] Payload)> _log = [];
    int _joins, _generation;

    public IceStream(IceCycle cycle)
    {
        _cycle = cycle;
        cycle.PhaseChanged += m => { _generation++; _log.Clear(); Say(EventKind.IcePhase, IceCodec.EncodePhase(m), keep: false); };
        cycle.Ticked += t => Say(EventKind.IceTick, IceCodec.EncodeTick(t));
    }

    /// <summary>Raised for every message of the ice, at once, in the order a client must apply them.</summary>
    public event Action<EventKind, byte[]>? Said;

    /// <summary>A carve op (242) applied to an ice tile: said to everyone.</summary>
    public void Carved(HouseCarveMsg m) => Say(EventKind.HouseCarve, HouseCodec.EncodeCarve(m));

    void Say(EventKind kind, byte[] payload, bool keep = true)
    {
        if (keep && (_joins > 0 || _cycle.Phase is IcePhase.Freezing or IcePhase.Thawing)) _log.Add((kind, payload));
        Said?.Invoke(kind, payload);
    }

    /// <summary>A joiner's catch-up: null when the ice is Open (nothing to say).</summary>
    public IceJoinJob? BeginJoin()
    {
        if (_cycle.CaptureJoin() is not { } join) return null;
        _joins++;
        return new IceJoinJob(join, _generation, _log.Count);
    }

    /// <summary>The joiner left before it was done.</summary>
    public void Abandon(IceJoinJob job) { _joins--; if (_joins == 0 && _cycle.Phase is not (IcePhase.Freezing or IcePhase.Thawing)) _log.Clear(); }

    /// <summary>
    /// The events that bring the joiner up to date, from <see cref="IceJoin.Encode"/>'s messages: the state, the phase message, and the stream since. Null when the phase
    /// changed meanwhile (the capture is stale: the caller takes a new one; everyone is told of the change, a joiner in the middle of a catch-up not yet).
    /// </summary>
    public List<(EventKind Kind, byte[] Payload)>? Complete(IceJoinJob job, List<byte[]> encoded)
    {
        if (job.Generation != _generation) { Abandon(job); return null; }
        var all = new List<(EventKind, byte[])>(encoded.Count + _log.Count + 1);
        var phase = (EventKind.IcePhase, IceCodec.EncodePhase(job.Join.Phase));
        if (job.Join.PlanState)
        {
            foreach (var m in encoded) all.Add((EventKind.IceStart, m));
            all.Add(phase);
            all.AddRange(_log.Skip(0));   // the whole stream of the plan so far
        }
        else
        {
            all.Add(phase);
            foreach (var m in encoded) all.Add((EventKind.HouseCells, m));
            all.AddRange(_log.Skip(job.Mark));   // the ops since the capture
        }
        Abandon(job);
        return all;
    }
}
