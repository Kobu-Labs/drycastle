using Godot;
using Drycastle.ShooterCore.Hud;
using Drycastle.ShooterCore.Menu;
using Drycastle.ShooterCore.Minimap;

namespace Drycastle.Shooter.Menu;

/// <summary>
/// All persisted settings in one config file (user://shooter_settings.cfg; sections graphics, audio, controls,
/// gameplay, accessibility, connect, window). <see cref="Current"/> is the live, applied copy; the settings screen edits a
/// <see cref="Clone"/> and calls <see cref="Apply"/> for live preview, <see cref="Save"/> on Apply.
/// </summary>
public sealed class GameSettings
{
    public const string Path = "user://shooter_settings.cfg";
    public const float BaseSensitivity = 0.0025f;
    public static readonly string[] Buses = { "Master", "Music", "SFX", "UI" };

    // graphics
    public bool Fullscreen;
    public bool VSync = true;
    public int Msaa = 2; // index into MsaaNames: 0 off, 1 2x, 2 4x, 3 8x
    /// <summary>Display brightness: exposure multiplier on the day/night lighting (1 = as designed).</summary>
    public float Brightness = 1f;
    /// <summary>The renderer, a <see cref="RendererChoice"/>: 0 Quality (Forward+), 1 Performance (Mobile; #446), 2 Auto (by graphics card, <see cref="AutoRenderer"/>; no saved choice).
    /// The engine reads it only at start (<see cref="WriteRendererOverride"/>).</summary>
    public int Renderer = (int)RendererChoice.Auto;
    // audio (0..1 per bus, same order as Buses)
    public float[] Volume = { 0.8f, 0.7f, 0.8f, 0.8f };
    // gameplay
    public float Sensitivity = 1f;
    public bool InvertY;
    public float Fov = 90;
    public bool ShowCrosshair = true;
    /// <summary>The FPS counter in the HUD's top right corner, toggled by the /fps chat command (#340).</summary>
    public bool ShowFps;
    /// <summary>Minimap side in pixels, opacity and zoom (ticket #143; ranges in <see cref="MinimapSettings"/>).</summary>
    public float MinimapSize = MinimapSettings.DefaultSize, MinimapOpacity = MinimapSettings.DefaultOpacity, MinimapZoom = MinimapSettings.DefaultZoom;
    // accessibility
    public float UiScale = 1f;
    public bool ReduceMotion;
    public bool ColorBlind;
    // controls
    public BindingMap Keys = InputBindings.NewMap();

    public static readonly string[] MsaaNames = { "Off", "2x", "4x", "8x" };
    /// <summary>Godot's rendering methods behind <see cref="Renderer"/>, same order as the Quality / Performance choice.</summary>
    public static readonly string[] RendererMethods = { "forward_plus", "mobile" };
    /// <summary>
    /// The project-settings override the engine loads at start, before it picks the renderer: project.godot names it in
    /// application/config/project_settings_override. Exported game, launcher start and a direct start alike read it; the editor
    /// ignores it; a <c>--rendering-method</c> on the command line (perf/run_route.py) still wins. <see cref="Save"/> writes it.
    /// </summary>
    public const string RendererOverridePath = "user://renderer_override.cfg";
    /// <summary>The user argument a renderer restart adds (<see cref="ResolveAutoRenderer"/>): never a second one.</summary>
    const string RendererRestartedFlag = "--renderer-restarted";
    /// <summary>The MSAA of a new install (no settings file yet): 2x. An existing file keeps its saved value, or the old 4x default when it has none.</summary>
    public const int NewInstallMsaa = 1;

    static GameSettings? _cur;
    public static GameSettings Current => _cur ??= Load();
    /// <summary>Raised after <see cref="Apply"/>: the HUD, the player and the shell re-read the live settings.</summary>
    public static event Action? Changed;

    public GameSettings Clone()
    {
        var c = (GameSettings)MemberwiseClone();
        c.Volume = (float[])Volume.Clone();
        c.Keys = Keys.Clone();
        return c;
    }

    public bool SameAs(GameSettings o) =>
        Fullscreen == o.Fullscreen && VSync == o.VSync && Msaa == o.Msaa && Renderer == o.Renderer && Brightness == o.Brightness && Volume.SequenceEqual(o.Volume)
        && Sensitivity == o.Sensitivity && InvertY == o.InvertY && Fov == o.Fov && ShowCrosshair == o.ShowCrosshair && ShowFps == o.ShowFps
        && MinimapSize == o.MinimapSize && MinimapOpacity == o.MinimapOpacity && MinimapZoom == o.MinimapZoom
        && UiScale == o.UiScale && ReduceMotion == o.ReduceMotion && ColorBlind == o.ColorBlind && Keys.SameAs(o.Keys);

    public static GameSettings Load()
    {
        var s = new GameSettings();
        var cf = new ConfigFile();
        if (cf.Load(Path) == Error.Ok)
        {
            s.Fullscreen = (bool)cf.GetValue("graphics", "fullscreen", false);
            s.VSync = (bool)cf.GetValue("graphics", "vsync", true);
            s.Msaa = Math.Clamp((int)cf.GetValue("graphics", "msaa", 2), 0, MsaaNames.Length - 1);
            s.Brightness = SettingsRanges.ClampBrightness((float)(double)cf.GetValue("graphics", "brightness", 1.0));
            var renderer = cf.GetValue("graphics", "renderer", "auto").AsString();
            s.Renderer = renderer == "auto" ? (int)RendererChoice.Auto : Math.Max(0, Array.IndexOf(RendererMethods, renderer));
            for (var i = 0; i < Buses.Length; i++)
                s.Volume[i] = SettingsRanges.ClampVolume((float)(double)cf.GetValue("audio", Buses[i].ToLowerInvariant(), (double)s.Volume[i]));
            s.Sensitivity = SettingsRanges.ClampSens((float)(double)cf.GetValue("gameplay", "sensitivity", 1.0));
            s.InvertY = (bool)cf.GetValue("gameplay", "invert_y", false);
            s.Fov = SettingsRanges.ClampFov((float)(double)cf.GetValue("gameplay", "fov", 90.0));
            s.ShowCrosshair = (bool)cf.GetValue("gameplay", "crosshair", true);
            s.ShowFps = (bool)cf.GetValue("gameplay", "show_fps", false);
            s.MinimapSize = MinimapSettings.ClampSize((float)(double)cf.GetValue("gameplay", "minimap_size", (double)MinimapSettings.DefaultSize));
            s.MinimapOpacity = MinimapSettings.ClampOpacity((float)(double)cf.GetValue("gameplay", "minimap_opacity", (double)MinimapSettings.DefaultOpacity));
            s.MinimapZoom = MinimapSettings.ClampZoom((float)(double)cf.GetValue("gameplay", "minimap_zoom", (double)MinimapSettings.DefaultZoom));
            s.UiScale = HudLogic.ClampUiScale((float)(double)cf.GetValue("accessibility", "ui_scale", 1.0));
            s.ReduceMotion = (bool)cf.GetValue("accessibility", "reduce_motion", false);
            s.ColorBlind = (bool)cf.GetValue("accessibility", "colour_blind", false);
            s.Keys.LoadAll(s.Keys.Actions.ToDictionary(a => a, a => cf.GetValue("controls", a, "").AsString()));
        }
        else s.Msaa = NewInstallMsaa;
        return s;
    }

    public void Save()
    {
        var cf = new ConfigFile();
        cf.Load(Path); // keep other sections (recent servers, window)
        cf.SetValue("graphics", "fullscreen", Fullscreen);
        cf.SetValue("graphics", "vsync", VSync);
        cf.SetValue("graphics", "msaa", Msaa);
        cf.SetValue("graphics", "brightness", (double)SettingsRanges.ClampBrightness(Brightness));
        cf.SetValue("graphics", "renderer", Renderer == (int)RendererChoice.Auto ? "auto" : RendererMethods[Renderer]);
        for (var i = 0; i < Buses.Length; i++) cf.SetValue("audio", Buses[i].ToLowerInvariant(), (double)Volume[i]);
        cf.SetValue("gameplay", "sensitivity", (double)SettingsRanges.ClampSens(Sensitivity));
        cf.SetValue("gameplay", "invert_y", InvertY);
        cf.SetValue("gameplay", "fov", (double)SettingsRanges.ClampFov(Fov));
        cf.SetValue("gameplay", "crosshair", ShowCrosshair);
        cf.SetValue("gameplay", "show_fps", ShowFps);
        cf.SetValue("gameplay", "minimap_size", (double)MinimapSettings.ClampSize(MinimapSize));
        cf.SetValue("gameplay", "minimap_opacity", (double)MinimapSettings.ClampOpacity(MinimapOpacity));
        cf.SetValue("gameplay", "minimap_zoom", (double)MinimapSettings.ClampZoom(MinimapZoom));
        cf.SetValue("accessibility", "ui_scale", (double)HudLogic.ClampUiScale(UiScale));
        cf.SetValue("accessibility", "reduce_motion", ReduceMotion);
        cf.SetValue("accessibility", "colour_blind", ColorBlind);
        foreach (var a in Keys.Actions) cf.SetValue("controls", a, Keys.Get(a).ToString());
        cf.Save(Path);
        WriteRendererOverride(ResolvedRenderer);
    }

    /// <summary>Writes <see cref="RendererOverridePath"/> for <paramref name="renderer"/>: the choice takes effect at the next start.</summary>
    static void WriteRendererOverride(int renderer)
    {
        using var f = Godot.FileAccess.Open(RendererOverridePath, Godot.FileAccess.ModeFlags.Write);
        if (f == null) { GD.PrintErr($"settings: cannot write {RendererOverridePath}: {Godot.FileAccess.GetOpenError()}"); return; }
        f.StoreString($"; Written by the game's settings (Graphics > Renderer); read by the engine at start.\n[rendering]\n\nrenderer/rendering_method=\"{RendererMethods[renderer]}\"\n");
    }

    /// <summary>The renderer this process runs with: an index into <see cref="RendererMethods"/>, or -1 (headless, Compatibility).</summary>
    public static int RunningRenderer => Array.IndexOf(RendererMethods, RenderingServer.GetCurrentRenderingMethod());

    static int? _autoRenderer;
    /// <summary>What Auto picks on this graphics card: an index into <see cref="RendererMethods"/> (<see cref="RendererAuto"/>).</summary>
    public static int AutoRenderer => _autoRenderer ??= (int)RendererAuto.Pick(RenderingServer.GetVideoAdapterName(), (AdapterKind)(int)RenderingServer.GetVideoAdapterType(), RenderingServer.GetVideoAdapterVendor());

    /// <summary>The renderer this choice runs with: an index into <see cref="RendererMethods"/>, Auto resolved.</summary>
    public int ResolvedRenderer => Renderer == (int)RendererChoice.Auto ? AutoRenderer : Renderer;

    /// <summary>
    /// At start, before the menu or map loads: a saved Auto is resolved for this card and logged. A normal client start (<paramref name="mayChange"/>)
    /// also writes the override for it and, when this process runs the other renderer, restarts once so the pick holds on this launch. A renderer
    /// forced on the command line, a server, a headless or a perf/test run only logs. True: quitting to restart.
    /// </summary>
    public static bool ResolveAutoRenderer(SceneTree tree, bool mayChange)
    {
        if (Current.Renderer != (int)RendererChoice.Auto) return false;
        var pick = AutoRenderer;
        GD.Print($"renderer: auto -> {(pick == (int)RendererChoice.Performance ? "performance" : "quality")} ({RenderingServer.GetVideoAdapterName()}, {((AdapterKind)(int)RenderingServer.GetVideoAdapterType()).ToString().ToLowerInvariant()})");
        var engineArgs = OS.GetCmdlineArgs();
        if (!mayChange || engineArgs.Any(a => a.StartsWith("--rendering-method") || a.StartsWith("--rendering-driver"))) return false;
        WriteRendererOverride(pick);
        var running = RunningRenderer;
        if (running < 0 || running == pick) return false; // Compatibility (no Vulkan): a restart would not change it
        var userArgs = OS.GetCmdlineUserArgs();
        if (userArgs.Contains(RendererRestartedFlag)) { GD.PrintErr($"renderer: still {RendererMethods[running]} after the restart, auto wants {RendererMethods[pick]}"); return false; }
        // engine args (GetCmdlineArgs leaves out the user args), then "--" and the user args with the marker
        OS.SetRestartOnExit(true, engineArgs.Append("--").Concat(userArgs).Append(RendererRestartedFlag).ToArray());
        tree.Quit();
        return true;
    }

    /// <summary>Makes <paramref name="s"/> the live settings and applies every side effect (window, audio buses, input map, theme).</summary>
    public static void Apply(GameSettings s, bool notify = true)
    {
        s.UiScale = HudLogic.ClampUiScale(s.UiScale);
        s.Brightness = SettingsRanges.ClampBrightness(s.Brightness);
        s.Sensitivity = SettingsRanges.ClampSens(s.Sensitivity);
        s.Fov = SettingsRanges.ClampFov(s.Fov);
        s.MinimapSize = MinimapSettings.ClampSize(s.MinimapSize);
        s.MinimapOpacity = MinimapSettings.ClampOpacity(s.MinimapOpacity);
        s.MinimapZoom = MinimapSettings.ClampZoom(s.MinimapZoom);
        _cur = s;
        InputBindings.Apply(s.Keys);
        ShooterTheme.SetColorBlind(s.ColorBlind);
        AudioBuses.Apply(s.Volume);
        if (DisplayServer.GetName() != "headless")
        {
            DisplayServer.WindowSetMode(s.Fullscreen ? DisplayServer.WindowMode.Fullscreen : DisplayServer.WindowMode.Windowed);
            DisplayServer.WindowSetVsyncMode(s.VSync ? DisplayServer.VSyncMode.Enabled : DisplayServer.VSyncMode.Disabled);
            if (Engine.GetMainLoop() is SceneTree t)
            {
                // Mobile draws 3D into a 10-bit buffer that holds 0..2 only: lit lamp lenses (4-16) and lamp-lit ground at night exposure 0.2 would clip
                // and lose their bloom. HDR 2D gives it the same half-float buffer Forward+ always has (#446).
                var hdr = RunningRenderer == 1;
                if (t.Root.UseHdr2D != hdr) t.Root.UseHdr2D = hdr;
                t.Root.Msaa3D = s.Msaa switch { 1 => Viewport.Msaa.Msaa2X, 2 => Viewport.Msaa.Msaa4X, 3 => Viewport.Msaa.Msaa8X, _ => Viewport.Msaa.Disabled };
            }
        }
        if (notify) Changed?.Invoke();
    }

    // ---- window size and recent servers share the file but are not part of the Apply/Revert set ----

    public static void SaveWindowSize()
    {
        if (DisplayServer.GetName() == "headless" || DisplayServer.WindowGetMode() != DisplayServer.WindowMode.Windowed) return;
        var cf = new ConfigFile();
        cf.Load(Path);
        var sz = DisplayServer.WindowGetSize();
        cf.SetValue("window", "width", sz.X); cf.SetValue("window", "height", sz.Y);
        cf.Save(Path);
    }

    public static void RestoreWindowSize()
    {
        if (DisplayServer.GetName() == "headless") return;
        var cf = new ConfigFile();
        if (cf.Load(Path) != Error.Ok || !cf.HasSectionKey("window", "width")) return;
        var sz = new Vector2I((int)cf.GetValue("window", "width"), (int)cf.GetValue("window", "height"));
        if (sz.X >= 640 && sz.Y >= 360 && DisplayServer.WindowGetMode() == DisplayServer.WindowMode.Windowed) DisplayServer.WindowSetSize(sz);
    }

    public static string LoadConnect(string key, string def)
    {
        var cf = new ConfigFile();
        return cf.Load(Path) == Error.Ok ? (string)cf.GetValue("connect", key, def) : def;
    }

    public static void SaveConnect(string key, string value)
    {
        var cf = new ConfigFile();
        cf.Load(Path);
        cf.SetValue("connect", key, value);
        cf.Save(Path);
    }

    /// <summary>Remembered UI state, such as the last-open loadout tab: a per-player convenience in the "ui" section.</summary>
    public static string LoadUi(string key, string def)
    {
        var cf = new ConfigFile();
        return cf.Load(Path) == Error.Ok ? (string)cf.GetValue("ui", key, def) : def;
    }

    public static void SaveUi(string key, string value)
    {
        var cf = new ConfigFile();
        cf.Load(Path);
        cf.SetValue("ui", key, value);
        cf.Save(Path);
    }

    /// <summary>The player token (ADR 0003): a GUID made on first use and kept in the connect section. It is the player's identity.</summary>
    public static string PlayerToken(string profile = "")
    {
        var t = LoadConnect("player_token", "");
        if (!Guid.TryParse(t, out _))
        {
            t = Guid.NewGuid().ToString();
            SaveConnect("player_token", t);
        }
        // The server keeps one live session per token, so a second client on this machine (--profile 2) gets its own
        // stable identity derived from the base token instead of kicking the first.
        if (string.IsNullOrWhiteSpace(profile)) return t;
        return new Guid(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(t + "/" + profile.Trim()))).ToString();
    }
}

/// <summary>The one input map: action ids, defaults and the mapping onto Godot's InputMap (physical keys, so WASD follows position).</summary>
public static class InputBindings
{
    public static readonly (string Action, Binding Default)[] Defaults =
    {
        ("move_forward", Binding.Key((int)Key.W)), ("move_back", Binding.Key((int)Key.S)),
        ("move_left", Binding.Key((int)Key.A)), ("move_right", Binding.Key((int)Key.D)),
        ("jump", Binding.Key((int)Key.Space)), ("sprint", Binding.Key((int)Key.Shift)), ("crouch", Binding.Key((int)Key.Ctrl)), ("prone", Binding.Key((int)Key.Z)),
        ("fire", Binding.MouseButton((int)MouseButton.Left)),
        ("reload", Binding.Key((int)Key.R)), ("interact", Binding.Key((int)Key.E)), ("scoreboard", Binding.Key((int)Key.Tab)),
        ("slot_1", Binding.Key((int)Key.Key1)), ("slot_2", Binding.Key((int)Key.Key2)), ("slot_3", Binding.Key((int)Key.Key3)), ("slot_4", Binding.Key((int)Key.Key4)), ("slot_5", Binding.Key((int)Key.Key5)),
        ("zoom", Binding.MouseButton((int)MouseButton.Right)),
        ("headlights", Binding.Key((int)Key.H)),
        ("vehicle_view", Binding.Key((int)Key.V)),
        ("rozhlas_talk", Binding.Key((int)Key.V)),
        ("killstreak", Binding.Key((int)Key.Q)),
        ("sandbox_panel", Binding.Key((int)Key.F4)),
        ("debug_volumes", Binding.Key((int)Key.F3)), ("debug_volumes_prev", Binding.Key((int)Key.Bracketleft)), ("debug_volumes_next", Binding.Key((int)Key.Bracketright)),
        ("chat", Binding.Key((int)Key.T)),
        ("map", Binding.Key((int)Key.M)),
        ("inventory", Binding.Key((int)Key.F)),
        ("hunters_log", Binding.Key((int)Key.J)),
        ("mineral_log", Binding.Key((int)Key.N)),
        ("binoculars", Binding.Key((int)Key.B)), ("binoculars_mark", Binding.Key((int)Key.Q)),
        ("scud_screen", Binding.Key((int)Key.G)), ("throw_grenade", Binding.MouseButton((int)MouseButton.Middle)), ("scud_confirm", Binding.Key((int)Key.Enter)), ("scud_abort", Binding.Key((int)Key.Backspace)),
    };

    /// <summary>Actions that may hold the same key because they are never active together: the vehicle view acts only in a vehicle, the rozhlas talk key (hold, the set holder) only on foot (<see cref="BindingMap.Shares"/>).</summary>
    public static readonly (string, string)[] Sharing = { ("vehicle_view", "rozhlas_talk"), ("scud_screen", "throw_grenade"), ("killstreak", "binoculars_mark") };

    public static BindingMap NewMap() => new(Defaults, Sharing);

    public static string LabelKey(string action) => "bind." + action;

    /// <summary>Display name of a binding ("W", "Space", "Mouse 1").</summary>
    public static string Name(Binding b)
    {
        if (b.Mouse) return Strings.F("bind.mouse", b.Code);
        var k = DisplayServer.GetName() == "headless" ? (Key)b.Code : DisplayServer.KeyboardGetKeycodeFromPhysical((Key)b.Code);
        if (k == Key.None) k = (Key)b.Code;
        return OS.GetKeycodeString(k);
    }

    public static string Name(string action) => Name(GameSettings.Current.Keys.Get(action));

    public static void Apply(BindingMap map)
    {
        foreach (var a in map.Actions)
        {
            if (!InputMap.HasAction(a)) InputMap.AddAction(a);
            InputMap.ActionEraseEvents(a);
            var b = map.Get(a);
            InputEvent ev = b.Mouse ? new InputEventMouseButton { ButtonIndex = (MouseButton)b.Code } : new InputEventKey { PhysicalKeycode = (Key)b.Code };
            InputMap.ActionAddEvent(a, ev);
        }
    }

    /// <summary>The binding an event would set: key (physical) or mouse button; null for events that cannot be bound (Esc is reserved for Back/Pause).</summary>
    public static Binding? FromEvent(InputEvent e) => e switch
    {
        InputEventKey { Pressed: true, Echo: false } k when k.PhysicalKeycode != Key.Escape && k.PhysicalKeycode != Key.None => Binding.Key((int)k.PhysicalKeycode),
        InputEventMouseButton { Pressed: true } m when m.ButtonIndex is MouseButton.Left or MouseButton.Right or MouseButton.Middle or MouseButton.Xbutton1 or MouseButton.Xbutton2 => Binding.MouseButton((int)m.ButtonIndex),
        _ => null,
    };
}

/// <summary>Audio buses (Master exists; Music, SFX and UI are created when missing) and their volume.</summary>
public static class AudioBuses
{
    public static void Apply(float[] volumes)
    {
        for (var i = 0; i < GameSettings.Buses.Length; i++)
        {
            var idx = AudioServer.GetBusIndex(GameSettings.Buses[i]);
            if (idx < 0)
            {
                AudioServer.AddBus();
                idx = AudioServer.BusCount - 1;
                AudioServer.SetBusName(idx, GameSettings.Buses[i]);
                AudioServer.SetBusSend(idx, "Master");
            }
            AudioServer.SetBusVolumeDb(idx, volumes[i] <= 0.001f ? -80f : Mathf.LinearToDb(volumes[i]));
        }
    }
}
