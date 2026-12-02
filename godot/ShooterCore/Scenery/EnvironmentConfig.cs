using System.Globalization;
using Drycastle.ShooterCore.Data;

namespace Drycastle.ShooterCore.Scenery;

/// <summary>
/// environment.json: the day/night clock defaults. Server flags (--time, --day-length, --freeze-time) override these
/// through <see cref="ToClock"/>. Times are "HH:MM" in 24 hour format.
/// </summary>
public sealed class EnvironmentConfig : IVersioned
{
    public int Version { get; set; }
    public string StartTime { get; set; } = "08:00";
    public double DayLengthMinutes { get; set; } = DayClock.DefaultDayLengthMinutes;
    /// <summary>When set, the clock is frozen at this time of day.</summary>
    public string? FrozenTime { get; set; }
    /// <summary>Ambient light floor at night so the world is never pitch black (0 would be fully dark).</summary>
    public float MinAmbient { get; set; } = 0.10f;
    /// <summary>How a street lamp lights up at night (the lens, the beam): the same kind of numbers as a vehicle's <c>lights</c>.</summary>
    public LampLook Lamp { get; set; } = new();
    /// <summary>The shootable plate of a road sign (ADR 0039).</summary>
    public SignPlateLook SignPlate { get; set; } = new();
    /// <summary>The weather that comes by itself: a weighted table of thunderstorm and snow (Weather, #230, #510).</summary>
    public WeatherLook Weather { get; set; } = new();

    public static EnvironmentConfig Parse(string json)
    {
        var c = DataFile.Parse<EnvironmentConfig>(json, "environment.json");
        c.Validate();
        return c;
    }

    public static EnvironmentConfig Load(string path)
    {
        var c = DataFile.Load<EnvironmentConfig>(path);
        c.Validate();
        return c;
    }

    void Validate()
    {
        ParseHhMm(StartTime, "start_time");
        if (FrozenTime != null) ParseHhMm(FrozenTime, "frozen_time");
        if (!(DayLengthMinutes > 0)) throw new DataFileException("environment.json: day_length_minutes must be above 0");
        if (MinAmbient < 0 || MinAmbient > 1) throw new DataFileException("environment.json: min_ambient must be 0..1");
        if (!(Lamp.RangeM > 0) || !(Lamp.AngleDeg > 0 && Lamp.AngleDeg < 90) || Lamp.Energy < 0 || Lamp.LensEnergy < 0)
            throw new DataFileException("environment.json: lamp needs range_m above 0, angle_deg 0..90 (exclusive), energy and lens_energy 0 or more");
        if (!(Lamp.HitRadiusM > 0) || !(Lamp.RespawnSeconds > 0) || !(Lamp.FlickerSeconds > 0))
            throw new DataFileException("environment.json: lamp needs hit_radius_m, respawn_seconds and flicker_seconds above 0");
        if (!(SignPlate.HitRadiusM > 0) || !(SignPlate.RespawnSeconds > 0))
            throw new DataFileException("environment.json: sign_plate needs hit_radius_m and respawn_seconds above 0");
        Weather.Validate();
    }

    /// <summary>"HH:MM" to minute of the day (0..1439). Throws <see cref="DataFileException"/> naming the field on bad input.</summary>
    public static int ParseHhMm(string s, string what = "time")
    {
        var p = s.Split(':');
        if (p.Length != 2 || p[0].Length != 2 || p[1].Length != 2
            || !int.TryParse(p[0], NumberStyles.None, CultureInfo.InvariantCulture, out var h)
            || !int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out var m)
            || h < 0 || h > 23 || m < 0 || m > 59)
            throw new DataFileException($"{what}: \"{s}\" is not a time of day, expected HH:MM");
        return h * 60 + m;
    }

    /// <summary>
    /// The clock the server runs. <paramref name="timeOverride"/> is the --time flag; <paramref name="freeze"/> is
    /// --freeze-time. The file's frozen_time also freezes the clock, at that time unless --time is given.
    /// </summary>
    public DayClock ToClock(string? timeOverride = null, double? dayLengthMinutesOverride = null, bool freeze = false)
    {
        var frozen = freeze || FrozenTime != null;
        var time = timeOverride ?? (frozen ? FrozenTime ?? StartTime : StartTime);
        var minutes = dayLengthMinutesOverride ?? DayLengthMinutes;
        if (!(minutes > 0)) throw new DataFileException("--day-length must be above 0 minutes");
        return new DayClock
        {
            StartMinute = ParseHhMm(time, "--time"),
            DayLengthSeconds = minutes * 60.0,
            Frozen = frozen,
        };
    }
}

/// <summary>
/// The light of one street lamp at full night (environment.json <c>lamp</c>): a spot beam straight down from the luminaire, like a vehicle headlamp
/// (<c>BeamRange</c>/<c>BeamAngle</c> in vehicles.json), and a lit lens that blooms. <see cref="AngleDeg"/> is the half angle of the cone.
/// Tuned by eye: nothing here was seen in the game.
/// </summary>
public sealed class LampLook
{
    public double RangeM { get; set; } = 12;
    public double AngleDeg { get; set; } = 55;
    public double Energy { get; set; } = 4;
    public string Colour { get; set; } = "#ffc773";
    /// <summary>Emission of the lens at full night; above the bloom threshold (2) on purpose (ADR 0030).</summary>
    public double LensEnergy { get; set; } = 6;
    /// <summary>A pole lamp is broken by a round that passes within this many metres of its head.</summary>
    public double HitRadiusM { get; set; } = 0.25;
    /// <summary>A broken pole lamp stays dark this long, then flickers for <see cref="FlickerSeconds"/> and is lit again (ADR 0037).</summary>
    public float RespawnSeconds { get; set; } = 120;
    public float FlickerSeconds { get; set; } = 3;
}

/// <summary>
/// The shootable plate of a road sign (environment.json <c>sign_plate</c>, ADR 0039). A round that passes within <see cref="HitRadiusM"/> of the plate's centre
/// (the asset's "plates" point) bends it; it hangs bent for <see cref="RespawnSeconds"/> and is whole again. Tuned by eye: nothing here was seen in the game.
/// </summary>
public sealed class SignPlateLook
{
    public double HitRadiusM { get; set; } = 0.3;
    public float RespawnSeconds { get; set; } = 120;
}

/// <summary>
/// The weather (environment.json <c>weather</c>, GLOSSARY "Weather"): clear for a random <see cref="EveryMinutes"/>, then one entry of the <see cref="Table"/> picked by weight, for its own random
/// <see cref="WeatherEntry.LastingMinutes"/>, then clear again. A new weather is a new row (and its <see cref="WeatherPhase"/>). Each range is [min, max]. Tuned by eye: nothing here was seen in the game.
/// </summary>
public sealed class WeatherLook
{
    public double[] EveryMinutes { get; set; } = { 20, 40 };
    public List<WeatherEntry> Table { get; set; } = new()
    {
        new() { Id = "storm", Weight = 3, LastingMinutes = new[] { 4.0, 7.0 } },
        new() { Id = "snow", Weight = 1, LastingMinutes = new[] { 5.0, 8.0 } },
    };

    /// <summary>The entry of this phase, or null when the table has none (it is then never picked and a force of it does nothing).</summary>
    public WeatherEntry? Entry(WeatherPhase phase) => Table.FirstOrDefault(e => e.Phase == phase);

    /// <summary>The thunderstorm's row, or the defaults when the table has none (what the client reads when no storm can come).</summary>
    public WeatherEntry Storm => Entry(WeatherPhase.Storm) ?? new() { Id = "storm" };
    /// <summary>The snow's row, or the defaults when the table has none.</summary>
    public WeatherEntry Snow => Entry(WeatherPhase.Snow) ?? new() { Id = "snow", LastingMinutes = new[] { 5.0, 8.0 } };

    /// <summary>The entry a roll 0..1 lands on: the table laid end to end, each as long as its weight.</summary>
    public WeatherEntry Pick(double roll)
    {
        var total = Table.Sum(e => e.Weight);
        var at = Math.Clamp(roll, 0.0, 1.0) * total;
        foreach (var e in Table)
        {
            if (at < e.Weight) return e;
            at -= e.Weight;
        }
        return Table.Last(e => e.Weight > 0); // a roll of exactly 1
    }

    internal void Validate()
    {
        WeatherEntry.Range(EveryMinutes, "every_minutes");
        if (Table is not { Count: > 0 }) throw new DataFileException("environment.json: weather.table needs at least one weather");
        foreach (var e in Table) e.Validate();
        var dup = Table.GroupBy(e => e.Phase).FirstOrDefault(g => g.Count() > 1);
        if (dup != null) throw new DataFileException($"environment.json: weather.table has \"{dup.First().Id}\" twice");
        if (!(Table.Sum(e => e.Weight) > 0)) throw new DataFileException("environment.json: weather.table needs a weight above 0 somewhere");
    }
}

/// <summary>
/// One weather of the table (environment.json <c>weather.table</c>): its <see cref="Id"/> ("storm", "snow": names a <see cref="WeatherPhase"/>), how often it is picked (<see cref="Weight"/>
/// against the others'), how long it lasts, and how long the client's sky takes to follow it (<see cref="FadeSeconds"/>). The rest is only read by its own weather: a thunderstorm's strikes and rain,
/// the snow's flakes and wind.
/// </summary>
public sealed class WeatherEntry
{
    public string Id { get; set; } = "";
    public double Weight { get; set; } = 1;
    public double[] LastingMinutes { get; set; } = { 4, 7 };
    public float FadeSeconds { get; set; } = 20;

    /// <summary>Storm: a lightning strike every this many seconds, landing this many metres away from every player.</summary>
    public double[] StrikeSeconds { get; set; } = { 5, 18 };
    public double[] StrikeDistanceM { get; set; } = { 150, 1500 };
    /// <summary>Storm: rain drops falling in the box round the camera at the height of a storm (0 turns the rain off).</summary>
    public int RainAmount { get; set; } = 4000;
    /// <summary>Storm: the rain loop's level offset at the height of a storm, on top of sounds.json <c>weather.rain</c>.</summary>
    public float RainDb { get; set; }
    /// <summary>Storm: how much further the rain drops, and the more it is muffled, in a bunker or the garage (a vehicle counts half).</summary>
    public float RainIndoorDb { get; set; } = -14;

    /// <summary>Snow: flakes drifting in the box round the camera at the height of a snowfall (0 turns the snow off).</summary>
    public int FlakeAmount { get; set; } = 5000;
    /// <summary>Snow: the wind loop's level offset at the height of a snowfall, on top of sounds.json <c>weather.snow_wind</c>.</summary>
    public float WindDb { get; set; }
    /// <summary>Snow: how much further the wind drops, and the more it is muffled, in a bunker or the garage (a vehicle counts half).</summary>
    public float WindIndoorDb { get; set; } = -12;

    /// <summary>What this entry's id names; <see cref="WeatherPhase.Clear"/> when it names nothing.</summary>
    public WeatherPhase Phase => Id switch { "storm" => WeatherPhase.Storm, "snow" => WeatherPhase.Snow, _ => WeatherPhase.Clear };

    internal void Validate()
    {
        var at = $"weather.table \"{Id}\"";
        if (Phase == WeatherPhase.Clear) throw new DataFileException($"environment.json: {at} is not a weather (storm, snow)");
        if (!(Weight >= 0)) throw new DataFileException($"environment.json: {at} weight must be 0 or more");
        Range(LastingMinutes, "lasting_minutes", at);
        if (!(FadeSeconds > 0)) throw new DataFileException($"environment.json: {at} fade_seconds must be above 0");
        if (Phase == WeatherPhase.Storm)
        {
            Range(StrikeSeconds, "strike_seconds", at); Range(StrikeDistanceM, "strike_distance_m", at);
            if (RainAmount is < 0 or > 20000) throw new DataFileException($"environment.json: {at} rain_amount must be 0..20000");
            if (!(RainDb is >= -40 and <= 12) || !(RainIndoorDb is >= -60 and <= 0)) throw new DataFileException($"environment.json: {at} rain_db must be -40..12 and rain_indoor_db -60..0");
        }
        else
        {
            if (FlakeAmount is < 0 or > 20000) throw new DataFileException($"environment.json: {at} flake_amount must be 0..20000");
            if (!(WindDb is >= -40 and <= 12) || !(WindIndoorDb is >= -60 and <= 0)) throw new DataFileException($"environment.json: {at} wind_db must be -40..12 and wind_indoor_db -60..0");
        }
    }

    internal static void Range(double[]? r, string name, string at = "weather")
    {
        if (r is not { Length: 2 } || !(r[0] > 0) || r[0] > r[1])
            throw new DataFileException($"environment.json: {at}.{name} must be [min, max] with 0 < min <= max");
    }
}
