using Drycastle.ShooterCore.Chat;
using Drycastle.ShooterCore.Net;
using Drycastle.ShooterCore.Scenery;

namespace Drycastle.Shooter.Net.Server.Weather;

/// <summary>
/// The weather on the server (Weather, #230, #510, GLOSSARY "Weather"): a <see cref="WeatherMachine"/> ticked every game tick. A change of phase goes to everyone
/// (<see cref="EventKind.WeatherState"/>) and to each joiner; a lightning strike goes to everyone (<see cref="EventKind.Lightning"/>). Thundernite reads <see cref="Storm"/>, the Frostbite slice <see cref="Snow"/>.
/// <c>/weather</c> (admin) tells the phase; <c>/weather storm</c>, <c>/weather snow</c> and <c>/weather clear</c> force it.
/// </summary>
internal sealed class WeatherServer
{
    readonly ServerContext _ctx;
    readonly WeatherMachine _weather;

    public WeatherServer(ServerContext ctx, WeatherLook cfg, Random rng)
    {
        _ctx = ctx;
        _weather = new WeatherMachine(cfg, rng);
        _weather.Changed += phase => _ctx.Broadcast(EventKind.WeatherState, WeatherCodec.EncodeState(phase));
    }

    /// <summary>A thunderstorm is on (Thundernite can be taken).</summary>
    public bool Storm => _weather.Storm;
    /// <summary>It is snowing (Frostbite can be taken).</summary>
    public bool Snow => _weather.Snow;

    public void Tick(double dt)
    {
        if (_weather.Tick((float)dt) is { } strike) _ctx.Broadcast(EventKind.Lightning, WeatherCodec.EncodeStrike(strike));
    }

    /// <summary>Join: the phase (always, so a client that kept an old storm in its sky clears it).</summary>
    public void SendOnJoin(ServerClient c) => _ctx.SendEvent(c, EventKind.WeatherState, WeatherCodec.EncodeState(_weather.Phase));

    /// <summary>"/weather": tells the phase and the time left; "storm", "snow" or "clear" forces it for everyone.</summary>
    public void Chat(ServerClient c, IReadOnlyList<string> args)
    {
        if (args.Count == 0)
        {
            _ctx.ChatTo(c, ChatLineKind.Info, $"The weather is {Name(_weather.Phase)} for {_weather.SecondsLeft / 60:0.#} more minutes.");
            return;
        }
        WeatherPhase? phase = args[0] switch { "storm" => WeatherPhase.Storm, "snow" => WeatherPhase.Snow, "clear" => WeatherPhase.Clear, _ => null };
        if (phase is not { } p) { _ctx.ChatTo(c, ChatLineKind.Info, "Usage: /weather [storm|snow|clear]"); return; }
        if (!_weather.Has(p)) { _ctx.ChatTo(c, ChatLineKind.Info, $"The weather table has no {Name(p)}."); return; }
        var changed = _weather.Force(p);
        _ctx.ChatTo(c, ChatLineKind.Info, $"{c.Name} {(changed ? "made" : "kept")} the weather {Name(p)}.");
    }

    static string Name(WeatherPhase p) => p switch { WeatherPhase.Storm => "a thunderstorm", WeatherPhase.Snow => "snow", _ => "clear" };
}
