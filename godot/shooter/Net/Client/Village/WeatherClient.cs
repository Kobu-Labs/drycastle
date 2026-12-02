using Godot;
using Drycastle.Shooter.Audio;
using Drycastle.Shooter.Scenery;
using Drycastle.ShooterCore.Net;
using Drycastle.ShooterCore.Scenery;

namespace Drycastle.Shooter.Net.Client.Village;

/// <summary>
/// The weather on the client (Weather, #230, #510, GLOSSARY "Weather"): the server's phase (<see cref="EventKind.WeatherState"/>) sets what the sky fades toward (<see cref="DayNightCycle.SetWeather"/>); a strike
/// (<see cref="EventKind.Lightning"/>) flashes the sky at once (stronger when near) and plays the thunder after distance / 343 s, a close crack and its roll under ~400 m, a low rumble farther, quieter the farther it was.
/// While the sky is dark (<see cref="DayNightCycle.Storm"/>) rain falls round the local camera (one GPU emitter following it, its amount scaled by the storm; none in a bunker or the garage) and the rain loop plays on its own voice:
/// level with the storm, lower and muffled (a low-pass on its own bus) when sheltered. Snow (<see cref="DayNightCycle.Snow"/>) is the same with slow drifting flakes and a wind loop, under a lighter sky.
/// The numbers are <see cref="StormSky"/>'s, <see cref="SnowSky"/>'s and environment.json <c>weather</c>.
/// </summary>
public sealed class WeatherClient
{
    /// <summary>The width and depth of the box the rain and the snow fall in round the camera.</summary>
    const float BoxWidth = 40f;

    readonly ClientContext _ctx;
    readonly WeatherLook _look;
    readonly Layer _rain, _snow;

    public WeatherClient(ClientContext ctx, WeatherLook look)
    {
        _ctx = ctx; _look = look;
        // rain: thin vertical streaks, fast; box 14 m above the camera, falling 26 m
        _rain = new Layer(ctx, "StormRain", "weather.rain", "WeatherRain", new Vector2(0.012f, 0.7f), 14f, 26f, 24f, DropLook, () => new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box, EmissionBoxExtents = new Vector3(BoxWidth / 2f, 0.5f, BoxWidth / 2f),
            Direction = Vector3.Down, Spread = 1.5f, Gravity = Vector3.Zero, InitialVelocityMin = 24f * 0.9f, InitialVelocityMax = 24f * 1.1f,
        });
        // snow: round soft flakes, slow, slanting and spreading as if the wind took them; box 9 m above the camera, falling 17 m
        _snow = new Layer(ctx, "Snowfall", SnowSky.WindSound, "WeatherSnow", new Vector2(0.07f, 0.07f), 9f, 17f, 1.6f, FlakeLook, () => new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box, EmissionBoxExtents = new Vector3(BoxWidth / 2f, 0.5f, BoxWidth / 2f),
            Direction = new Vector3(0.25f, -1f, 0.1f), Spread = 22f, Gravity = Vector3.Zero, InitialVelocityMin = 1.6f * 0.7f, InitialVelocityMax = 1.6f * 1.3f,
        });
    }

    public void OnEvent(EventKind kind, byte[] payload)
    {
        if (kind == EventKind.WeatherState && WeatherCodec.TryDecodeState(payload, out var phase))
            DayNightCycle.Current?.SetWeather(phase);
        else if (kind == EventKind.Lightning && WeatherCodec.TryDecodeStrike(payload, out var strike)) Strike(strike);
    }

    void Strike(LightningStrike strike)
    {
        DayNightCycle.Current?.Flash(StormSky.FlashStrength(strike.DistanceM));
        var db = StormSky.ThunderDb(strike.DistanceM);
        var sound = StormSky.ThunderSound(strike.DistanceM);
        var tree = _ctx.Root.GetTree();
        if (tree == null) return;
        tree.CreateTimer(StormSky.ThunderDelaySeconds(strike.DistanceM)).Timeout += () => Sfx.Play2D(sound, db);
    }

    /// <summary>Every frame: the rain and the snow round the camera and their sound, from how far the sky has turned and where the player is.</summary>
    public void Render()
    {
        var cycle = DayNightCycle.Current;
        var storm = cycle?.Storm ?? 0f;
        var snow = cycle?.Snow ?? 0f;
        var indoor = cycle == null ? 0f : Mathf.Max(cycle.Indoor, cycle.IndoorExtra);
        var shelter = Mathf.Max(indoor, _ctx.Driving ? 0.5f : 0f);
        var rain = _look.Storm;
        var flakes = _look.Snow;
        _rain.Render(storm, indoor, StormSky.RainDb(storm, shelter, rain.RainDb, rain.RainIndoorDb), StormSky.RainCutoffHz(shelter), rain.RainAmount);
        _snow.Render(snow, indoor, SnowSky.WindDb(snow, shelter, flakes.WindDb, flakes.WindIndoorDb), SnowSky.WindCutoffHz(shelter), flakes.FlakeAmount);
    }

    /// <summary>
    /// Draws one rain drop and one flake, a millimetre across, a hand's width in front of the camera for a moment, so their shaders (the motion of the particles and their look) compile on
    /// joining and not when the first storm or snowfall starts (the first storm of a session stalled the game a couple of seconds).
    /// </summary>
    public void WarmUp(Camera3D camera)
    {
        if (!Sfx.Enabled) return;
        if (_look.Storm.RainAmount > 0) _rain.Warm(camera);
        if (_look.Snow.FlakeAmount > 0) _snow.Warm(camera);
    }

    static StandardMaterial3D DropLook() => new()
    {
        Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BillboardMode = BaseMaterial3D.BillboardModeEnum.FixedY, CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        AlbedoColor = new Color(0.85f, 0.9f, 1f, 0.45f), Roughness = 1f,
        EmissionEnabled = true, Emission = new Color(0.5f, 0.55f, 0.65f), EmissionEnergyMultiplier = 0.25f, // still a faint grey streak at night
    };

    /// <summary>A white flake: a soft round dot (a radial gradient), facing the camera, a little glow so it still shows at night.</summary>
    static StandardMaterial3D FlakeLook()
    {
        var dot = new Gradient { Offsets = new[] { 0f, 0.55f, 1f }, Colors = new[] { new Color(1, 1, 1, 1), new Color(1, 1, 1, 0.8f), new Color(1, 1, 1, 0) } };
        return new StandardMaterial3D
        {
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BillboardMode = BaseMaterial3D.BillboardModeEnum.Enabled, CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            AlbedoColor = new Color(0.95f, 0.97f, 1f, 0.9f), Roughness = 1f,
            AlbedoTexture = new GradientTexture2D { Gradient = dot, Width = 32, Height = 32, Fill = GradientTexture2D.FillEnum.Radial, FillFrom = new Vector2(0.5f, 0.5f), FillTo = new Vector2(0.5f, 0f) },
            EmissionEnabled = true, Emission = new Color(0.6f, 0.65f, 0.72f), EmissionEnergyMultiplier = 0.3f,
        };
    }

    /// <summary>
    /// One weather's falling things and its loop: a GPU emitter (a flat box over the camera, drawn in world space so the camera moves through it; none indoors) and a looping sound on its own voice,
    /// lower and muffled (a low-pass on its own bus) when sheltered.
    /// </summary>
    sealed class Layer
    {
        readonly ClientContext _ctx;
        readonly string _name, _sound, _bus;
        readonly Vector2 _size;
        readonly float _boxHeight, _fall, _speed;
        readonly Func<StandardMaterial3D> _look;
        readonly Func<ParticleProcessMaterial> _motion;
        GpuParticles3D? _emitter;
        AudioStreamPlayer? _voice;
        AudioEffectLowPassFilter? _lowPass;
        bool _voiceTried;

        public Layer(ClientContext ctx, string name, string sound, string bus, Vector2 size, float boxHeight, float fall, float speed, Func<StandardMaterial3D> look, Func<ParticleProcessMaterial> motion)
        {
            _ctx = ctx; _name = name; _sound = sound; _bus = bus; _size = size; _boxHeight = boxHeight; _fall = fall; _speed = speed; _look = look; _motion = motion;
        }

        /// <summary><paramref name="level"/> 0..1 how far its weather has come, <paramref name="indoor"/> 0..1, <paramref name="db"/> and <paramref name="cutoffHz"/> of the loop, <paramref name="amount"/> particles at full.</summary>
        public void Render(float level, float indoor, float db, float cutoffHz, int amount)
        {
            if (level < 0.01f && _emitter == null && _voice == null) return;
            UpdateSound(db, cutoffHz);
            UpdateFall(level, indoor, amount);
        }

        void UpdateSound(float db, float cutoffHz)
        {
            if (_voice == null)
            {
                if (db <= StormSky.RainSilentDb || _voiceTried || !Sfx.Enabled) return;
                _voiceTried = true; // an unusable voice (audio off, file missing) is not asked for every frame
                _voice = Sfx.OwnVoice(_sound);
                if (_voice == null) return;
                _voice.Bus = BusName();
            }
            if (_lowPass != null) _lowPass.CutoffHz = cutoffHz;
            if (db <= StormSky.RainSilentDb) { if (_voice.Playing) _voice.Stop(); return; }
            _voice.VolumeDb = Sfx.BaseDb(_sound) + db;
            if (!_voice.Playing) _voice.Play();
        }

        /// <summary>A bus that sends to SFX with a low-pass: the loop heard through a roof. Falls back to SFX when it cannot be made.</summary>
        string BusName()
        {
            var i = AudioServer.GetBusIndex(_bus);
            if (i < 0)
            {
                AudioServer.AddBus();
                i = AudioServer.BusCount - 1;
                AudioServer.SetBusName(i, _bus);
                AudioServer.SetBusSend(i, "SFX");
                AudioServer.AddBusEffect(i, new AudioEffectLowPassFilter { CutoffHz = 20000f, Db = AudioEffectFilter.FilterDB.Filter12Db });
            }
            _lowPass = AudioServer.GetBusEffect(i, 0) as AudioEffectLowPassFilter;
            return _bus;
        }

        void UpdateFall(float level, float indoor, int amount)
        {
            var on = level >= 0.01f && indoor < 0.5f && amount > 0;
            if (_emitter == null)
            {
                if (!on || !Sfx.Enabled) return; // headless runs draw nothing
                _emitter = Make(amount);
                _ctx.Owned.AddChild(_emitter);
            }
            _emitter.Emitting = on;
            if (!on) return;
            _emitter.AmountRatio = Mathf.Clamp(level, 0.02f, 1f);
            if (_ctx.Root.GetViewport().GetCamera3D() is { } cam) _emitter.GlobalPosition = cam.GlobalPosition + new Vector3(0, _boxHeight, 0);
        }

        public void Warm(Camera3D camera)
        {
            var speck = new GpuParticles3D
            {
                Name = _name + "Warm", Amount = 1, Lifetime = 0.2f, LocalCoords = false, Position = new Vector3(0, 0, -0.3f), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                ProcessMaterial = _motion(), DrawPass1 = new QuadMesh { Size = new Vector2(0.002f, 0.002f), Material = _look() },
            };
            camera.AddChild(speck);
            camera.GetTree().CreateTimer(0.5).Timeout += () => { if (GodotObject.IsInstanceValid(speck)) speck.QueueFree(); };
        }

        GpuParticles3D Make(int amount) => new()
        {
            Name = _name, TopLevel = true, Emitting = false, LocalCoords = false, Amount = amount, Lifetime = _fall / _speed, Preprocess = _fall / _speed,
            ProcessMaterial = _motion(), DrawPass1 = new QuadMesh { Size = _size, Material = _look() },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            VisibilityAabb = new Aabb(new Vector3(-BoxWidth, -_fall - 4f, -BoxWidth), new Vector3(BoxWidth * 2f, _fall + 8f, BoxWidth * 2f)),
        };
    }
}
