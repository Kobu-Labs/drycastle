using Godot;
using Drycastle.Shooter.Models;
using Drycastle.Shooter.Audio;
using Drycastle.Shooter.Buildings;
using Drycastle.Shooter.Bunkers;
using Drycastle.Shooter.Characters;
using Drycastle.Shooter.Churches;
using Drycastle.Shooter.Dev;
using Drycastle.Shooter.Glass;
using Drycastle.Shooter.HeadsUp.Streaks;
using Drycastle.Shooter.Intel;
using Drycastle.Shooter.Loudspeaker;
using Drycastle.Shooter.Menu;
using Drycastle.Shooter.Net;
using Drycastle.Shooter.Net.Client;
using Drycastle.Shooter.Net.Server;
using Drycastle.Shooter.Scenery;
using Drycastle.Shooter.Vehicles;
using Drycastle.Shooter.Weapons;
using Drycastle.ShooterCore.Buildings;
using Drycastle.ShooterCore.Data;
using Drycastle.ShooterCore.Fsm;
using Drycastle.ShooterCore.Menu;
using Drycastle.ShooterCore.Progression;
using Drycastle.ShooterCore.Scenery;
using Drycastle.ShooterCore.Vehicles;
using Drycastle.ShooterCore.Wildlife;
using Drycastle.Shooter.Effects;
using WaterSurfaces = Drycastle.MapLoader.Waters.WaterSurfaces;

namespace Drycastle.Shooter;

/// <summary>
/// Shooter entry point. Args after "--":
///   --role server|client      (default client; the server is for --headless)
///   --map DIR                 map folder (else DRYCASTLE_MAP, else ../../out/village/map relative to the project)
///   --connect HOST[:PORT] --name NAME   join a server (default port 27015); --headless-bot [--bot-seconds N] scripts a walk; --bot-chat "3:/event rozhlas;6:/rozhlas feedtest" sends chat lines at those seconds and reports the rozhlas feed it received
///   --port N                  server listen port (default 27015); --quit-after SECONDS ends the server with a verdict
///   --net-sim latency_ms=50,jitter_ms=5,loss=0.03   server and client: delay every outgoing packet, drop that share of the unreliable ones (see NetSim.cs)
///   --loss-test N [--loss-measure S] [--loss-out DIR]   server: loss/latency test round for N bots (use with --match-set min_players=N); --loss-bot walker|shooter on the bots (make shooter-loss-test)
///   --match-set k=v,k=v       server: override match.json values (score_goal, time_limit, respawn_delay, spawn_protection, end_screen_time, min_spawn_distance, min_players, mode=ffa|tdm|ow)
///   --unlock-all              server: dev mode, every weapon, perk, killstreak and level-gated item unlocked (also DRYCASTLE_UNLOCK_ALL=1); nothing is saved (issue #149)
///   --targets N               server: plant N stationary target dummies around the spawn area (0-64; default from match.json, 0; make shooter-server uses 24)
///   --allow-sandbox           server: grant sandbox mode (godmode, unlimited ammo, every killstreak on demand, no XP or score) to clients that ask (#156); dev only, make SANDBOX=1
///   --admin-all               server: every player is an admin (dev servers only; make shooter-server passes it, release servers never do)
///   --admin-token T[,T...]    server: player tokens (the player_token in the client's settings file) whose owners may use chat commands: /bots, /spawn, /time
///   --bots N                  server: N bots (0-64) play while at least one human is in the match (#214); they walk to the nearest player and shoot what they see, earn and grant no XP
///   --nav-cache DIR           server: where the bots' baked navigation tiles are kept (default navcache in the Godot user data folder); baked once per map version
///   --perf-out DIR            server: write per-phase tick timings and counters to DIR/server-ticks.csv (perf investigation, measurement only)
///   --loss-bot streaker       client (perf investigation): with --sandbox, grants and activates the killstreaks of --perf-streaks a,b,c every --perf-streak-period s, and spawns the vehicle indices of --perf-vehicles i,j every 5 periods
///   --perf-lagcomp            server: with --perf-out, log every hitscan shot against present and rewound positions (hit_used is what the server did)
///   --no-lagcomp              server: shots resolve against present player positions, as before lag compensation (ADR 0013); the A/B baseline
///   --cluster-spawns          server: keep one dense cluster of spawn points (dev aid: players and bots meet at once instead of crossing the village)
///   --sandbox                 client: ask the server for sandbox mode (also DRYCASTLE_SANDBOX=1); the server may refuse
///   --dev-ui                  client: show the dev-only UI (the Advanced section of the connect screen); debug builds always show it
///   --debug-cmds              server: honour the client debug kill command; --match-smoke makes the server judge one full round (implies --debug-cmds)
///   --match-bot alice|bob     client: scripted match smoke role (alice kills bob with the debug command, bob fires after each spawn)
///   --blast-smoke             server: flat arena with three cars, judges vehicle damage stages, the blast and the chain reaction; --blast-bot a|b client roles (ticket #103)
///   --car-smoke               server: flat test arena with three cars, judges the vehicle scenario; --car-bot a|b client roles; --car-kind car|motorcycle picks the vehicle type of the smoke (default car); --vehicle-set destroyed_return_time=3 overrides vehicles.json
///   --weapons-smoke           server: flat test arena with a wall (far from the map), honours debug commands, judges the weapons scenario
///   --rpg-smoke           server: same flat arena, judges the rpg scenario
///   --rpg-bot a|b         client: scripted rpg smoke role (a shoots, b is the target)
///   --weapons-bot a|b         client: scripted weapons smoke role (a shoots, b stands still)
///   --menu-shots DIR          render main menu, connect (empty, error), settings tabs, pause, loading and a dialog at 1280x720 and 3840x2160 into DIR as PNGs, then exit (needs a display)
///   --intel-shots DIR         render the intel screen's content (no events, one, under way, a test event, several) at the 3.0 m and 1.6 m screens' texture sizes into DIR as PNGs, then exit (needs a display)
///   --offline                 client: skip the menus and walk the map locally (the old dev view)
///   (client with a display and none of the smoke flags starts at the main menu; --connect host:port --name N joins straight away)
///   --model-shots DIR         render the remote character animations and the first-person weapon viewmodels into DIR as PNGs, then exit (needs a display)
///   --demon-shots DIR         render the demon's head with the mouth shut, half open and wide into DIR as PNGs, then exit (needs a display and the private pack)
///   --companion-shots DIR     render the Companion picker's cells (each Companion's 3D view, the empty cell) at 1280x720 and 3840x2160 into DIR as PNGs, then exit (needs a display)
///   --hud-shots DIR           render the HUD with fake data at 1280x720 and 3840x2160 into DIR as PNGs, then exit (needs a display)
///   --smoke-move              client only: scripted movement check on the map collision (SHOOTER_SMOKE_MOVE_OK, exit 0; else exit 2)
///   --smoke                   load everything, print SHOOTER_SMOKE_OK and exit 0 (exit 2 on failure)
///   --db PATH                 server: SQLite progression database (default ./shooter.db); created and migrated at start (ADR 0003)
///   --time HH:MM              server: start time of day (overrides environment.json start_time)
///   --day-length MIN          server: real minutes for one 24 hour day (overrides environment.json day_length_minutes)
///   --freeze-time             server: hold the clock at its start time (or --time)
///   --nav-spike               server: bot navigation spike (#214): bake a navmesh from the map colliders, report bake time, cache size and path queries, then exit
///                             (make shooter-nav-spike); --nav-out DIR (report.json and cached tiles in DIR/&lt;timestamp&gt;), --nav-cell 0.25, --nav-threads N, --nav-split 1, --nav-pairs 300,
///                             --nav-edge-err 1.0, --nav-detail-dist 6, --nav-detail-err 1, --nav-snap 0, --nav-edge-connections 1, --nav-max-polys 0, --nav-skip-trunks
/// No gameplay yet: this only boots the role on the loaded map.
/// </summary>
public partial class Shooter : Node3D
{
    readonly Drycastle.MapLoader.MapLoader _map = new();
    /// <summary>Vehicle models of the paid packs (the harvester, #331) come from the map's asset library.</summary>
    void HookPackModels() => CarFx.PackLoader = id => _map.InstantiateAsset(id);
    /// <summary>The map's water (water.json), parsed when the map loads; Water.Empty on a dry map.</summary>
    Drycastle.ShooterCore.Waters.Water _water = Drycastle.ShooterCore.Waters.Water.Empty;
    Drycastle.ShooterServer.Persistence.IProgressionStore? _progression;
    bool _smoke;
    bool _smokeMove;
    /// <summary>Where the application is (see <see cref="AppFlow"/>); every change goes through <see cref="EnterPhase"/>.</summary>
    readonly StateMachine<AppPhase> _phase = new(AppFlow.Spec);
    readonly Random _rng = new();
    GameData _data = null!;
    int _frames;

    void EnterPhase(AppPhase next) => _phase.Enter(next);

    /// <summary>Startup failed: quit with 2 and make sure a smoke run cannot still print its OK line.</summary>
    void FailStartup(Exception e)
    {
        GD.PrintErr($"startup failed: {e.Message}");
        GetTree().Quit(2);
        EnterPhase(AppPhase.Failed);
    }

    // Client frame cap: VSync already limits to the refresh rate; this stops VSync-off from pegging the GPU, and idles in the background.
    const int FocusedFps = 120, UnfocusedFps = 20;
    bool _capFps;

    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest && _shell != null) { App.Quit(this); return; } // window close = menu Quit (#508)
        if (what == NotificationApplicationFocusOut) _focused = false;
        else if (what == NotificationApplicationFocusIn) _focused = true;
        if (!_capFps) return;
        if (what == NotificationApplicationFocusOut) Engine.MaxFps = UnfocusedFps;
        else if (what == NotificationApplicationFocusIn) Engine.MaxFps = FocusedFps;
    }

    public override void _Ready()
    {
        // an undeclared state-machine transition is taken anyway (a rare bad edge must not end a match) but is logged, so the spec in docs/state-machines.md can be corrected
        StateMachineDiagnostics.Report = msg => GD.PrintErr("state machine: " + msg);
        HookPackModels();
        var cfg = Config.Parse(OS.GetCmdlineUserArgs());
        var role = cfg.Str("role", "client");
        _smoke = cfg.Flag("smoke");
        _smokeMove = cfg.Flag("smoke-move");
        _cfg = cfg;
        DevUi.Enabled = OS.IsDebugBuild() || cfg.Flag("dev-ui");
        var menus = role == "client" && !_smoke && !_smokeMove && !cfg.Flag("move-parity") && !cfg.Flag("offline") && !cfg.Flag("headless-bot") && DisplayServer.GetName() != "headless";
        // Auto renderer (#446) before anything loads: a normal start may restart once into it; perf and shot runs pick their own, so they only log it
        if (GameSettings.ResolveAutoRenderer(GetTree(), menus && !OS.GetCmdlineUserArgs().Any(a => a.StartsWith("--perf-") || a.EndsWith("-shots")))) return;
        GameSettings.Apply(GameSettings.Current, false);
        if (cfg.Str("model-shots") != "") { _ = ModelShots.Run(this, cfg.Str("model-shots")); return; }
        if (cfg.Str("hud-shots") != "") { _ = HudShots.Run(this, cfg.Str("hud-shots")); return; }
        if (cfg.Str("menu-shots") != "") { _ = MenuShots.Run(this, cfg.Str("menu-shots")); return; }
        if (cfg.Str("demon-shots") != "") { _ = DemonShots.Run(this, cfg.Str("demon-shots")); return; }
        if (cfg.Str("companion-shots") != "") { _ = CompanionShots.Run(this, LoadData(), cfg.Str("companion-shots")); return; }
        if (cfg.Str("intel-shots") != "") { _ = IntelShots.Run(this, cfg.Str("intel-shots")); return; }
        if (role == "client")
        {
            if (!_smoke && !_smokeMove && !cfg.Flag("perf-play") && DisplayServer.GetName() != "headless") { _capFps = true; Engine.MaxFps = FocusedFps; }
            try { GD.Print($"sounds: {Sfx.Init(this).SoundCount} events, table and files ok"); }
            catch (Exception e)
            {
                FailStartup(e);
                return;
            }
        }
        if (menus)
        {
            GameSettings.RestoreWindowSize();
            EnterPhase(AppPhase.Menu);
            StartMenus(cfg);
            return;
        }
        EnterPhase(AppPhase.Direct);
        try
        {
            if (role is not ("server" or "client")) throw new InvalidOperationException($"unknown role {role} (server|client)");
            var data = _data = LoadData();
            GD.Print($"data: {data.Weapons.Weapons.Count} weapons, score goal {data.Match.ScoreGoal}, {data.Vehicles.Vehicles.Count} vehicle types");
            LoadMap(cfg);
            CompactAfterLoad();
            if (role == "server" && cfg.Flag("nav-spike")) { BuildNavSpike(cfg); return; }
            if (role == "server" && cfg.Flag("perf-micro")) { BuildPerfMicro(cfg); return; } // perf investigation: micro-benchmarks on the real map, then quit
            if (role == "server" && !_smoke)
            {
                SetReadyMarker(false);
                BuildServer(cfg);
                SetReadyMarker(true);
            }
            if (role == "client" && cfg.Str("connect") != "") BuildNetClient(cfg);
            else if (role == "client") BuildClientView();
            if (role == "client" && _smokeMove) _smoke = false;
            GD.Print($"SHOOTER_READY role={role}");
        }
        catch (Exception e)
        {
            FailStartup(e);
        }
    }

    /// <summary>Server shutdown: closes the progression store, which writes out the queued saves before it returns.</summary>
    public override void _ExitTree()
    {
        _map.StopPrefetch(3000); // quitting from the menu while the map still loads: the map's worker threads end before the engine shuts down
        _progression?.Dispose();
        _progression = null;
    }

    /// <summary>Written once the dedicated server is listening; the container healthcheck in deploy/docker-compose.yml tests for it (#177).</summary>
    const string ReadyMarker = "/tmp/drycastle-ready";

    static void SetReadyMarker(bool ready)
    {
        try
        {
            if (ready) File.WriteAllText(ReadyMarker, "ready\n");
            else if (File.Exists(ReadyMarker)) File.Delete(ReadyMarker);
        }
        catch (IOException e) { GD.PrintErr($"ready marker: {e.Message}"); }
        catch (UnauthorizedAccessException e) { GD.PrintErr($"ready marker: {e.Message}"); }
    }

    public override void _Process(double delta)
    {
        // let a few frames run so physics and the scene tree settle before a smoke exit
        if (_smoke && !_phase.Is(AppPhase.Failed) && ++_frames >= 3)
        {
            GD.Print("SHOOTER_SMOKE_OK");
            GetTree().Quit(0);
        }
    }

    // ---- menu flow: Boot -> Main menu -> Play/connect -> Loading -> Game <-> Pause ----

    Config _cfg = null!;
    UiShell _shell = null!;
    NetClient? _client;
    bool _mapLoaded, _worldLit;

    void StartMenus(Config cfg)
    {
        _shell = new UiShell
        {
            PauseFactory = () => new PauseScreen(() => { }, () => LeaveMatch(null), () => _shell.Push(NewLoadouts()), () => _client?.Loadouts.Profile is { } p && DevUnlocks.IsMarked(p.Unlocks),
                _client is { TeamAdmin.CanManage: true } tc ? () => _shell.Push(new TeamsScreen(tc)) : null, () => _client?.Redeploy(null), () => _client is { Dead: false }, () => _client?.Screens.OpenHuntersLog(),
                _client is { Squads.CanUse: true } sc ? () => _shell.Push(new SquadsScreen(sc)) : null, () => _client?.Screens.OpenMineralLog()),
            WantsFreeMouse = () => _client is { Screens.WantsFreeMouse: true }, // MouseOwners: the respawn screen, the chat box, the Equipment screen, the tactical map (click to set the waypoint) and the corpse chooser's item list release the mouse (buttons to click, keys to type, cells to drag or click)
            BackHandler = () => (_client?.Chat.Close() ?? false) || (_client?.Screens.CloseEquipment() ?? false) || (_client?.Screens.CloseHuntersLog() ?? false) || (_client?.Screens.CloseMineralLog() ?? false) || (_client?.Screens.CloseTacticalMap() ?? false), // Esc closes the chat box, then the Equipment screen, the Hunter's Log (another player's log first goes up to My Log), then the tactical map, before it opens Pause
        };
        AddChild(_shell);
        GetTree().AutoAcceptQuit = false; // window close goes through App.Quit (_Notification)
        GD.Print("SHOOTER_MENU role=client");
        if (global::Drycastle.MapLoader.Core.LoadTimers.Enabled) AddChild(new LoadFrameProbe()); // the join-time frame log
        _ = MapLoad(); // the map loads behind the menu
        if (global::Drycastle.MapLoader.Core.LoadTimers.Enabled) // the join-time report: what the frames of the load cost the renderer
        {
            long drawStart = 0;
            RenderingServer.FramePreDraw += () => drawStart = global::Drycastle.MapLoader.Core.LoadTimers.Start();
            RenderingServer.FramePostDraw += () => { if (drawStart != 0 && (_phase.Is(AppPhase.Loading) || !_mapLoaded)) global::Drycastle.MapLoader.Core.LoadTimers.Lap("frames.draw", drawStart); };
        }
        var target = cfg.Str("connect");
        if (target == "") { ShowMain(); return; }
        var (host, p) = ConnectForm.Split(target);
        _ = BeginGame(host, int.TryParse(p, out var port) ? port : ConnectForm.DefaultPort, cfg.Str("name", "player"));
    }

    void ShowMain()
    {
        Sfx.MenuMusic(true);
        // Loadouts and camouflage live on the server, so they are not offered before joining: they are in the pause menu and on the respawn screen.
        _shell.Reset(new MainMenu(() => _shell.Push(new ConnectScreen((h, p, n) => _ = BeginGame(h, p, n))), () => _shell.Push(new SettingsScreen(false))));
    }

    /// <summary>The loadout editor, from pause or the respawn screen.</summary>
    LoadoutScreen NewLoadouts() => new(() => _client, () => _data ??= LoadData()) { CustomizeFactory = slot => NewCustomization(slot) };

    /// <summary>The camouflage customiser for one loadout slot (-1: the active one), from the main menu or the loadout editor (#141).</summary>
    CustomizationScreen NewCustomization(int slot) => new(() => _client, () => _data ??= LoadData(), slot);

    ulong _lastStepFrameMs;

    /// <summary>
    /// Sets the bar, and lets one frame draw when the work since the last drawn frame has used up the slice (<see cref="SliceMs"/>).
    /// Two frames after every 12 ms of work made the frames half of a join (614 waits, 67 s of 131 s on a loaded machine).
    /// </summary>
    async Task Step(LoadingScreen ld, string key, float f)
    {
        ld.Set(key, f);
        if (Time.GetTicksMsec() - _lastStepFrameMs < SliceMs) return;
        var tw = global::Drycastle.MapLoader.Core.LoadTimers.Start();
        await NextFrame();
        global::Drycastle.MapLoader.Core.LoadTimers.Lap($"frames.wait {key}", tw);
        _lastStepFrameMs = Time.GetTicksMsec();
    }

    async Task NextFrame() => await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

    /// <summary>
    /// The map load, started when the menu opens: the map is the same whichever server the player picks (the hello carries its build hash),
    /// so most of it is in before they join. The chunk files and the large JSON files are read on worker threads (MapLoader.Prefetch); this
    /// puts the results together on the main thread in slices, a frame drawn between them, so the menu keeps its frame rate. BeginGame waits for it.
    /// </summary>
    Task? _mapLoad;
    float _mapFraction;
    /// <summary>The loading screen that shows the map load's progress while a join waits for it; null in the menu.</summary>
    LoadingScreen? _mapScreen;
    bool _focused = true;
    ulong _maxStepMs;
    float _maxStepAt;

    /// <summary>Main-thread time the map load takes per frame: little under the menu (it must stay smooth), more under the loading screen, much more when the window is in the background.</summary>
    ulong SliceMs => !_focused ? UnfocusedSliceMs : _mapScreen != null || _phase.Is(AppPhase.Loading) ? LoadingSliceMs : MenuSliceMs;
    const ulong MenuSliceMs = 10, LoadingSliceMs = 50, UnfocusedSliceMs = 100;

    Task MapLoad() => _mapLoad ??= LoadMapInSlices();

    /// <summary>The join-time report (DRYCASTLE_LOAD_TIMES=1): every load timer, the longest main-thread step of the map load, the garbage collector's share.</summary>
    void PrintLoadTimes()
    {
        var proc = System.Diagnostics.Process.GetCurrentProcess();
        GD.Print(global::Drycastle.MapLoader.Core.LoadTimers.Report());
        GD.Print($"loadtime max_step_ms={_maxStepMs} at={_maxStepAt:F3}");
        GD.Print($"loadtime gc gen0={GC.CollectionCount(0)} gen1={GC.CollectionCount(1)} gen2={GC.CollectionCount(2)} pause_ms={GC.GetTotalPauseDuration().TotalMilliseconds:F0} heap_mb={GC.GetTotalMemory(false) / 1e6:F0} cpu_s={proc.TotalProcessorTime.TotalSeconds:F1} wall_s={(DateTime.Now - proc.StartTime).TotalSeconds:F1}");
    }


    /// <summary>The data files being parsed on a worker for the map load (null on the direct path, which loads them first).</summary>
    Task<GameData>? _dataAhead;
    bool _waitingForData;

    /// <summary>Starts parsing the models <see cref="WarmSteps"/> wants on a worker thread, so they are parsed by the time it runs.</summary>
    void PrefetchWarmModels()
    {
        var files = new List<string>();
        foreach (var f in WeaponFx.ModelFiles) if (ModelLib.Find(f) is { } p) files.Add(p);
        if (ModelLib.Find(CharacterView.DefaultModel) is { } body) files.Add(body);
        foreach (var item in _data!.Items.Items) if (item.Model != "" && ModelLib.Find(item.Model) is { } p) files.Add(p);
        var packs = new List<string>();
        foreach (var v in _data.Vehicles.Vehicles)
            foreach (var m in v.Skins.Prepend(v.Model))
            {
                if (m == "") continue;
                if (m.StartsWith("pack:", StringComparison.Ordinal)) packs.Add(m);
                else files.Add(Path.GetFullPath(Path.Combine(GamePaths.Assets(), m)));
            }
        if (ShotFx.Enabled)
        {
            // the wild animals' looks: a joiner gets a WorldSpawn per animal, and each look's model first parsed there took the main thread 20 ms (about 60 files)
            var wild = _data.Wildlife.Species.Select(s => s.Id).Concat(_data.Wildlife.Herds.SelectMany(h => h.Members.Select(m => m.Id))).Concat(_data.Wildlife.Rare.Select(r => r.Id)).ToHashSet();
            foreach (var a in _data.Animals.Animals)
                if (wild.Contains(a.Id))
                    foreach (var m in a.Variants.Select(v => v.Model).Prepend(a.Model))
                        if (ModelLib.Find(m) is { } p) files.Add(p);
        }
        Drycastle.MapLoader.MapLoader.PrefetchGltf(files);
        Drycastle.Shooter.Soccer.FootballerView.Prefetch(_data.HolyMass.Citizens); // the first match spawns twelve bodies at once: their models, clips and atlases are read here, off the main thread
        _map.PrefetchAssetModels(packs); // the vehicles of the private packs, through the map's asset manifest
    }

    async Task LoadMapInSlices()
    {
        try
        {
            var t0 = global::Drycastle.MapLoader.Core.LoadTimers.Start();
            _dataAhead ??= Task.Run(LoadData); // the data files are parsed on a worker while the map loads; the map's last part waits for them
            _map.YieldWhileWaiting = true;
            var slice = Time.GetTicksMsec();
            var stepStart = slice;
            var stepT = System.Diagnostics.Stopwatch.GetTimestamp();
            foreach (var f in LoadMapSteps(_cfg))
            {
                LoadFrameProbe.Step(stepT, "map", f);
                if (_data == null && _dataAhead.IsCompletedSuccessfully) { _data = _dataAhead.Result; PrefetchWarmModels(); }
                var now = Time.GetTicksMsec();
                if (now - stepStart > _maxStepMs) { _maxStepMs = now - stepStart; _maxStepAt = f; }
                _mapFraction = f;
                var waiting = _map.Waiting || _waitingForData;
                if (waiting || now - slice >= SliceMs)
                {
                    _mapScreen?.Set("loading.map", 0.15f + 0.60f * f); // only for a frame that is drawn: setting the label costs more than a small step
                    var tw = global::Drycastle.MapLoader.Core.LoadTimers.Start();
                    await NextFrame();
                    global::Drycastle.MapLoader.Core.LoadTimers.Lap(waiting ? "frames.map_waiting" : "frames.map_slice", tw);
                    slice = Time.GetTicksMsec();
                }
                stepStart = Time.GetTicksMsec();
                stepT = System.Diagnostics.Stopwatch.GetTimestamp();
            }
            LoadFrameProbe.Step(stepT, "map post", 1f); // the work after the last yield: the shooter's props, doors, lamps
            _mapLoaded = true;
            t0 = global::Drycastle.MapLoader.Core.LoadTimers.Lap("map.total_wall", t0);
            await WarmInSlices(); // the models and shaders a match loads on first use (T2-18), still behind the menu
            global::Drycastle.MapLoader.Core.LoadTimers.Lap("warm.total_wall", t0);
            CompactAfterLoad();
            GD.Print($"SHOOTER_MAP_READY ms={Time.GetTicksMsec()}"); // the menu time after which a join waits only for the connection
        }
        catch (Exception e)
        {
            GD.PrintErr($"map load failed: {e}");
            throw;
        }
    }

    /// <summary>
    /// Parses the held-weapon, character and vehicle models and loads the shaders a match would otherwise load on first use
    /// (T2-18). One step each, so the loading screen keeps drawing between them.
    /// </summary>
    List<(string Name, Action Run)> WarmSteps()
    {
        var steps = new List<(string Name, Action Run)>();
        foreach (var f in WeaponFx.ModelFiles) { var file = f; steps.Add((Path.GetFileName(file), () => ModelLib.Warm(file))); }
        steps.Add(("character", () => ModelLib.Warm(CharacterView.DefaultModel)));
        foreach (var item in _data!.Items.Items)
        {
            if (item.Model == "") continue;
            var model = item.Model;
            steps.Add((Path.GetFileName(model), () => ModelLib.Warm(model))); // a worn item (#266) is on screen the moment someone puts it on
        }
        foreach (var v in _data!.Vehicles.Vehicles)
        {
            if (v.Model == "") continue;
            foreach (var m in v.Skins.Prepend(v.Model)) { var model = m; steps.Add(("vehicle " + Path.GetFileName(model), () => CarFx.Warm(model))); } // the model and every skin, one step each
        }
        steps.AddRange(Drycastle.Shooter.Soccer.FootballerView.WarmSteps(_data.HolyMass.Citizens, _data.Soccer.Kits)); // the Soccer event's bodies: built once here, not twelve at once when a match starts
        steps.Add(("glass", new Action(GlassFx.Load)));
        steps.Add(("map picture", new Action(() => { if (ShotFx.Enabled) Maps.MapBase.For(_map)?.Prewarm(Intel.IntelMapTile.TextureSide); }))); // the village sheet of the minimap and the Intel screen: painted on a worker from here (it took the first frame in the match 1.1 s)
        foreach (var sh in new[] { CharacterView.SuitShaderPath, CharacterView.TuftShaderPath, GunshipOverlay.ShaderPath, Drycastle.Shooter.Soccer.SoccerBallView.ShaderPath, DayNightCycle.SkyShaderPath, Drycastle.Shooter.Fences.FenceWorldNode.ShaderPath })
        {
            var path = sh;
            steps.Add((Path.GetFileName(path), () => GD.Load<Shader>(path)));
        }
        steps.Add(("house_destruction", new Action(Buildings.Destruction.HouseWorldNode.LoadShaders))); // the flat one with the snow code spliced in (#514)
        return steps;
    }

    /// <summary>The warm-up steps of <see cref="WarmSteps"/> in slices, as the map load does (it runs them after the map, still under the menu).</summary>
    async Task WarmInSlices()
    {
        var steps = WarmSteps();
        await NextFrame(); // the map's last step has used the slice
        var slice = Time.GetTicksMsec();
        for (var i = 0; i < steps.Count; i++)
        {
            var stepT = System.Diagnostics.Stopwatch.GetTimestamp();
            steps[i].Run();
            LoadFrameProbe.Step(stepT, "warm " + steps[i].Name, (float)i / steps.Count);
            _mapScreen?.Set("loading.world", 0.75f + 0.1f * (i + 1) / steps.Count);
            if (Time.GetTicksMsec() - slice < SliceMs) continue;
            var tw = global::Drycastle.MapLoader.Core.LoadTimers.Start();
            await NextFrame();
            global::Drycastle.MapLoader.Core.LoadTimers.Lap("frames.warm", tw);
            slice = Time.GetTicksMsec();
        }
        // the pooled effects drawn once in a hidden viewport, so their pipelines compile now and not on the first shot and blast (#457)
        var fx = EffectWarm.Begin(this);
        for (var i = 0; fx != null && i < EffectWarm.Frames; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        EffectWarm.Finish(fx);
    }

    async Task BeginGame(string host, int port, string name)
    {
        EnterPhase(AppPhase.Loading);
        var ld = new LoadingScreen($"{host}:{port}");
        _shell.SetGameActive(false);
        _shell.Reset(ld);
        JoinResult result;
        try
        {
            // the map has been loading since the menu opened (MapLoad); the bar shows how far it is
            ld.Set("loading.map", 0.15f + 0.60f * _mapFraction);
            _mapScreen = ld;
            // a frame under the loading screen only moves the spinner: without vsync it does not wait for the display (half the join was frames)
            DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
            try { await MapLoad(); }
            finally { _mapScreen = null; }
            LoadFrameProbe.Mark("connect");
            if (!_worldLit) { AddLightAndSky(); _worldLit = true; }
            await Step(ld, "loading.connect", 0.85f);
            var tConn = global::Drycastle.MapLoader.Core.LoadTimers.Start();
            var done = new TaskCompletionSource<JoinResult>();
            ld.AllowCancel(() => done.TrySetResult(JoinResult.Cancelled));
            var killY = _map.SpawnPoints.Count > 0 ? _map.SpawnPoints.Min(p => p.Position.Y) - 100f : -1000f;
            var client = _client = new NetClient
            {
                World = this, Host = host, Port = port, PlayerName = name, Token = GameSettings.PlayerToken(_cfg.Str("profile")), Report = { PerfPlay = _cfg.Flag("perf-play"), PerfSeconds = PerfSecondsOf(_cfg), PerfRes = _cfg.Str("perf-res", "1920x1080"), PerfCensus = _cfg.Flag("perf-census") }, Sandbox = { Requested = SandboxAsked(_cfg) }, KillY = killY, Water = _water, Weapons = _data.Weapons, BlipConfig = _data.Match, PerkData = _data.Perks, CamoData = _data.Camo, Killstreaks = _data.Killstreaks, GlassData = _data.Glass, AnimalData = _data.Animals, CompanionData = _data.Companions, AnimalShapes = _data.Shapes, WildlifeData = _data.Wildlife, ThievesData = _data.Thieves, ItemData = _data.Items, BigfootData = _data.Bigfoot, HolyMassData = _data.HolyMass, DemonData = _data.Demon, WeatherData = _data.Environment.Weather, Map = _map, Vehicles = _data.Vehicles, Scud = _data.Scud, SoccerKits = _data.Soccer.Kits, SoccerMatchSeconds = _data.Soccer.Match.MatchSeconds, Plantation = _data.Plantation, FxDemo = _cfg.Str("fx-demo"), PoseDemo = _cfg.Flag("pose-demo"), Sim = NetSim.Parse(_cfg.Str("net-sim")),
                OnWelcomed = () => done.TrySetResult(JoinResult.Welcomed),
            };
            client.OnFailed = (why, joined) =>
            {
                if (!joined) done.TrySetResult(JoinResult.Failed(Strings.F("connect.err.join", $"{host}:{port}", why)));
                else if (_client == client) LeaveMatch(Strings.F("connect.err.lost", $"{host}:{port}", why));
            };
            client.MenuOpen = () => _shell.Top != null;
            client.Sandbox.Answered += a => _shell.Toast(a.Reason, a.Granted ? ToastKind.Info : ToastKind.Warn);
            client.Sandbox.Noticed += text => _shell.Toast(text, ToastKind.Warn);
            client.Sandbox.OpenPanel = () => _shell.Push(new SandboxScreen(client, () => _data ??= LoadData()));
            AddChild(client);
            client.Loadouts.OpenEditor = () => _shell.Push(NewLoadouts()); // made in the client's _Ready
            client.Loadouts.LevelUpReceived += lu => _shell.Toast(Strings.F("progress.levelup", lu.Level));
            result = await done.Task;
            LoadFrameProbe.Mark("welcome");
            global::Drycastle.MapLoader.Core.LoadTimers.Lap("connect.to_welcome", tConn);
            if (global::Drycastle.MapLoader.Core.LoadTimers.Enabled) PrintLoadTimes();
        }
        catch (Exception e)
        {
            result = JoinResult.Failed(e.Message);
            GD.PrintErr($"start failed: {e}");
        }
        
        DisplayServer.WindowSetVsyncMode(GameSettings.Current.VSync ? DisplayServer.VSyncMode.Enabled : DisplayServer.VSyncMode.Disabled); // the player's setting again
        if (!_phase.Is(AppPhase.Loading)) return; // the connection dropped while we waited: LeaveMatch already put the menu back
        if (result.Outcome != JoinOutcome.Welcomed)
        {
            DropClient();
            EnterPhase(AppPhase.Menu);
            ShowMain();
            _shell.Push(new ConnectScreen((h, p, n) => _ = BeginGame(h, p, n), result.ErrorForScreen)); // a cancel shows the bare form
            return;
        }
        ld.Set("loading.ready", 1f);
        Sfx.MenuMusic(false);
        EnterPhase(AppPhase.Game);
        _shell.SetGameActive(true);
        _shell.Reset();
        GD.Print("SHOOTER_GAME_STARTED");
    }

    void DropClient()
    {
        if (_client == null) return;
        _client.Teardown();
        _client.QueueFree();
        _client = null;
    }

    /// <summary>Back to the main menu; with a message when the server dropped us (what happened and what to do).</summary>
    void LeaveMatch(string? error)
    {
        var lostEdits = _client is { } c && Enumerable.Range(0, Loadout.SlotCount).Any(c.Loadouts.Autosave.HasUnconfirmed);
        DropClient();
        EnterPhase(AppPhase.Menu);
        _shell.SetGameActive(false);
        ShowMain();
        var text = error == null ? Strings.T("disconnect.done") : error + " " + Strings.T("connect.err.help.lost");
        if (lostEdits) text += " " + Strings.T("disconnect.lost.loadout");
        _shell.Toast(text, error == null ? ToastKind.Info : ToastKind.Error);
    }

    static GameData LoadData()
    {
        static string Read(string f) =>
            Godot.FileAccess.Open($"res://data/{f}", Godot.FileAccess.ModeFlags.Read)?.GetAsText()
            ?? throw new DataFileException($"{f}: cannot open ({Godot.FileAccess.GetOpenError()})");
        var data = GameData.Parse(Read("weapons.json"), Read("match.json"), Read("vehicles.json"), Read("perks.json"), Read("levels.json"), Read("killstreaks.json"), Read("turret.json"), Read("environment.json"), Read("camo.json"), Read("glass.json"), Read("animals.json"), Read("items.json"), Read("holy_mass.json"), Read("holy_mass_demon.json"), Read("bigfoot.json"), Read("pets.json"), Read("wildlife.json"), Read("thieves.json"), Read("scud.json"), Read("plantation.json"), Read("companions.json"), Read("house_destruction.json"), Read("fence_destruction.json"));
        // the hit shapes of the wild species: the free packs' in the data folder, the paid packs' in the private asset folder (both optional)
        if (Godot.FileAccess.FileExists("res://data/animal_shapes.json")) data.Shapes = AnimalShapes.Parse(Read("animal_shapes.json"));
        var privateShapes = System.IO.Path.Combine(GamePaths.PrivateAssets(), "animal-shapes.json");
        if (System.IO.File.Exists(privateShapes)) data.Shapes.Merge(AnimalShapes.Load(privateShapes));
        return data;
    }

    void LoadMap(Config cfg) { foreach (var _ in LoadMapSteps(cfg)) { } }

    /// <summary>
    /// After the map load, still behind the loading screen: most of the managed heap is then dead load garbage (parsed JSON, chunk arrays,
    /// about 0.9 of 1.35 GB), so one blocking compacting collection gives it back now instead of a gen-2 pause in the match.
    /// </summary>
    static void CompactAfterLoad()
    {
        var t = System.Diagnostics.Stopwatch.StartNew();
        var (rss0, managed0, heap0) = (RssBytes(), GC.GetTotalMemory(false), GC.GetGCMemoryInfo().HeapSizeBytes);
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers(); // the finalizers release the Godot objects their wrappers held
        GC.Collect();
        static string Gb(long b) => b < 0 ? "?" : (b / 1e9).ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
        GD.Print($"map load memory: rss {Gb(rss0)} -> {Gb(RssBytes())} GB, managed {Gb(managed0)} -> {Gb(GC.GetTotalMemory(false))} GB, heap {Gb(heap0)} -> {Gb(GC.GetGCMemoryInfo().HeapSizeBytes)} GB, gc {t.ElapsedMilliseconds} ms");
    }

    /// <summary>The resident set of this process from /proc/self/statm (Linux); -1 elsewhere or when it cannot be read.</summary>
    static long RssBytes()
    {
        try { return File.Exists("/proc/self/statm") ? long.Parse(File.ReadAllText("/proc/self/statm").Split(' ')[1]) * System.Environment.SystemPageSize : -1; }
        catch (Exception) { return -1; }
    }

    /// <summary>Worker threads that read the map ahead (half the cores, 2 to 8): the rest keep the menu and the main thread going.</summary>
    static int PrefetchThreads => int.TryParse(System.Environment.GetEnvironmentVariable("DRYCASTLE_PREFETCH_THREADS"), out var n) && n > 0 ? n : Math.Clamp(System.Environment.ProcessorCount / 2, 2, 8);

    /// <summary>Loads the map, yielding the fraction done after each chunk so the loading screen can draw a frame between steps.</summary>
    IEnumerable<float> LoadMapSteps(Config cfg)
    {
        var dir = GamePaths.Map(cfg.Str("map", ""));
        if (!Directory.Exists(dir)) throw new InvalidOperationException($"map folder not found: {dir} (pass --map DIR or set DRYCASTLE_MAP)");
        AddChild(_map.Root);
        _map.CollisionOnly = cfg.Str("role", "client") == "server"; // the server never draws the map
        Drycastle.MapLoader.MapLoader.PerfLambert = cfg.Flag("perf-lambert"); // measurement: Lambert diffuse, no specular on the flat map material and the tree-cut shaders
        if (cfg.Str("perf-tree-range") is { Length: > 0 } treeRange) System.Environment.SetEnvironmentVariable("DRYCASTLE_PACK_NEAR_M", treeRange); // measurement: pack tree near_m, read where pack_trees.json is loaded (MapLoader.PackTrees.cs)
        Drycastle.Shooter.Net.Client.Fauna.AnimalsClient.PerfAnimalsFar = cfg.Flag("perf-animals-far"); // measurement: animals beyond the draw distance are drawn and animated as before
        _map.MergeChunkMeshes = !_map.CollisionOnly && DisplayServer.GetName() != "headless" && !cfg.Flag("perf-nomerge"); // a drawing client draws a chunk as a few meshes per material (#441); the viewer keeps one node per piece
        _map.UseDrawRanges = !_map.CollisionOnly && DisplayServer.GetName() != "headless" && !cfg.Flag("perf-noranges"); // small objects and detail patches fade out with distance (DrawRangeRules); the viewer draws everything
        if (File.Exists(Path.Combine(dir, "garage.json"))) // the village: what the map has on the mechanic garage's ground (#320): two baked trees (not solid) and two spawn candidates (not used: nobody spawns in a sealed shed)
        {
            _map.TreeFilter = (x, y) => MechanicGarageSite.Covers(x, -y, 0.5f);
            _map.SpawnFilter = (x, z) => MechanicGarageSite.Covers(x, z, 1.5f);
        }
        _map.Prefetch(Path.GetFullPath(dir), PrefetchThreads); // the chunk files and the large JSON files are read on worker threads
        var waterFile = Path.Combine(dir, "water.json");
        var water = File.Exists(waterFile) ? Task.Run(() => Drycastle.ShooterCore.Waters.Water.Parse(File.ReadAllText(waterFile))) : null;
        var drawn = !_map.CollisionOnly && DisplayServer.GetName() != "headless";
        var waterParts = water != null && drawn ? water.ContinueWith(t => WaterSurfaces.Prepare(t.Result), TaskContinuationOptions.OnlyOnRanToCompletion) : null; // meshes and depth textures on a worker
        foreach (var f in _map.LoadSteps(Path.GetFullPath(dir))) yield return f * 0.95f;
        if (_dataAhead != null) // the async load: the rest needs the data files
        {
            while (!_dataAhead.IsCompleted) { _waitingForData = true; yield return 0.95f; }
            _waitingForData = false;
            if (_data == null) { _data = _dataAhead.GetAwaiter().GetResult(); PrefetchWarmModels(); }
        }
        var tPost = global::Drycastle.MapLoader.Core.LoadTimers.Start();
        if (water != null && !water.IsCompleted) ((IAsyncResult)water).AsyncWaitHandle.WaitOne();
        _water = water?.GetAwaiter().GetResult() ?? Drycastle.ShooterCore.Waters.Water.Empty;
        WaterSurfaces.ReduceMotion = () => GameSettings.Current.ReduceMotion;
        if (waterParts != null && !waterParts.IsCompleted) ((IAsyncResult)waterParts).AsyncWaitHandle.WaitOne();
        WaterSurfaces.Attach(this, _water, waterParts is { IsCompletedSuccessfully: true } ? waterParts.Result : null); // client-side meshes; null on a dry map or headless
        tPost = global::Drycastle.MapLoader.Core.LoadTimers.Lap("post.water", tPost);
        yield return 0.96f; // a frame can be drawn between the parts
        IntelScreen.OpenEntrance(_map); // the hangar's small door, so the intel room can be entered (client and server alike)
        if (ChurchProps.Create(Path.GetFullPath(dir), !_map.CollisionOnly) is { } churchProps) AddChild(churchProps); // pews, altar: Synty models, boxes on the server too
        yield return 0.96f;
        if (!_map.CollisionOnly && ChurchDecor.Create(Path.GetFullPath(dir)) is { } churchDecor) AddChild(churchDecor); // the cross and the interior lights (client only)
        yield return 0.96f;
        if (!_map.CollisionOnly && ChurchPaintings.Create(Path.GetFullPath(dir)) is { } churchPaintings) AddChild(churchPaintings); // the wall paintings, hellish once the demon is in (client only)
        yield return 0.96f;
        if (ChurchDoorNode.Create(Path.GetFullPath(dir), !_map.CollisionOnly) is { } churchDoors) AddChild(churchDoors); // closed doors in the doorway, solid on the server too (ADR 0019)
        yield return 0.96f;
        if (BunkerProps.Create(Path.GetFullPath(dir), !_map.CollisionOnly) is { } bunkerProps) AddChild(bunkerProps); // beds, crates, the command post table: Synty models, boxes on the server too (ADR 0009)
        yield return 0.96f;
        if (UradProps.Create(Path.GetFullPath(dir), !_map.CollisionOnly) is { } uradProps) AddChild(uradProps); // desks, chairs: Synty models, boxes on the server too
        yield return 0.96f;
        if (UradDoorNode.Create(Path.GetFullPath(dir), !_map.CollisionOnly) is { } uradDoor) AddChild(uradDoor); // the Obecny Urad's door: shut unless a rozhlas detour is open, solid on the server too
        yield return 0.96f;
        if (GarageDoorNode.Create(Path.GetFullPath(dir), !_map.CollisionOnly) is { } garageDoors) AddChild(garageDoors); // the bus garage's doors: shut until a player opens them, solid on the server too
        yield return 0.96f;
        if (HouseDoorsNode.Create(Path.GetFullPath(dir), !_map.CollisionOnly) is { } houseDoors) AddChild(houseDoors); // the hollow houses' doors (interiors.json): shut until a player opens them, solid on the server too
        yield return 0.96f;
        tPost = global::Drycastle.MapLoader.Core.LoadTimers.Lap("post.props_doors", tPost);
        if (!_map.CollisionOnly && Buildings.Destruction.HouseWorldNode.Create(_map, _data?.HouseDestruction ?? Drycastle.ShooterCore.Buildings.Destruction.DestructionConfig.Default) is { } houseWorld) AddChild(houseWorld); // destructible hollow houses (house_voxels.bin), client side
        yield return 0.96f;
        if (!_map.CollisionOnly && Drycastle.Shooter.Ice.IceWorldNode.Create(_water, Buildings.Destruction.HouseWorldNode.Current?.GridCount ?? 0, _data?.HouseDestruction ?? Drycastle.ShooterCore.Buildings.Destruction.DestructionConfig.Default, _map.Root) is { } iceWorld) AddChild(iceWorld); // the ice sheet (docs/ice.md): built on a worker, collision only (#512)
        tPost = global::Drycastle.MapLoader.Core.LoadTimers.Lap("post.house_world", tPost);
        if (!_map.CollisionOnly && Drycastle.Shooter.Fences.FenceWorldNode.Create(_map, _data?.FenceDestruction ?? Drycastle.ShooterCore.Fences.FenceDestructionConfig.Default) is { } fenceWorld) AddChild(fenceWorld); // destructible thin fences (fences.json), client side: colliders always, pieces and falling bodies when drawn
        if (MechanicGarage.Create(_map, Path.GetFullPath(dir), !_map.CollisionOnly) is { } mechanicGarage) AddChild(mechanicGarage); // the mechanic's garage (#320): solid on the server too, its plate a glass pane
        yield return 0.96f;
        if (!_map.CollisionOnly) // the bunkers' dark interiors and their lamps (#224)
        {
            var bunkers = Drycastle.ShooterCore.Bunkers.Shelters.FromJsonOrEmpty(_map.BunkersJson, m => GD.PrintErr($"{m}; bunkers are lit like the outdoors"));
            if (bunkers.Rooms.Count > 0) AddChild(new BunkerLights { Shelters = bunkers });
            if (IntelScreen.Create(bunkers, _map) is { } intel) AddChild(intel); // the base's wall screen, on the hangar floor (or in the command post of the fallback bunker)
        }
        tPost = global::Drycastle.MapLoader.Core.LoadTimers.Lap("post.garage_bunkers_intel", tPost);
        yield return 0.96f;
        var s = _map.Stats;
        // Lamps are solid, so the server gets the same pole colliders as the client (map 0.5.0+; none on older maps).
        // The lamps of placed utility poles shine like the street lamps; their pole is the placed object, already solid (client only).
        var poleLamps = _map.ObjectLights();
        if (_map.CollisionOnly) poleLamps.Clear();
        if (_map.Lamps.Count > 0 || poleLamps.Count > 0)
            AddChild(new StreetLamps
            {
                Bases = _map.Lamps.Select(l => l.Position).ToList(),
                PoleHeads = poleLamps.Select(l => (l.Position, l.YawDeg)).ToList(),
                CollisionOnly = _map.CollisionOnly,
                Look = _data.Environment.Lamp,
            });
        yield return 0.96f;
        if (!_map.CollisionOnly && _map.ObjectSignPlates() is { Count: > 0 } signPlates) AddChild(new SignPlates { Map = _map, Plates = signPlates }); // the road signs' plates bend when shot (ADR 0039)
        if (!_map.CollisionOnly && _map.ObjectsOf(_data.Plantation.Reflectors.Asset) is { Count: > 0 } stands) // the plantation's reflector stands: real beams at night
            AddChild(new PlantationReflectors { Stands = stands.Select(o => o.Transform).ToList(), Data = _data.Plantation.Reflectors });
        if (!_map.CollisionOnly) AddChild(new Rozhlas { Speakers = _map.MegaphoneSpeakers() }); // the megaphone poles
        if (!_map.CollisionOnly) AddChild(new RozhlasFeedPlayer { Speakers = _map.MegaphoneSpeakers() }); // the live feed (a hijacker's voice) from the same poles
        global::Drycastle.MapLoader.Core.LoadTimers.Lap("post.lamps_signs_rozhlas", tPost);
        _map.DropLoadOnlyJson(); // trees.json and water.json text: read by the load only (the shooter parses its own water.json above)
        GD.Print($"map {_map.MapVersion}: chunks={s.ChunksLoaded} colliders={s.CollidersBuilt} spawns={_map.SpawnPoints.Count} lamps={_map.Lamps.Count} pole_lamps={poleLamps.Count} load={s.LoadSeconds:F2}s");
    }

    /// <summary>Bot navigation spike (#214): bakes a navmesh from the loaded colliders, reports and quits. See <see cref="NavSpike"/>.</summary>
    void BuildNavSpike(Config cfg)
    {
        static float F(string s, float d) => float.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : d;
        static int I(string s, int d) => int.TryParse(s, out var v) ? v : d;
        var spike = new NavSpike { World = this, Map = _map, MapDir = Path.GetFullPath(GamePaths.Map(cfg.Str("map", ""))) };
        spike.Cell = F(cfg.Str("nav-cell"), spike.Cell);
        spike.Threads = Math.Max(1, I(cfg.Str("nav-threads"), spike.Threads));
        spike.Split = Math.Max(0, I(cfg.Str("nav-split"), spike.Split)); // 0 = one bake of the whole map, the control without tiles
        spike.Pairs = Math.Max(1, I(cfg.Str("nav-pairs"), spike.Pairs));
        spike.EdgeMaxError = F(cfg.Str("nav-edge-err"), spike.EdgeMaxError);
        spike.DetailSampleDistance = F(cfg.Str("nav-detail-dist"), spike.DetailSampleDistance);
        spike.DetailSampleMaxError = F(cfg.Str("nav-detail-err"), spike.DetailSampleMaxError);
        spike.Snap = F(cfg.Str("nav-snap"), spike.Snap);
        spike.MaxPolygons = Math.Max(0, I(cfg.Str("nav-max-polys"), spike.MaxPolygons));
        spike.SkipTrunks = cfg.Flag("nav-skip-trunks");
        spike.EdgeConnections = cfg.Str("nav-edge-connections", "1") != "0";
        if (cfg.Str("nav-out") != "") spike.OutDir = Path.Combine(cfg.Str("nav-out"), DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        AddChild(spike);
    }

    Vector3 RandomSpawn() =>
        _map.SpawnPoints.Count > 0 ? _map.SpawnPoints[_rng.Next(_map.SpawnPoints.Count)].Position : Vector3.Zero;

    void BuildServer(Config cfg)
    {
        // Opened here so a bad path or failed migration stops the server at start, like a bad --match-set.
        // Write failures are logged by the store, never thrown into the match. Disposed in _ExitTree (flushes queued writes).
        // --db is a SQLite file path or a PostgreSQL URL/connection string; DRYCASTLE_DB (else ./shooter.db) when absent, so a password stays out of the command line.
        var envDb = OS.GetEnvironment("DRYCASTLE_DB");
        var dbPath = cfg.Str("db", string.IsNullOrEmpty(envDb) ? "./shooter.db" : envDb);
        _progression = Drycastle.ShooterServer.Persistence.ProgressionStores.Open(dbPath, s => GD.PrintErr(s), _data.Levels.Curve);
        GD.Print($"server: progression db {Drycastle.ShooterServer.Persistence.ProgressionStores.Describe(dbPath)}");
        var killY = _map.SpawnPoints.Count > 0 ? _map.SpawnPoints.Min(p => p.Position.Y) - 100f : -1000f;
        var config = new ServerConfig
        {
            World = this, KillY = killY, Water = _water, Map = _map, Progression = _progression, Perks = _data.Perks, Levels = _data.Levels, Killstreaks = _data.Killstreaks, GlassData = _data.Glass, HouseDestruction = _data.HouseDestruction, FenceDestruction = _data.FenceDestruction, LampData = _data.Environment.Lamp, WeatherData = _data.Environment.Weather, SignPlateData = _data.Environment.SignPlate, CamoData = _data.Camo, Turret = _data.Turret,
            Spawns = _map.SpawnPoints.Select(sp => new System.Numerics.Vector3(sp.Position.X, sp.Position.Y, sp.Position.Z)).ToList(),
            MatchConfig = WithTargets(ApplyOverrides(_data.Match, cfg.Str("match-set")), cfg.Str("targets")),
            Vehicles = ApplyVehicleOverrides(_data.Vehicles, cfg.Str("vehicle-set")), Scud = _data.Scud, Soccer = _data.Soccer, EventSchedule = _data.EventSchedule, Plantation = _data.Plantation,
            CarSmoke = cfg.Flag("car-smoke"), BlastSmoke = cfg.Flag("blast-smoke"), SmokeKind = cfg.Str("car-kind", "car"),
            Weapons = _data.Weapons, Items = _data.Items, HolyMass = _data.HolyMass, Demon = _data.Demon, BigfootData = _data.Bigfoot, AnimalData = _data.Animals, CompanionData = _data.Companions, AnimalShapes = _data.Shapes, PetsData = _data.Pets, WildlifeData = _data.Wildlife, ThievesData = _data.Thieves, WeaponsSmoke = cfg.Flag("weapons-smoke"), RpgSmoke = cfg.Flag("rpg-smoke"),
            MatchSmoke = cfg.Flag("match-smoke"), DebugCommands = cfg.Flag("debug-cmds") || cfg.Flag("match-smoke"),
            Clock = ServerClock(cfg),
            Port = int.TryParse(cfg.Str("port", "27015"), out var port) ? port : 27015,
            QuitAfter = double.TryParse(cfg.Str("quit-after", "0"), out var q) ? q : 0,
            Sim = NetSim.Parse(cfg.Str("net-sim")),
            LossTest = int.TryParse(cfg.Str("loss-test", "0"), out var lt) ? lt : 0,
            LossMeasure = double.TryParse(cfg.Str("loss-measure", "30"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var lm) ? lm : 30,
            LossOut = cfg.Str("loss-out"),
            UnlockAll = DevUnlocks.Enabled(cfg.Flag("unlock-all"), System.Environment.GetEnvironmentVariable(DevUnlocks.EnvVar)),
            AllowSandbox = cfg.Flag("allow-sandbox"),
            AdminAll = cfg.Flag("admin-all"),
            AdminTokens = new HashSet<string>(cfg.Str("admin-token").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.OrdinalIgnoreCase),
            Bots = int.TryParse(cfg.Str("bots", "0"), out var bots) ? Math.Clamp(bots, 0, ServerConfig.MaxBots) : 0,
            ClusterSpawns = cfg.Flag("cluster-spawns"),
            PerfOut = cfg.Str("perf-out"), PerfLagComp = cfg.Flag("perf-lagcomp"), NoLagComp = cfg.Flag("no-lagcomp"),
            MapDir = Path.GetFullPath(GamePaths.Map(cfg.Str("map", ""))),
            NavCacheDir = cfg.Str("nav-cache", Path.Combine(OS.GetUserDataDir(), "navcache")),
        };
        var server = new NetServer { Config = config };
        if (config.AdminAll) GD.Print("server: every player is an admin (--admin-all, dev only)");
        if (config.AdminTokens.Count > 0) GD.Print($"server: {config.AdminTokens.Count} admin token(s) (--admin-token): those players can use chat commands");
        if (config.AllowSandbox) GD.Print("server: sandbox mode allowed (--allow-sandbox, #156)");
        if (config.Bots > 0) GD.Print($"server: {config.Bots} bots join while a player is in the match (--bots, #214)");
        if (config.UnlockAll) GD.Print("server: dev mode, every unlock on (not saved to the database)");
        if (config.Sim != null) GD.Print($"server: net-sim {config.Sim}");
        // The dedicated server idles at the tick rate instead of spinning a core; the test modes release delayed packets at frame rate.
        Engine.MaxFps = config.LossTest > 0 || config.Sim != null ? 200 : 60;
        Engine.MaxPhysicsStepsPerFrame = 2; // a slow tick drops simulation time instead of spiralling
        AddChild(server);
    }

    /// <summary>The server's day/night clock: environment.json, then --time, --day-length and --freeze-time.</summary>
    DayClock ServerClock(Config cfg)
    {
        var time = cfg.Str("time");
        var dayLength = cfg.Str("day-length");
        double? minutes = null;
        if (dayLength != "")
        {
            if (!double.TryParse(dayLength, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var m)) throw new InvalidOperationException($"bad --day-length {dayLength}");
            minutes = m;
        }
        return _data.Environment.ToClock(time == "" ? null : time, minutes, cfg.Flag("freeze-time"));
    }

    static VehiclesFile ApplyVehicleOverrides(VehiclesFile v, string spec)
    {
        foreach (var kv in spec.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = kv.Split('=');
            if (p.Length != 2 || !float.TryParse(p[1], System.Globalization.CultureInfo.InvariantCulture, out var x)) throw new InvalidOperationException($"bad --vehicle-set entry {kv}");
            switch (p[0])
            {
                case "destroyed_return_time": v.DestroyedReturnTime = x; break;
                case "run_over_min_speed": v.RunOverMinSpeed = x; break;
                default: throw new InvalidOperationException($"unknown vehicle key {p[0]}");
            }
        }
        return v;
    }

    /// <summary>--targets N: how many stationary target dummies the server plants (0-64, #148). Absent keeps match.json's value.</summary>
    static MatchConfig WithTargets(MatchConfig m, string spec)
    {
        if (spec == "") return m;
        if (!int.TryParse(spec, out var n) || n < 0 || n > 64) throw new InvalidOperationException($"bad --targets {spec} (0-64)");
        m.Targets = n;
        return m;
    }

    static MatchConfig ApplyOverrides(MatchConfig m, string spec)
    {
        foreach (var kv in spec.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = kv.Split('=');
            if (p.Length == 2 && p[0] == "mode")
            {
                if (p[1] is not ("ffa" or "tdm" or "ow")) throw new InvalidOperationException($"bad --match-set entry {kv} (mode is ffa, tdm or ow)");
                m.Mode = p[1];
                continue;
            }
            if (p.Length != 2 || !float.TryParse(p[1], System.Globalization.CultureInfo.InvariantCulture, out var v)) throw new InvalidOperationException($"bad --match-set entry {kv}");
            switch (p[0])
            {
                case "score_goal": m.ScoreGoal = (int)v; break;
                case "time_limit": m.TimeLimit = v; break;
                case "respawn_delay": m.RespawnDelay = v; break;
                case "spawn_protection": m.SpawnProtection = v; break;
                case "end_screen_time": m.EndScreenTime = v; break;
                case "min_spawn_distance": m.MinSpawnDistance = v; break;
                case "min_players": m.MinPlayers = (int)v; break;
                default: throw new InvalidOperationException($"unknown match key {p[0]}");
            }
        }
        return m;
    }

    /// <summary>Networked client: light/sky, then prediction and interpolation via <see cref="NetClient"/>.</summary>
    /// <summary>--sandbox or DRYCASTLE_SANDBOX=1: the client asks for sandbox mode (#156).</summary>
    static bool SandboxAsked(Config cfg) =>
        cfg.Flag("sandbox") || System.Environment.GetEnvironmentVariable("DRYCASTLE_SANDBOX") is "1" or "true"
        || (DevUi.Enabled && GameSettings.LoadConnect("sandbox", "0") == "1"); // the connect screen's checkbox (dev builds)

    /// <summary>--perf-seconds: how long the scripted player of --perf-play plays (NetClient.Report.cs).</summary>
    static double PerfSecondsOf(Config cfg) => double.TryParse(cfg.Str("perf-seconds", "300"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : 300;

    void BuildNetClient(Config cfg)
    {
        var target = cfg.Str("connect");
        var host = target; var port = 27015;
        var colon = target.LastIndexOf(':');
        if (colon > 0 && int.TryParse(target[(colon + 1)..], out var pp)) { host = target[..colon]; port = pp; }
        var bot = cfg.Flag("headless-bot");
        if (!bot) AddLightAndSky();
        var killY = _map.SpawnPoints.Count > 0 ? _map.SpawnPoints.Min(p => p.Position.Y) - 100f : -1000f;
        _smoke = false;
        AddChild(new NetClient
        {
            World = this, Host = host, Port = port, PlayerName = cfg.Str("name", "player"), Bot = bot, KillY = killY, Sandbox = { Requested = SandboxAsked(cfg) },
            BotSeconds = double.TryParse(cfg.Str("bot-seconds", "6"), out var bs) ? bs : 6, BotChat = cfg.Str("bot-chat"),
            Sim = NetSim.Parse(cfg.Str("net-sim")), LossBot = cfg.Str("loss-bot"), LossOut = cfg.Str("loss-out"), PerfStreaks = cfg.Str("perf-streaks"), PerfOut = cfg.Str("perf-out"), Report = { PerfPlay = cfg.Flag("perf-play"), PerfSeconds = PerfSecondsOf(cfg), PerfRes = cfg.Str("perf-res", "1920x1080"), PerfCensus = cfg.Flag("perf-census") }, PerfStreakPeriod = double.TryParse(cfg.Str("perf-streak-period", "2"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var psp) ? psp : 2, PerfVehicles = cfg.Str("perf-vehicles"),
            LossMeasure = double.TryParse(cfg.Str("loss-measure", "30"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var lm) ? lm : 30,
            FxDemo = cfg.Str("fx-demo"), MatchBot = cfg.Str("match-bot"), CarBot = cfg.Str("car-bot"), CarLoop = cfg.Flag("car-loop"), CarLoopSeconds = double.TryParse(cfg.Str("car-loop-seconds", "120"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var cls) ? cls : 120, RpgBot = cfg.Str("rpg-bot"), BlastBot = cfg.Str("blast-bot"), WeaponsBot = cfg.Str("rpg-bot") != "" ? cfg.Str("rpg-bot") : cfg.Str("blast-bot") != "" ? cfg.Str("blast-bot") : cfg.Str("weapons-bot"), Weapons = _data.Weapons, PerkData = _data.Perks, CamoData = _data.Camo, Vehicles = _data.Vehicles, Scud = _data.Scud, SoccerKits = _data.Soccer.Kits, SoccerMatchSeconds = _data.Soccer.Match.MatchSeconds, Killstreaks = _data.Killstreaks, GlassData = _data.Glass, AnimalData = _data.Animals, CompanionData = _data.Companions, AnimalShapes = _data.Shapes, WildlifeData = _data.Wildlife, ItemData = _data.Items, BigfootData = _data.Bigfoot, HolyMassData = _data.HolyMass, DemonData = _data.Demon, Map = _map,
        });
    }

    /// <summary>Sun, moon, sky and fog for the world (the day/night cycle; the server clock drives it when networked).</summary>
    void AddLightAndSky()
    {
        AddChild(new DayNightCycle { LocalClock = _data.Environment.ToClock(), MinAmbient = _data.Environment.MinAmbient, StormFadeSeconds = _data.Environment.Weather.Storm.FadeSeconds, SnowFadeSeconds = _data.Environment.Weather.Snow.FadeSeconds });
    }

    /// <summary>Client view: light, sky and the first-person player at a random spawn point.</summary>
    void BuildClientView()
    {
        AddLightAndSky();
        var killY = _map.SpawnPoints.Count > 0 ? _map.SpawnPoints.Min(p => p.Position.Y) - 100f : -1000f;
        var player = new Player { Name = "Player", KillY = killY, Water = _water, Ladders = ObjectLadders.WithObjects(Drycastle.ShooterCore.Bunkers.Shelters.FromJsonOrEmpty(_map.BunkersJson, m => GD.PrintErr($"{m}; no ladders")).Ladders, _map), PickSpawn = RandomSpawn, CaptureMouse = !_smokeMove };
        AddChild(player);
        var spawn = RandomSpawn();
        player.Teleport(spawn + Vector3.Up * 0.1f);
        if (_smokeMove) AddChild(new SmokeMove { Player = player, Spawn = spawn });
        if (_cfg.Flag("move-parity")) AddChild(new MoveParity { Player = player, Spawn = spawn, Steps = int.Parse(_cfg.Str("move-parity-steps", "900")), Seed = int.Parse(_cfg.Str("move-parity-seed", "20261113")), Production = _cfg.Flag("move-parity-production") }); // replay parity probe (I-rubber-banding round 2), headless
        if (_cfg.Flag("perf-route")) BuildPerfRoute(_cfg, player); // perf investigation: scripted camera route, frame stats, quit
    }
}

/// <summary>Minimal "--key value" / "--flag" parser for the user args after "--".</summary>
public class Config
{
    readonly Dictionary<string, string> _o = new();

    public static Config Parse(string[] a)
    {
        var c = new Config();
        for (var i = 0; i < a.Length; i++)
        {
            if (!a[i].StartsWith("--")) continue;
            var k = a[i][2..];
            if (i + 1 < a.Length && !a[i + 1].StartsWith("--")) c._o[k] = a[++i];
            else c._o[k] = "true";
        }
        return c;
    }

    public string Str(string k, string d = "") => _o.TryGetValue(k, out var v) ? v : d;
    public bool Flag(string k) => _o.ContainsKey(k);
}
