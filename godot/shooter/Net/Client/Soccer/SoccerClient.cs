using Godot;
using Drycastle.Shooter.Audio;
using Drycastle.Shooter.Soccer;
using Drycastle.ShooterCore.Citizens;
using Drycastle.ShooterCore.Data;
using Drycastle.ShooterCore.Events;
using Drycastle.ShooterCore.Net;
using Drycastle.ShooterCore.Soccer;

namespace Drycastle.Shooter.Net.Client.Soccer;

/// <summary>
/// The Soccer event on the client (#509): the Footballers (world entities of <see cref="FootballerRules.TypeId"/>, each a <see cref="FootballerView"/> in its team's kit,
/// the body from holy_mass.json by the look number in the state's owner field) and the ball (<see cref="SoccerBallRules.TypeId"/>, a <see cref="SoccerBallView"/>),
/// the <see cref="Scoreboard"/> beside the pitch (<see cref="EventKind.SoccerState"/>: its score and clock, run on locally between messages) and the sounds
/// (<see cref="EventKind.SoccerFx"/>: kicks, whistles, the cheer of a goal). The server owns the match; the client only draws and sounds it.
/// </summary>
public sealed class SoccerClient
{
    readonly ClientContext _ctx;
    readonly HolyMassFile _data;
    readonly SoccerKits _kits;
    readonly float _matchSeconds;
    /// <summary>Footballers announced and not yet drawn: their bodies are built a few a frame, not all twelve in the frame the match starts.</summary>
    readonly Queue<ushort> _pending = new();
    /// <summary>Microseconds of one frame the bodies may take (one at least is always built).</summary>
    const ulong SpawnBudgetUs = 3000;
    readonly Dictionary<ushort, FootballerView> _footballers = new();
    readonly Dictionary<ushort, SoccerBallView> _balls = new();
    Scoreboard? _board;
    SoccerBoard _last = SoccerBoard.Off;
    double _lastAt;

    /// <summary>Registers the two entity types and follows their entities.</summary>
    public SoccerClient(ClientContext ctx, HolyMassFile data, SoccerKits kits, float matchSeconds)
    {
        _ctx = ctx;
        _data = data;
        _kits = kits;
        _matchSeconds = matchSeconds;
        FootballerRules.Register(WorldEntityRegistry.Shared);
        SoccerBallRules.Register(WorldEntityRegistry.Shared);
        ctx.WorldEntities.Spawned += OnSpawned;
        ctx.WorldEntities.Despawned += OnDespawned;
    }

    /// <summary>The views and the board went with <see cref="ClientContext.Owned"/>: forget them.</summary>
    public void Reset()
    {
        _footballers.Clear();
        _pending.Clear();
        _balls.Clear();
        _board = null;
        _last = SoccerBoard.Off;
    }

    void OnSpawned(WorldReplica.Entity e)
    {
        if (e.Type == FootballerRules.TypeId) _pending.Enqueue(e.Id);
        else if (e.Type == SoccerBallRules.TypeId)
        {
            var ball = new SoccerBallView { Name = $"SoccerBall{e.Id}" };
            _ctx.Owned.AddChild(ball);
            _balls[e.Id] = ball;
        }
    }

    /// <summary>Builds the bodies of the Footballers that spawned, until a frame's budget is used (the first match used to build twelve in one frame).</summary>
    void SpawnPending()
    {
        if (_pending.Count == 0) return;
        var t0 = Time.GetTicksUsec();
        while (_pending.TryDequeue(out var id))
        {
            if (_ctx.WorldEntities.Entities.TryGetValue(id, out var e) && !_footballers.ContainsKey(id)) SpawnFootballer(e);
            if (Time.GetTicksUsec() - t0 >= SpawnBudgetUs) break;
        }
    }

    void SpawnFootballer(WorldReplica.Entity e)
    {
        if (_data.Citizens.Models.Count == 0)
        {
            GD.PrintErr($"client: footballer {e.Id} but holy_mass.json has no models; not drawn (data files differ from the server's?)");
            return;
        }
        var team = FootballerRules.TeamOf(e.State.Hp);
        var keeper = FootballerRules.RoleOf(e.State.Hp) == FootballerRole.Keeper;
        var view = FootballerView.Make(_data.Citizens, e.State.Owner, _kits.Of(team, keeper));
        view.Name = $"Footballer{e.Id}";
        _ctx.Owned.AddChild(view);
        _footballers[e.Id] = view;
    }

    void OnDespawned(ushort id)
    {
        if (_footballers.Remove(id, out var f)) f.QueueFree();
        if (_balls.Remove(id, out var b)) b.QueueFree();
    }

    public void OnEvent(EventKind kind, byte[] payload)
    {
        switch (kind)
        {
            case EventKind.SoccerState when SoccerCodec.DecodeBoard(payload) is { } b: OnBoard(b); break;
            case EventKind.SoccerFx when SoccerCodec.DecodeFx(payload) is { } fx: OnFx(fx); break;
        }
    }

    // ---- the scoreboard ----

    void OnBoard(SoccerBoard b)
    {
        if (!b.Active)
        {
            if (_board != null && GodotObject.IsInstanceValid(_board)) _board.QueueFree();
            _board = null;
            _last = b;
            return;
        }
        var moved = _board == null || !GodotObject.IsInstanceValid(_board) || b.Centre != _last.Centre || b.Yaw != _last.Yaw || b.Width != _last.Width;
        if (moved && DisplayServer.GetName() != "headless")
        {
            if (_board != null && GodotObject.IsInstanceValid(_board)) _board.QueueFree();
            _board = new Scoreboard(b.Pitch, GroundAt, _matchSeconds);
            _ctx.Owned.AddChild(_board);
        }
        _last = b;
        _lastAt = _ctx.Now;
        ShowBoard();
    }

    /// <summary>The seconds left now: the server's clock runs in every phase but full time, so the client runs it on from the message.</summary>
    float ClockLeft() =>
        Mathf.Max(0f, _last.Phase == SoccerPhase.FullTime ? _last.ClockLeft : _last.ClockLeft - (float)(_ctx.Now - _lastAt));

    void ShowBoard()
    {
        if (_board != null && GodotObject.IsInstanceValid(_board)) _board.Show(_last.Home, _last.Away, ClockLeft());
    }

    /// <summary>The terrain's height at a world x, z (NaN where the map has none).</summary>
    float GroundAt(float x, float z) => _ctx.Map?.GroundHeight(x, z) ?? float.NaN;

    // ---- sounds ----

    void OnFx(SoccerFx fx)
    {
        if (!Sfx.Enabled) return;
        var at = new Vector3(fx.At.X, fx.At.Y, fx.At.Z);
        switch (fx.Kind)
        {
            case SoccerFxKind.Kick: Sfx.Play3D("soccer.kick", at); break;
            case SoccerFxKind.Save: case SoccerFxKind.Tackle: Sfx.Play3D("soccer.kick", at, -6f); break; // a catch and a tackle are a quieter thud
            case SoccerFxKind.WhistleKickOff: case SoccerFxKind.WhistleGoal: Sfx.Play3D("soccer.whistle", at); break;
            case SoccerFxKind.WhistleFullTime: Sfx.Play3D("soccer.whistle_long", at); break;
            case SoccerFxKind.Goal: Sfx.Play3D("soccer.cheer", at); break;
        }
    }

    // ---- per frame ----

    /// <summary>Places the Footballers and the ball (interpolated, a little in the past like every remote body), shows what the Footballers do, and keeps the board's clock.</summary>
    public void Render()
    {
        SpawnPending();
        if (_board != null) ShowBoard();
        if (_ctx.LastTick == 0 || _footballers.Count == 0 && _balls.Count == 0) return;
        var rt = _ctx.RenderTick;
        foreach (var (id, view) in _footballers)
        {
            if (!_ctx.WorldEntities.Entities.TryGetValue(id, out var e)) continue;
            if (e.Buf.At(rt) is { } s)
            {
                view.GlobalPosition = new Vector3(s.Pos.X, s.Pos.Y, s.Pos.Z);
                view.Rotation = new Vector3(0, s.Yaw, 0);
            }
            view.Show(FootballerRules.StateOf(e.State.State));
        }
        foreach (var (id, ball) in _balls)
        {
            if (!_ctx.WorldEntities.Entities.TryGetValue(id, out var e)) continue;
            if (e.Buf.At(rt) is { } s) ball.Place(new Vector3(s.Pos.X, s.Pos.Y, s.Pos.Z), (BallPossession)e.State.State == BallPossession.Held);
        }
    }
}
