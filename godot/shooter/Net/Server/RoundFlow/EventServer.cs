using Godot;
using Drycastle.ShooterCore.Chat;
using Drycastle.ShooterCore.Events;
using Drycastle.ShooterCore.Match;

namespace Drycastle.Shooter.Net.Server.RoundFlow;

/// <summary>
/// The Events (GLOSSARY "Event") a server can run, as one table of handlers per kind. <c>/event &lt;kind&gt;</c> starts a kind through
/// it and <c>/event current end|cancel</c> picks the handler by the kind of the running event (<see cref="EventBook.Current"/>), so the chat commands know no kind.
/// A new kind is: a constant and <see cref="EventBook.Startable"/> (ShooterCore), a choice in <c>ChatCommands</c>, and one <see cref="Register"/> line in <c>NetServer.BuildFeatures</c>
/// with its start, end (as a win) and cancel (no reward; none when the kind can only end). Each handler tells the chat what it did and books its own end in
/// the <see cref="EventBook"/>. The Demon is no kind of its own: it is part of the Holy Mass's run (<c>Parish/DemonServer.cs</c>).
/// The Event schedule (<see cref="EventScheduler"/>, events.json) starts kinds through the same table with no admin (<see cref="Tick"/>): a start handler takes a null
/// client, and its answers then go to the server log (<see cref="ServerContext.ChatTo"/>).
/// </summary>
internal sealed class EventServer
{
    readonly ServerContext _ctx;
    readonly EventBook _book;
    readonly EventScheduler _schedule;
    readonly EventHandlers<ServerClient?> _handlers = new();

    public EventServer(ServerContext ctx, EventBook book, EventScheduler schedule) { _ctx = ctx; _book = book; _schedule = schedule; }

    /// <summary>One kind of event: its name in the chat, how an admin starts it, ends it (a win) and cancels it (none: it can only end).</summary>
    /// <param name="start">Null client: the Event schedule starts it (no admin to answer).</param>
    public void Register(string kind, string name, Action<ServerClient?> start, Action<ServerClient> end, Action<ServerClient>? cancel = null) =>
        _handlers.Register(kind, name, start, c => end(c!), cancel == null ? null : c => cancel(c!)); // end and cancel are only ever an admin's

    /// <summary>Once a tick: the Event schedule's clock, and the start of the kind it drew. A kind that refuses (its handler booked no run) is left out of the next draws.</summary>
    public void Tick(float dt)
    {
        var humans = _ctx.Players.Values.Count(o => !o.IsBot && o.Joined);
        if (_schedule.Tick(dt, _ctx.Match.Phase == MatchPhase.Running, humans, _book.Current?.Kind) is not { } kind) return;
        _handlers.Start(kind, null);
        if (_book.Current?.Kind == kind) { GD.Print($"server: event schedule: started {kind}"); return; }
        _schedule.Refused(kind);
        GD.Print($"server: event schedule: {kind} could not start (the reason is the line above), another draw follows");
    }

    /// <summary>A new round: the first Event comes after the first delay again.</summary>
    public void RoundReset() => _schedule.Reset();

    /// <summary>"/event schedule": says the schedule's state; "on" / "off" turn it on or off for this session, "now" makes the next draw due at once.</summary>
    public void Schedule(ServerClient c, string action)
    {
        switch (action)
        {
            case "": break;
            case "on": _schedule.On = true; break;
            case "off": _schedule.On = false; break;
            case "now": _schedule.On = true; _schedule.Hurry(); break;
            default: _ctx.ChatTo(c, ChatLineKind.Error, "Usage: /event schedule (its state), /event schedule on, off or now (the next event at once)."); return;
        }
        var left = (int)MathF.Ceiling(_schedule.Left);
        var said = !_schedule.On ? "The event schedule is off: only /event starts events."
            : _book.Current is { } run ? $"The event schedule is on. The {run.Kind} event runs; the next one comes some minutes after it ends."
            : $"The event schedule is on. The next event is drawn in {left / 60}:{left % 60:00} (the clock runs while a round runs and {(_schedule.MinHumans == 1 ? "a player is" : $"{_schedule.MinHumans} players are")} on the server).";
        _ctx.ChatTo(c, ChatLineKind.Info, said);
    }

    /// <summary>"/event &lt;kind&gt;": starts the kind (false when the table has none by that name).</summary>
    public bool Start(string kind, ServerClient admin) => _handlers.Start(kind, admin);

    /// <summary>"/event current end" (a win, for testing) or "/event current cancel" (gone, no reward): the handler of the running kind.</summary>
    public void Current(ServerClient c, string action)
    {
        if (action is not ("end" or "cancel")) { _ctx.ChatTo(c, ChatLineKind.Error, "Usage: /event current end (conclude it as a win) or /event current cancel (remove it, no reward)."); return; }
        var name = "";
        var handled = action == "end" ? _handlers.End(_book, c) : _handlers.Cancel(_book, c, out name);
        switch (handled)
        {
            case EventHandled.NoneRunning: _ctx.ChatTo(c, ChatLineKind.Info, "No event is running."); break;
            case EventHandled.CannotCancel: _ctx.ChatTo(c, ChatLineKind.Error, $"The {name} takes /event current end."); break;
        }
    }
}
