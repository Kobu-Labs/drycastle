using Godot;
using Drycastle.Shooter.Menu;
using Drycastle.ShooterCore.Diagnostics;
using Drycastle.ShooterCore.Minimap;
using NVector2 = System.Numerics.Vector2;
using Vector2 = Godot.Vector2;

namespace Drycastle.Shooter.Maps;

/// <summary>
/// Top-down minimap (ticket #119, quality and orientation in #150). Two layers, both from the shared <see cref="MapBase"/>:
/// - Terrain and parcel fills: one mipmapped texture per map, sized from the on-screen scale (UI scale times device pixel
///   ratio), rebuilt only when that scale changes by a lot. Sampled with linear filtering, so it is not blocky when zoomed.
/// - Roads: anti-aliased polylines in pixels (crisp at any scale), culled to a window round the player.
/// Both sit in one layer recorded once per scale and window and then only moved and turned; the markers are a second layer over it,
/// redrawn only when something on them moves.
/// Dots: the player arrow (fixed at the centre), vehicles (squares), enemy pings (circles, the UAV streak's layer, expiring
/// on their own), and a north marker "N" on the rim. The view turns to the player's view direction (see
/// <see cref="MinimapView"/>), eased along the shorter arc.
/// Positions are ground (x, z) in metres, the same axes as the game's world (north is -z). The player, vehicles, friends and
/// pings live in the shared <see cref="MapMarkers"/> that the tactical map reads as well.
/// </summary>
public sealed partial class Minimap : Control
{
    /// <summary>Texture side limits in texels. The side follows the on-screen scale inside these bounds.</summary>
    public const int MinTextureSide = 512, MaxTextureSide = 2048;
    /// <summary>How fast the shown yaw eases to the view yaw, per second (about 0.15 s to settle).</summary>
    public const float FollowRate = 14f;
    const float ArrowHalf = 9f;
    readonly List<GunfireBlip> _blipScratch = new();

    /// <summary>Half the view's width in metres (zoom). A smaller value zooms in.</summary>
    public float ZoomMetres { get; set; } = 90f;

    readonly MapMarkers _markers;
    MapBase? _map;
    ImageTexture? _base;
    int _side;               // texture side in texels (0 = not built)
    float _metresPerTexel = 1f;
    float _shownYaw;         // eased towards the markers' view yaw
    // terrain and roads (re-recorded on a new scale, texture or window) and the markers over them (redrawn when they move); the clip and modulate are this control's
    readonly Node2D _mapLayer = new() { Name = "MapLayer" }, _overlay = new() { Name = "Markers" };
    Vector2 _anchor;         // the player's position the map layer was recorded round
    float _layerPx = -1f, _layerSlack, _layerReach; // the recorded scale (-1: not yet), how far the player may move before a new recording, the roads' window
    bool _layerStale = true; // a new map or texture
    Transform2D _layerTransform = Transform2D.Identity;
    /// <summary>Team deathmatch: pings use the enemy colour (orange) and friends are drawn, as green circles.</summary>
    public bool TeamColours { get => _markers.TeamColours; set => _markers.TeamColours = value; }
    static readonly Vector2[] Arrow = { new(0, -ArrowHalf), new(ArrowHalf * 0.8f, ArrowHalf), new(0, ArrowHalf * 0.4f), new(-ArrowHalf * 0.8f, ArrowHalf) };

    /// <summary>The shared map data (null before <see cref="Build"/> or without a map); the tactical map draws from the same base.</summary>
    public MapBase? Base => _map;

    /// <summary>The vehicle tracks both maps draw (the client feeds them from its crop crush).</summary>
    public MapTrails Trails => _markers.Trails;

    /// <param name="markers">The shared markers; the HUD gives the same instance to the tactical map.</param>
    public Minimap(MapMarkers markers)
    {
        _markers = markers;
        MouseFilter = MouseFilterEnum.Ignore;
        ClipContents = true;
        TextureFilter = TextureFilterEnum.LinearWithMipmaps;
        CustomMinimumSize = new Vector2(224, 224);
        AddChild(_mapLayer);
        AddChild(_overlay);
        _mapLayer.Draw += DrawMapLayer;
        _overlay.Draw += DrawOverlay;
    }

    /// <summary>
    /// Takes the shared map base. The terrain texture is built on the first frame, once the on-screen size is known.
    /// Returns false when the map has no parcels or roads (the minimap then shows the player only).
    /// </summary>
    public bool Build(Drycastle.MapLoader.MapLoader? map)
    {
        _base = null;
        _side = 0;
        _layerStale = true;
        _map = MapBase.For(map);
        return _map != null;
    }

    /// <summary>The player's ground position (x, z) and view yaw, in the game's convention. Call every frame.</summary>
    public void SetPlayer(Vector2 groundXZ, float viewYaw)
    {
        if (_markers.SetPlayer(groundXZ, viewYaw)) _shownYaw = viewYaw; // first frame: no sweep from zero
    }

    /// <summary>Vehicle positions (ground x, z) shown as squares. Copied, so the caller may reuse its list.</summary>
    public void SetVehicleDots(IReadOnlyList<Vector2> groundXZ) => _markers.SetVehicles(groundXZ);

    /// <summary>Teammates' positions (ground x, z), drawn in team deathmatch only. Copied, so the caller may reuse its list.</summary>
    public void SetFriendDots(IReadOnlyList<Vector2> groundXZ) => _markers.SetFriends(groundXZ);

    /// <summary>Squad mates (#379): their positions (ground x, z) and names, drawn blue with the name in team deathmatch. Copied.</summary>
    public void SetSquadDots(IReadOnlyList<(Vector2 At, string Name)> mates) => _markers.SetSquad(mates);

    /// <summary>
    /// Shows enemy pings (circles) until <paramref name="expiry"/> on the Time.GetTicksMsec()/1000 clock. A new call replaces
    /// the previous set. This is the UAV streak's layer.
    /// </summary>
    public void SetEnemyPings(IReadOnlyList<Vector2> groundXZ, double expiry) => _markers.SetPings(groundXZ, expiry);

    /// <summary>Gives the map the gunfire blips tracker (see <see cref="GunfireBlips"/>); the tactical map draws the same ones.</summary>
    public void SetBlips(GunfireBlips? blips) => _markers.Blips = blips;

    public void ClearEnemyPings() => _markers.Pings.Clear();

    /// <summary>Screen pixels per metre at the minimap's current size, UI scale and device pixel ratio.</summary>
    float DevicePxPerMetre()
    {
        var localPxPerMetre = Math.Min(Size.X, Size.Y) / 2f / ZoomMetres;
        return localPxPerMetre * Math.Max(0.01f, GetGlobalTransformWithCanvas().Scale.X);
    }

    /// <summary>Takes a new terrain texture from the shared base when the on-screen scale asks for a different resolution (rare: resize, zoom, UI scale); while a worker makes it the old one (or none) shows.</summary>
    void EnsureTexture()
    {
        if (_map == null || Size.X <= 0) return;
        var wanted = MinimapView.TextureSide(_map.SideMetres, DevicePxPerMetre(), MinTextureSide, MaxTextureSide);
        if (!MinimapView.NeedsRebuild(_side, wanted) || _map.TryTexture(wanted, out var built) is not { } tex) return;
        _side = built;
        _metresPerTexel = _map.SideMetres / built;
        _base = tex;
        _layerStale = true;
    }

    public override void _Process(double delta)
    {
        var pt = ClientProf.Begin();
        if (_markers.HasPlayer) _shownYaw = MinimapView.Follow(_shownYaw, _markers.Yaw, (float)delta, FollowRate);
        EnsureTexture();
        // a still view with nothing moving or fading on it draws the same picture: skip the redraw (one more after the last mover is gone)
        var now = Time.GetTicksMsec() / 1000.0;
        var key = (_markers.Player, _shownYaw, ZoomMetres, Size, _markers.HasPlayer, TeamColours, _markers.Waypoint.At, _side);
        var live = IsAnimated(now);
        if (live || _wasAnimated || key != _drawnKey) _overlay.QueueRedraw();
        _wasAnimated = live;
        _drawnKey = key;
        ClientProf.End(ClientProf.S.HudOther, pt);
    }

    (Vector2, float, float, Vector2, bool, bool, NVector2?, int) _drawnKey;
    bool _wasAnimated;

    /// <summary>Whether anything on the map moves, fades or expires by itself (the markers are fed fresh every frame).</summary>
    bool IsAnimated(double now)
    {
        if (_markers.Vehicles.Count > 0 || _markers.Pings.Active(now) || _markers.Trails.Trails.Count > 0 || _markers.Trails.Dots.Count > 0) return true;
        if (TeamColours && (_markers.Friends.Count > 0 || _markers.Squad.Count > 0)) return true;
        if (_markers.Strikes.Live(now).Count > 0) return true;
        if (_markers.Blips is { } blips) { blips.Collect(now, _blipScratch); if (_blipScratch.Count > 0) return true; }
        return false;
    }

    public override void _Draw() => DrawRect(new Rect2(Vector2.Zero, Size), Backdrop); // the layers draw the rest, over it

    /// <summary>
    /// Moves and turns the map layer under the player; records it again only when the scale or the texture changes or the player leaves the window it
    /// was recorded for. Runs in the markers' draw, so both use the same player and yaw.
    /// </summary>
    void PlaceMapLayer(Vector2 centre, float theta, float pxPerMetre)
    {
        var off = _markers.Player - _anchor;
        if (_layerStale || pxPerMetre != _layerPx || ZoomMetres * 0.5f != _layerSlack || Math.Abs(off.X) > _layerSlack || Math.Abs(off.Y) > _layerSlack)
        {
            _layerStale = false;
            _layerPx = pxPerMetre;
            _layerSlack = ZoomMetres * 0.5f;
            _layerReach = ZoomMetres * 1.5f + _layerSlack; // the view's corner is ZoomMetres * sqrt(2) from the player, who may be up to the slack from the anchor
            _anchor = _markers.Player;
            off = Vector2.Zero;
            _mapLayer.QueueRedraw(); // a deferred call made while the deferred redraws run: done in this frame's flush
        }
        var t = new Transform2D(theta, centre) * new Transform2D(0f, -off * pxPerMetre);
        if (t != _layerTransform) _mapLayer.Transform = _layerTransform = t;
        if (!_mapLayer.Visible) _mapLayer.Visible = true;
    }

    /// <summary>The map layer, in pixels round the anchor at the recorded scale (the layer's transform turns and moves it): terrain texture, then the roads.</summary>
    void DrawMapLayer()
    {
        if (_layerPx < 0) return;
        var pt = ClientProf.Begin();
        var pxPerMetre = _layerPx;
        if (_base is { } tex && _side > 0)
        {
            var k = pxPerMetre * _metresPerTexel;
            var anchorTexel = (_anchor - _map!.Origin) / _metresPerTexel;
            var extent = _side * k;
            _mapLayer.DrawTextureRect(tex, new Rect2(-anchorTexel * k, new Vector2(extent, extent)), false);
        }
        DrawRoads(pxPerMetre);
        ClientProf.End(ClientProf.S.MinimapDraw, pt);
    }

    /// <summary>Anti-aliased roads in the layer's pixels round the anchor (no scale on the layer, so the line width and edge stay as drawn). Roads outside the window are skipped; each road reuses its own buffer.</summary>
    void DrawRoads(float pxPerMetre)
    {
        if (_map == null) return;
        var reach = _layerReach;
        var view = new Rect2(_anchor - new Vector2(reach, reach), new Vector2(reach * 2, reach * 2));
        var roads = _map.Roads;
        for (var i = 0; i < roads.Count; i++)
        {
            var road = roads[i];
            if (!road.Bounds.Intersects(view)) continue;
            var ground = road.Ground;
            for (var p = 0; p < ground.Length; p++) road.Screen[p] = (ground[p] - _anchor) * pxPerMetre;
            _mapLayer.DrawPolyline(road.Screen, road.Colour, Math.Max(1f, road.WidthM * pxPerMetre), true);
        }
    }

    /// <summary>Everything over the map layer: tracks, markers, the north marker, the player arrow and the border. Redrawn when any of it moves (see _Process).</summary>
    void DrawOverlay()
    {
        var pt = ClientProf.Begin();
        var c = _overlay;
        var size = Size;
        var half = Math.Min(size.X, size.Y) / 2f;
        var centre = size / 2f;
        var now = Time.GetTicksMsec() / 1000.0;
        if (half > 0 && _markers.HasPlayer)
        {
            var theta = MinimapMath.RotationFor(_shownYaw);
            var pxPerMetre = MinimapMath.PxPerMetre(half, ZoomMetres);
            PlaceMapLayer(centre, theta, pxPerMetre);
            DrawTrails(centre, theta, pxPerMetre, half);
            var inner = half - 6f;
            for (var i = 0; i < _markers.Vehicles.Count; i++)
            {
                var p = centre + Screen(_markers.Vehicles[i], theta, pxPerMetre, inner);
                c.DrawRect(new Rect2(p - new Vector2(4, 4), new Vector2(8, 8)), ShooterTheme.Warn);
            }
            if (TeamColours)
                for (var i = 0; i < _markers.Friends.Count; i++) // teammates: green discs, larger than the enemy pings
                {
                    var p = centre + Screen(_markers.Friends[i], theta, pxPerMetre, inner);
                    c.DrawCircle(p, 7f, ShooterTheme.Outline);
                    c.DrawCircle(p, 5f, ShooterTheme.Good);
                }
            if (TeamColours)
                for (var i = 0; i < _markers.Squad.Count; i++) // squad mates: blue discs in a pale ring, with their names
                {
                    var p = centre + Screen(_markers.Squad[i].At, theta, pxPerMetre, inner);
                    MapGlyphs.Squad(c, p, _markers.Squad[i].Name, 1f);
                }
            var pings = _markers.Pings.Positions(now);
            for (var i = 0; i < pings.Count; i++)
            {
                var p = centre + Screen(pings[i], theta, pxPerMetre, inner);
                c.DrawCircle(p, 6f, ShooterTheme.Outline);
                c.DrawCircle(p, 4f, TeamColours ? ShooterTheme.Enemy : ShooterTheme.Danger);
            }
            if (_markers.Blips is { } blips)
            {
                blips.Collect(now, _blipScratch);
                var still = GameSettings.Current.ReduceMotion;
                foreach (var b in _blipScratch)
                    MapGlyphs.Blip(c, centre + Screen(b.Position, theta, pxPerMetre, inner), b, still, 0.7f);
            }
            var strikes = _markers.Strikes.Live(now);
            for (var i = 0; i < strikes.Count; i++) MapGlyphs.Strike(c, centre + Screen(strikes[i].At, theta, pxPerMetre, inner), strikes[i].RadiusM * pxPerMetre);
            if (_markers.Waypoint.At is { } wp) MapGlyphs.Waypoint(c, centre + Screen(wp, theta, pxPerMetre, inner), 0.8f);
            DrawNorth(centre, theta, half);
        }
        else if (_mapLayer.Visible) _mapLayer.Visible = false; // no player or no room: the backdrop, the arrow and the border only
        if (half > 0)
        {
            c.DrawSetTransform(centre);
            c.DrawColoredPolygon(Arrow, ShooterTheme.Text);
            c.DrawSetTransform(Vector2.Zero);
            c.DrawRect(new Rect2(Vector2.Zero, size), ShooterTheme.Line, false, ShooterTheme.Border);
        }
        ClientProf.End(ClientProf.S.MinimapDraw, pt);
    }

    /// <summary>Vehicle tracks as thin lines over the roads: all casings first, then the fills, culled to the view; nothing is allocated. Points past the square view are drawn as they are (the control clips).</summary>
    void DrawTrails(Vector2 centre, float theta, float pxPerMetre, float half)
    {
        var trails = _markers.Trails;
        if (trails.Trails.Count == 0 && trails.Dots.Count == 0) return;
        var reach = ZoomMetres * 1.5f;
        var lo = new NVector2(_markers.Player.X - reach, _markers.Player.Y - reach);
        var hi = new NVector2(_markers.Player.X + reach, _markers.Player.Y + reach);
        var player = new NVector2(_markers.Player.X, _markers.Player.Y);
        for (var pass = 0; pass < 2; pass++)
        {
            var colour = pass == 0 ? ShooterTheme.Outline : ShooterTheme.MapTrail;
            var width = pass == 0 ? ShooterTheme.MapTrailCasing : ShooterTheme.MapTrailWidth;
            foreach (var t in trails.Trails)
            {
                if (t.Points.Count < 2 || t.Max.X < lo.X || t.Min.X > hi.X || t.Max.Y < lo.Y || t.Min.Y > hi.Y) continue;
                var prev = ToScreen(t.Points[0] - player, theta, pxPerMetre, centre);
                for (var i = 1; i < t.Points.Count; i++)
                {
                    var next = ToScreen(t.Points[i] - player, theta, pxPerMetre, centre);
                    _overlay.DrawLine(prev, next, colour, width, true);
                    prev = next;
                }
            }
            foreach (var d in trails.Dots)
            {
                if (d.X < lo.X || d.X > hi.X || d.Y < lo.Y || d.Y > hi.Y) continue;
                _overlay.DrawCircle(ToScreen(d - player, theta, pxPerMetre, centre), width * 0.5f, colour);
            }
        }
    }

    static Vector2 ToScreen(NVector2 delta, float theta, float pxPerMetre, Vector2 centre)
    {
        var s = MinimapMath.ToScreen(delta, theta, pxPerMetre);
        return centre + new Vector2(s.X, s.Y);
    }

    /// <summary>The "N" marker on the rim, at ground north (-z) in the rotated view.</summary>
    void DrawNorth(Vector2 centre, float theta, float half)
    {
        var dir = MinimapMath.Rotate(new NVector2(0, -1), theta);
        var at = centre + new Vector2(dir.X, dir.Y) * (half - 14f);
        _overlay.DrawString(ThemeDB.FallbackFont, at + new Vector2(-5, 6), "N", HorizontalAlignment.Left, -1, 16, ShooterTheme.Text);
    }

    /// <summary>Screen offset from the centre of a ground point, clamped into the square of half-size <paramref name="inner"/>.</summary>
    Vector2 Screen(NVector2 worldXZ, float theta, float pxPerMetre, float inner)
    {
        var d = worldXZ - new NVector2(_markers.Player.X, _markers.Player.Y);
        var p = MinimapMath.ClampToSquare(MinimapMath.ToScreen(d, theta, pxPerMetre), inner);
        return new Vector2(p.X, p.Y);
    }

    static readonly Color Backdrop = new(0.05f, 0.06f, 0.08f, 0.85f);
}
