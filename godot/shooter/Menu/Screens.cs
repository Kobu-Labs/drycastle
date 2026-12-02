using System.Runtime.InteropServices;
using Godot;

namespace Drycastle.Shooter.Menu;

public static class App
{
    /// <summary>Raised by <see cref="Quit"/> just before the process ends: the client says goodbye to the server here.</summary>
    public static event Action? Exiting;

    /// <summary>
    /// The player quits (menu or window close): settings saved, the server told, then the process ends at once.
    /// Godot's own teardown is skipped: it crashed in the renderer cleanup and the core dump froze the window for half a minute (#508).
    /// </summary>
    public static void Quit(Node n)
    {
        GameSettings.SaveWindowSize();
        try { Exiting?.Invoke(); }
        catch (Exception e) { GD.PrintErr($"quit: {e.Message}"); }
        HardExit(0);
    }

    [DllImport("libc", EntryPoint = "_exit")] static extern void PosixExit(int code);
    [DllImport("kernel32")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32")] static extern bool TerminateProcess(IntPtr process, uint code);

    static void HardExit(int code)
    {
        Console.Out.Flush();
        if (OperatingSystem.IsWindows()) TerminateProcess(GetCurrentProcess(), (uint)code);
        else PosixExit(code);
    }
}

/// <summary>Modal dialog: a title, a body, action buttons and a Cancel that is always the last button and what Esc does.</summary>
public partial class DialogScreen : MenuScreen
{
    public record Choice(string Text, Action Run, string? Variation = null);

    readonly string _title, _body;
    readonly Choice[] _choices;
    readonly int _focus;
    readonly string? _cancelText;
    readonly double _auto; readonly Func<double, string>? _bodyFor; readonly Action? _autoRun;
    double _left;
    Label? _bodyLabel;
    int _shown = -1;

    public override bool Overlay => true;

    /// <param name="focus">Index into the choices that gets first focus (cancel is index <c>choices.Length</c>); destructive dialogs focus Cancel.</param>
    public DialogScreen(string title, string body, Choice[] choices, int focus = -1, string? cancelText = "dialog.cancel", Action? onCancel = null,
        double autoSeconds = 0, Func<double, string>? bodyFor = null, Action? autoRun = null) : base("HudScrim")
    {
        _title = title; _body = body; _choices = choices; _cancelText = cancelText; _onCancel = onCancel;
        _focus = focus < 0 ? choices.Length : focus;
        _auto = autoSeconds; _left = autoSeconds; _bodyFor = bodyFor; _autoRun = autoRun;
    }

    readonly Action? _onCancel;
    readonly List<Button> _buttons = new();

    protected override Control Build()
    {
        var card = new PanelContainer { ThemeTypeVariation = "MenuCard", CustomMinimumSize = new Vector2(640, 0) };
        var v = Ui.VBox();
        v.AddChild(Ui.Lbl(_title, "HudBig"));
        _bodyLabel = Ui.Lbl(_bodyFor != null ? _bodyFor(_left) : _body, "HudDim", 580, true);
        v.AddChild(_bodyLabel);
        v.AddChild(Ui.Gap(ShooterTheme.Space));
        var row = Ui.HBox();
        row.AddChild(Ui.Fill());
        foreach (var c in _choices)
        {
            var b = Ui.Btn(c.Text, () => { if (Shell.Pop(this)) c.Run(); }, c.Variation, 160); // already closed (Esc or the timer got there first): run nothing
            _buttons.Add(b); row.AddChild(b);
        }
        if (_cancelText != null)
        {
            var cb = Ui.Btn(Strings.T(_cancelText), Back, null, 160);
            _buttons.Add(cb); row.AddChild(cb);
        }
        v.AddChild(row);
        card.AddChild(v);
        return card;
    }

    protected override Control? FirstFocusTarget() => _buttons.Count == 0 ? null : _buttons[Math.Min(_focus, _buttons.Count - 1)];

    /// <summary>Esc, Cancel, or the auto-timer running out. Runs once: a second close of the same dialog (Esc in the frame the timer fires) finds it gone and does nothing.</summary>
    public override void Back() { if (!Shell.Pop(this)) return; if (_auto > 0) _autoRun?.Invoke(); else _onCancel?.Invoke(); }

    public override void _Process(double delta)
    {
        if (_auto <= 0 || _bodyFor == null) return;
        _left -= delta;
        if (_left <= 0) { Back(); return; }
        var sec = (int)Math.Ceiling(_left);
        if (sec != _shown) { _shown = sec; _bodyLabel!.Text = _bodyFor(_left); }
    }
}

public partial class MainMenu : MenuScreen
{
    readonly Action _play, _settings;
    readonly Action? _loadouts, _customize;
    Button _first = null!;
    public MainMenu(Action play, Action settings, Action? loadouts = null, Action? customize = null) { _play = play; _settings = settings; _loadouts = loadouts; _customize = customize; }

    protected override Control Build()
    {
        var v = Ui.VBox();
        v.CustomMinimumSize = new Vector2(440, 0);
        v.AddChild(Ui.Lbl(Strings.T("app.title"), "HudDisplay"));
        v.AddChild(Ui.Lbl(Strings.T("app.subtitle"), "HudDim"));
        v.AddChild(Ui.Gap(ShooterTheme.Space * 4));
        _first = Ui.Btn(Strings.T("menu.play"), _play, "MenuPrimary");
        v.AddChild(_first);
        if (_loadouts != null) v.AddChild(Ui.Btn(Strings.T("menu.loadouts"), _loadouts));
        if (_customize != null) v.AddChild(Ui.Btn(Strings.T("menu.customize"), _customize));
        v.AddChild(Ui.Btn(Strings.T("menu.settings"), _settings));
        v.AddChild(Ui.Btn(Strings.T("menu.quit"), Back));
        v.AddChild(Ui.Gap(ShooterTheme.Space * 3));
        v.AddChild(Ui.Lbl(Strings.T("menu.hint"), "HudSmall"));
        return v;
    }

    protected override Control? FirstFocusTarget() => _first;

    /// <summary>The root of the flow: Esc asks to quit and never quits unasked.</summary>
    public override void Back() => Shell.Push(new DialogScreen(Strings.T("quit.title"), Strings.T("quit.menu.body"),
        new[] { new DialogScreen.Choice(Strings.T("quit.confirm"), () => App.Quit(this), "MenuDanger") }));
}

public partial class PauseScreen : MenuScreen
{
    readonly Action _resume, _disconnect;
    readonly Action? _loadouts, _teams, _squads;
    readonly Func<bool>? _unlockAll;
    readonly Action? _respawn;
    readonly Func<bool>? _canRespawn;
    readonly Action? _hunters, _minerals;
    Button _first = null!;
    Button? _respawnBtn;
    /// <param name="unlockAll">True while the server runs in dev mode (<c>--unlock-all</c>): the corner indicator shows.</param>
    /// <param name="teams">Opens the Teams screen (#312); null hides the entry (not an admin in team deathmatch).</param>
    /// <param name="squads">Opens the Squads screen (#379); null hides the entry (not a team deathmatch player on a team).</param>
    /// <param name="hunters">Opens the Hunter's Log (#336) once Pause has closed; null hides the entry.</param>
    /// <param name="respawn">The player's own Respawn (#284), asked after a confirm; <paramref name="canRespawn"/> false (the player is already dead) disables the button.</param>
    public PauseScreen(Action resume, Action disconnect, Action? loadouts = null, Func<bool>? unlockAll = null, Action? teams = null, Action? respawn = null, Func<bool>? canRespawn = null, Action? hunters = null, Action? squads = null, Action? minerals = null) : base("HudScrim") { _minerals = minerals; _squads = squads; _hunters = hunters; _resume = resume; _disconnect = disconnect; _loadouts = loadouts; _unlockAll = unlockAll; _teams = teams; _respawn = respawn; _canRespawn = canRespawn; }

    public override void _Ready()
    {
        base._Ready();
        AddChild(DevBadge.Create(_unlockAll?.Invoke() ?? false));
    }

    protected override Control Build()
    {
        var v = Ui.VBox();
        v.CustomMinimumSize = new Vector2(440, 0);
        v.AddChild(Ui.Lbl(Strings.T("pause.title"), "HudDisplay"));
        v.AddChild(Ui.Gap(ShooterTheme.Space * 3));
        _first = Ui.Btn(Strings.T("pause.resume"), Back, "MenuPrimary");
        v.AddChild(_first);
        if (_loadouts != null) v.AddChild(Ui.Btn(Strings.T("pause.loadouts"), _loadouts));
        if (_teams != null) v.AddChild(Ui.Btn(Strings.T("pause.teams"), _teams));
        if (_squads != null) v.AddChild(Ui.Btn(Strings.T("pause.squads"), _squads));
        if (_hunters != null) v.AddChild(Ui.Btn(Strings.T("pause.hunterslog"), () => { if (Shell.Pop(this)) { _resume(); _hunters(); } }));
        if (_minerals != null) v.AddChild(Ui.Btn(Strings.T("pause.minerallog"), () => { if (Shell.Pop(this)) { _resume(); _minerals(); } }));
        if (_respawn != null)
        {
            _respawnBtn = Ui.Btn(Strings.T("pause.respawn"), () => Shell.Push(new DialogScreen(Strings.T("respawn.title"), Strings.T("respawn.body"),
                new[] { new DialogScreen.Choice(Strings.T("respawn.confirm"), () => { _respawn(); Shell.Reset(); }, "MenuDanger") })));
            v.AddChild(_respawnBtn);
            UpdateRespawn();
        }
        v.AddChild(Ui.Btn(Strings.T("menu.settings"), () => Shell.Push(new SettingsScreen(true))));
        v.AddChild(Ui.Btn(Strings.T("pause.disconnect"), () => Shell.Push(new DialogScreen(Strings.T("disconnect.title"), Strings.T("disconnect.body"),
            new[] { new DialogScreen.Choice(Strings.T("pause.disconnect"), _disconnect, "MenuDanger") }))));
        v.AddChild(Ui.Btn(Strings.T("menu.quit"), () => Shell.Push(new DialogScreen(Strings.T("quit.title"), Strings.T("quit.game.body"),
            new[] { new DialogScreen.Choice(Strings.T("quit.confirm"), () => App.Quit(this), "MenuDanger") }))));
        v.AddChild(Ui.Gap(ShooterTheme.Space * 2));
        v.AddChild(Ui.Lbl(Strings.T("pause.hint"), "HudSmall"));
        return v;
    }

    protected override Control? FirstFocusTarget() => _first;
    public override void Back() { if (Shell.Pop(this)) _resume(); }

    public override void _Process(double delta) { base._Process(delta); UpdateRespawn(); }

    /// <summary>Respawn is off while already dead (the game goes on behind the pause menu); the tooltip says why.</summary>
    void UpdateRespawn()
    {
        if (_respawnBtn == null) return;
        var ok = _canRespawn?.Invoke() ?? true;
        if (_respawnBtn.Disabled == !ok) return;
        _respawnBtn.Disabled = !ok;
        _respawnBtn.TooltipText = Strings.T(ok ? "respawn.tip" : "respawn.tip.dead");
    }
}

public partial class LoadingScreen : MenuScreen
{
    readonly string _target;
    Label _stage = null!, _pct = null!;
    ProgressBar _bar = null!;
    Button _cancel = null!;
    Action? _onCancel;
    public LoadingScreen(string target) { _target = target; }

    protected override Control Build()
    {
        var v = Ui.VBox();
        v.CustomMinimumSize = new Vector2(640, 0);
        var head = Ui.HBox();
        head.AddThemeConstantOverride("separation", ShooterTheme.Space * 2);
        head.AddChild(new Spinner(ShooterTheme.Space * 6));
        head.AddChild(Ui.Lbl(Strings.T("loading.title"), "HudDisplay"));
        v.AddChild(head);
        v.AddChild(Ui.Lbl(Strings.F("loading.target", _target), "HudDim"));
        v.AddChild(Ui.Gap(ShooterTheme.Space * 3));
        _bar = new ProgressBar { MinValue = 0, MaxValue = 1, Step = 0.001, ShowPercentage = false, CustomMinimumSize = new Vector2(0, 24), MouseFilter = MouseFilterEnum.Ignore };
        v.AddChild(_bar);
        var row = Ui.HBox();
        _stage = Ui.Lbl("", null);
        _stage.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _pct = Ui.Lbl("0%", "HudDim", 64);
        _pct.HorizontalAlignment = HorizontalAlignment.Right;
        row.AddChild(_stage); row.AddChild(_pct);
        v.AddChild(row);
        _cancel = Ui.Btn(Strings.T("dialog.cancel"), Back, null, 160);
        _cancel.Visible = false;
        v.AddChild(Ui.Gap(ShooterTheme.Space * 2));
        v.AddChild(_cancel);
        return v;
    }

    /// <summary>From the connect wait on: Esc and a visible Cancel button call <paramref name="onCancel"/> (earlier steps block the main thread and cannot be cancelled).</summary>
    public void AllowCancel(Action onCancel)
    {
        _onCancel = onCancel;
        _cancel.Visible = true;
        _cancel.GrabFocus();
    }

    /// <summary>A frame this slow means a loading step blocked the main thread (the spinner stops): the log names the stage so it can be split up.</summary>
    public override void _Process(double delta)
    {
        if (delta > 0.25 && _stage != null) GD.Print($"loading hitch: {delta:F2}s frame during \"{_stage.Text}\"");
    }

    protected override Control? FirstFocusTarget() => null;
    /// <summary>Loading cannot be cancelled while a step blocks the main thread, so Esc is inert until the connect wait (<see cref="AllowCancel"/>).</summary>
    public override void Back() => _onCancel?.Invoke();

    public void Set(string stageKey, float fraction)
    {
        if (_bar == null) return;
        _stage.Text = Strings.T(stageKey);
        _bar.Value = fraction;
        _pct.Text = Strings.F("loading.pct", Mathf.RoundToInt(fraction * 100));
    }
}
