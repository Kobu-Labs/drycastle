using Xunit;
using Drycastle.ShooterCore.Net;
using Drycastle.ShooterCore.Scenery;

namespace Drycastle.ShooterCore.Tests.Scenery;

public class WeatherTests
{
    /// <summary>Clear 60 s, a storm 30 s (strikes every 5 s) or snow 20 s, by the given weights.</summary>
    static WeatherLook Look(double storm = 1, double snow = 0) => new()
    {
        EveryMinutes = new[] { 1.0, 1.0 },
        Table = new()
        {
            new() { Id = "storm", Weight = storm, LastingMinutes = new[] { 0.5, 0.5 }, StrikeSeconds = new[] { 5.0, 5.0 }, StrikeDistanceM = new[] { 150.0, 1500.0 }, FadeSeconds = 10 },
            new() { Id = "snow", Weight = snow, LastingMinutes = new[] { 1.0 / 3, 1.0 / 3 }, FadeSeconds = 10 },
        },
    };

    [Fact]
    public void Clear_for_a_wait_then_a_storm_with_strikes_then_clear_again()
    {
        var w = new WeatherMachine(Look(), new Random(3));
        var changes = new List<WeatherPhase>();
        w.Changed += changes.Add;
        var strikes = new List<LightningStrike>();
        for (var i = 0; i < 59 * 10; i++) Assert.Null(w.Tick(0.1f)); // 59 s: clear, no lightning
        Assert.False(w.Storm);
        for (var i = 0; i < 1000 && changes.Count < 1; i++) w.Tick(0.1f);
        Assert.True(w.Storm);
        for (var i = 0; i < 29 * 10; i++) if (w.Tick(0.1f) is { } s) strikes.Add(s); // 29 s of the 30 s storm: 5 s apart
        Assert.InRange(strikes.Count, 4, 6);
        Assert.All(strikes, s => { Assert.InRange(s.BearingDeg, 0f, 360f); Assert.InRange(s.DistanceM, 150f, 1500f); });
        for (var i = 0; i < 100 && changes.Count < 2; i++) w.Tick(0.1f);
        Assert.Equal(new[] { WeatherPhase.Storm, WeatherPhase.Clear }, changes);
        Assert.False(w.Storm);
    }

    [Fact]
    public void An_admin_can_force_either_phase()
    {
        var w = new WeatherMachine(Look(), new Random(1));
        Assert.True(w.ForceStorm());
        Assert.True(w.Storm);
        Assert.False(w.ForceStorm()); // already a storm: no change, the storm's time starts again
        Assert.True(w.ForceClear());
        Assert.False(w.Storm);
        Assert.Null(w.Tick(10f)); // no lightning in clear weather
    }

    [Fact]
    public void The_table_is_picked_by_weight()
    {
        var look = Look(storm: 3, snow: 1);
        Assert.Equal(WeatherPhase.Storm, look.Pick(0.0).Phase);
        Assert.Equal(WeatherPhase.Storm, look.Pick(0.74).Phase);
        Assert.Equal(WeatherPhase.Snow, look.Pick(0.76).Phase);
        Assert.Equal(WeatherPhase.Snow, look.Pick(1.0).Phase);
        Assert.Equal(WeatherPhase.Storm, Look(storm: 1, snow: 0).Pick(1.0).Phase); // a weight of 0 is never picked
        var rng = new Random(11);
        var snows = Enumerable.Range(0, 4000).Count(_ => look.Pick(rng.NextDouble()).Phase == WeatherPhase.Snow);
        Assert.InRange(snows, 850, 1150); // about a quarter: storm 3, snow 1
    }

    [Fact]
    public void After_a_clear_wait_the_machine_goes_to_the_weather_the_table_picks_for_its_own_time()
    {
        var w = new WeatherMachine(Look(storm: 0, snow: 1), new Random(5));
        var changes = new List<WeatherPhase>();
        w.Changed += changes.Add;
        for (var i = 0; i < 59 * 10; i++) w.Tick(0.1f);
        Assert.Equal(WeatherPhase.Clear, w.Phase);
        for (var i = 0; i < 20 && changes.Count < 1; i++) w.Tick(0.1f);
        Assert.Equal(WeatherPhase.Snow, w.Phase);
        Assert.True(w.Snow);
        Assert.False(w.Storm);
        Assert.InRange(w.SecondsLeft, 19f, 20.1f); // snow lasts its own 20 s, not the storm's 30
        for (var i = 0; i < 19 * 10; i++) Assert.Null(w.Tick(0.1f)); // no lightning in snow
        for (var i = 0; i < 100 && changes.Count < 2; i++) w.Tick(0.1f);
        Assert.Equal(new[] { WeatherPhase.Snow, WeatherPhase.Clear }, changes);
    }

    [Fact]
    public void Over_many_rounds_both_weathers_come_in_about_their_weights()
    {
        var w = new WeatherMachine(Look(storm: 3, snow: 1), new Random(2));
        var storms = 0; var snows = 0;
        w.Changed += p => { if (p == WeatherPhase.Storm) storms++; else if (p == WeatherPhase.Snow) snows++; };
        for (var i = 0; i < 4000 * 100; i++) w.Tick(0.5f); // 200000 s of rounds
        Assert.True(storms > snows * 2 && storms < snows * 4, $"{storms} storms, {snows} snows");
    }

    [Fact]
    public void An_admin_can_force_snow_and_going_from_one_weather_to_the_other_passes_clear()
    {
        var w = new WeatherMachine(Look(storm: 1, snow: 1), new Random(1));
        var changes = new List<WeatherPhase>();
        w.Changed += changes.Add;
        Assert.True(w.ForceSnow());
        Assert.True(w.Snow);
        Assert.Equal(20f, w.SecondsLeft, 1);
        Assert.False(w.ForceSnow()); // already snowing: no change, the snowfall's time starts again
        Assert.True(w.ForceStorm());
        Assert.True(w.Storm);
        Assert.Equal(new[] { WeatherPhase.Snow, WeatherPhase.Clear, WeatherPhase.Storm }, changes);
        Assert.True(w.ForceClear());
        Assert.False(w.Storm || w.Snow);
    }

    [Fact]
    public void A_force_of_a_weather_the_table_lacks_does_nothing()
    {
        var look = Look();
        look.Table.RemoveAll(e => e.Phase == WeatherPhase.Snow);
        var w = new WeatherMachine(look, new Random(1));
        Assert.False(w.Has(WeatherPhase.Snow));
        Assert.False(w.ForceSnow());
        Assert.Equal(WeatherPhase.Clear, w.Phase);
        Assert.True(w.Has(WeatherPhase.Clear));
    }

    [Fact]
    public void The_events_round_trip_and_refuse_garbage()
    {
        Assert.Equal(72, (int)EventKind.WeatherState);
        Assert.Equal(73, (int)EventKind.Lightning);
        Assert.True(WeatherCodec.TryDecodeState(WeatherCodec.EncodeState(WeatherPhase.Storm), out var phase));
        Assert.Equal(WeatherPhase.Storm, phase);
        Assert.True(WeatherCodec.TryDecodeState(WeatherCodec.EncodeState(WeatherPhase.Snow), out phase));
        Assert.Equal(WeatherPhase.Snow, phase);
        Assert.False(WeatherCodec.TryDecodeState(new byte[] { 9 }, out _));
        Assert.True(WeatherCodec.TryDecodeStrike(WeatherCodec.EncodeStrike(new LightningStrike(271.4f, 812f)), out var s));
        Assert.Equal((271.4f, 812f), (s.BearingDeg, s.DistanceM));
        Assert.False(WeatherCodec.TryDecodeStrike(new byte[] { 1, 2, 3 }, out _));
        var back = Assert.IsType<EventMsg>(Wire.DecodeReliable(Wire.Encode(new EventMsg((byte)EventKind.Lightning, WeatherCodec.EncodeStrike(new LightningStrike(0, 150))))));
        Assert.True(WeatherCodec.TryDecodeStrike(back.Payload, out _));
    }

    [Fact]
    public void A_full_storm_dims_the_sun_and_thickens_the_fog_and_thunder_arrives_late_and_quiet()
    {
        var day = DayCurve.Sample(12.0, 0.1f, DayCurve.MoonPeakEnergy, DayCurve.ExposureNight);
        Assert.Equal(day, StormSky.Apply(day, 0f, 0f));
        var storm = StormSky.Apply(day, 1f, 0f);
        Assert.Equal(day.SunEnergy * 0.2f, storm.SunEnergy, 4);
        Assert.Equal(day.AmbientEnergy * 0.6f, storm.AmbientEnergy, 4);
        Assert.Equal(day.FogDensity * 3f, storm.FogDensity, 6);
        Assert.True(StormSky.Apply(day, 1f, 1f).AmbientEnergy > storm.AmbientEnergy);
        Assert.Equal(1f, StormSky.FlashAt(0f), 3);
        Assert.Equal(0f, StormSky.FlashAt(StormSky.FlashSeconds));
        Assert.Equal(0f, StormSky.ThunderDb(150f), 3);
        Assert.Equal(-18f, StormSky.ThunderDb(1500f), 3);
        Assert.Equal(3f, StormSky.ThunderDelaySeconds(1029f), 3);
    }

    [Fact]
    public void Thunder_is_a_crack_when_close_and_a_rumble_when_far_and_the_rain_follows_the_storm_and_the_shelter()
    {
        Assert.Equal("weather.thunder.near", StormSky.ThunderSound(150f));
        Assert.Equal("weather.thunder.far", StormSky.ThunderSound(StormSky.NearThunderM));
        Assert.Equal("weather.thunder.far", StormSky.ThunderSound(1500f));
        Assert.Equal(StormSky.RainSilentDb, StormSky.RainDb(0f, 0f, 0f, -14f));
        Assert.Equal(0f, StormSky.RainDb(1f, 0f, 0f, -14f), 3);
        Assert.Equal(-14f, StormSky.RainDb(1f, 1f, 0f, -14f), 3);
        Assert.True(StormSky.RainDb(0.5f, 0f, 0f, -14f) < StormSky.RainDb(1f, 0f, 0f, -14f));
        Assert.Equal(20000f, StormSky.RainCutoffHz(0f), 1);
        Assert.Equal(700f, StormSky.RainCutoffHz(1f), 1);
    }

    [Fact]
    public void Snow_is_a_lighter_overcast_than_a_storm_with_no_flash_and_its_wind_follows_the_snow_and_the_shelter()
    {
        var day = DayCurve.Sample(12.0, 0.1f, DayCurve.MoonPeakEnergy, DayCurve.ExposureNight);
        Assert.Equal(day, SnowSky.Apply(day, 0f));
        var snow = SnowSky.Apply(day, 1f);
        var storm = StormSky.Apply(day, 1f, 0f);
        Assert.Equal(day.SunEnergy * SnowSky.SunFactor, snow.SunEnergy, 4);
        Assert.Equal(day.FogDensity * SnowSky.FogFactor, snow.FogDensity, 6);
        Assert.Equal(0f, snow.StarVisibility);
        Assert.True(snow.SunEnergy > storm.SunEnergy && snow.AmbientEnergy > storm.AmbientEnergy && snow.FogDensity < storm.FogDensity); // lighter than the storm
        Assert.True(snow.SkyTop.X > storm.SkyTop.X && snow.SkyTop.X < day.SkyTop.X + 1f && snow.SkyTop.Z > storm.SkyTop.Z);
        var half = SnowSky.Apply(day, 0.5f);
        Assert.True(half.SunEnergy < day.SunEnergy && half.SunEnergy > snow.SunEnergy);
        var night = DayCurve.Sample(0.0, 0.1f, DayCurve.MoonPeakEnergy, DayCurve.ExposureNight);
        Assert.True(SnowSky.Apply(night, 1f).SkyTop.X < snow.SkyTop.X); // by night the sky is dark
        Assert.Equal(StormSky.RainSilentDb, SnowSky.WindDb(0f, 0f, 0f, -12f));
        Assert.Equal(0f, SnowSky.WindDb(1f, 0f, 0f, -12f), 3);
        Assert.Equal(-12f, SnowSky.WindDb(1f, 1f, 0f, -12f), 3);
        Assert.Equal(20000f, SnowSky.WindCutoffHz(0f), 1);
        Assert.Equal(SnowSky.ShelterCutoffHz, SnowSky.WindCutoffHz(1f), 1);
        Assert.True(SnowSky.WindCutoffHz(1f) > StormSky.RainCutoffHz(1f)); // wind is muffled less than rain on a roof
    }

    [Fact]
    public void The_shipped_weather_numbers_parse_and_bad_tables_are_refused()
    {
        var c = EnvironmentConfig.Load(Path.Combine(AppContext.BaseDirectory, "data", "environment.json"));
        Assert.Equal(new[] { 20.0, 40.0 }, c.Weather.EveryMinutes);
        Assert.Equal(new[] { WeatherPhase.Storm, WeatherPhase.Snow }, c.Weather.Table.Select(e => e.Phase));
        Assert.Equal(3.0, c.Weather.Storm.Weight);
        Assert.Equal(1.0, c.Weather.Snow.Weight); // snow about three times rarer
        Assert.Equal(new[] { 5.0, 8.0 }, c.Weather.Snow.LastingMinutes);
        Assert.Equal(20f, c.Weather.Storm.FadeSeconds);
        Assert.InRange(c.Weather.Storm.RainAmount, 1, 20000);
        Assert.InRange(c.Weather.Snow.FlakeAmount, 1, 20000);
        Assert.DoesNotContain(SnowSky.WindSound, Sounds()); // silent until a real wind loop is cut (no placeholder)
        const string F = "{\"version\":1,\"weather\":";
        Assert.Throws<Drycastle.ShooterCore.Data.DataFileException>(() => EnvironmentConfig.Parse(F + "{\"every_minutes\":[40,20]}}"));
        Assert.Throws<Drycastle.ShooterCore.Data.DataFileException>(() => EnvironmentConfig.Parse(F + "{\"table\":[]}}"));
        Assert.Throws<Drycastle.ShooterCore.Data.DataFileException>(() => EnvironmentConfig.Parse(F + "{\"table\":[{\"id\":\"hail\"}]}}"));
        Assert.Throws<Drycastle.ShooterCore.Data.DataFileException>(() => EnvironmentConfig.Parse(F + "{\"table\":[{\"id\":\"snow\",\"weight\":0}]}}"));
        Assert.Throws<Drycastle.ShooterCore.Data.DataFileException>(() => EnvironmentConfig.Parse(F + "{\"table\":[{\"id\":\"snow\"},{\"id\":\"snow\"}]}}"));
        Assert.Throws<Drycastle.ShooterCore.Data.DataFileException>(() => EnvironmentConfig.Parse(F + "{\"table\":[{\"id\":\"storm\",\"strike_seconds\":[0,5]}]}}"));
        Assert.Throws<Drycastle.ShooterCore.Data.DataFileException>(() => EnvironmentConfig.Parse(F + "{\"table\":[{\"id\":\"storm\",\"rain_amount\":-1}]}}"));
        Assert.Throws<Drycastle.ShooterCore.Data.DataFileException>(() => EnvironmentConfig.Parse(F + "{\"table\":[{\"id\":\"storm\",\"rain_indoor_db\":6}]}}"));
        Assert.Throws<Drycastle.ShooterCore.Data.DataFileException>(() => EnvironmentConfig.Parse(F + "{\"table\":[{\"id\":\"snow\",\"flake_amount\":99999}]}}"));
        Assert.Throws<Drycastle.ShooterCore.Data.DataFileException>(() => EnvironmentConfig.Parse(F + "{\"table\":[{\"id\":\"snow\",\"lasting_minutes\":[8,5]}]}}"));
        Assert.Equal(WeatherPhase.Snow, EnvironmentConfig.Parse(F + "{\"table\":[{\"id\":\"snow\"}]}}").Weather.Table[0].Phase);
    }

    static IEnumerable<string> Sounds()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "sounds.json")), new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true });
        return doc.RootElement.GetProperty("sounds").EnumerateArray().Where(e => e.TryGetProperty("id", out _)).Select(e => e.GetProperty("id").GetString()!).ToList();
    }
}
