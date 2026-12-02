using Drycastle.ShooterCore.Data;
using Drycastle.ShooterCore.Minimap;
using Drycastle.ShooterCore.Weapons;
using Vector2 = System.Numerics.Vector2;

namespace Drycastle.Shooter.Net.Client.HudFeeds;

/// <summary>
/// Gunfire blips on the minimap and tactical map. The server broadcasts every Shot and PelletFan to every client with the shooter and
/// origin, so a shooter out of sight blips too; this client only applies the rules (<see cref="GunfireBlipRules"/>) and the radius from match.json.
/// </summary>
public sealed class BlipsClient
{
    readonly ClientContext _ctx;
    readonly MatchConfig? _config;
    GunfireBlips? _blips;

    /// <param name="config">match.json as the client shipped it (null: no blips, e.g. headless bots).</param>
    public BlipsClient(ClientContext ctx, MatchConfig? config) { _ctx = ctx; _config = config; }

    public void Add(ushort shooter, byte weapon, System.Numerics.Vector3 origin)
    {
        if (_ctx.Hud is not { } hud || _config is not { } cfg || _ctx.Weapons is not { } weapons || _ctx.Me is not { } me || !me.IsInsideTree()) return; // a player node not in the scene (between lives) has no position
        if (_blips == null)
        {
            _blips = new GunfireBlips(cfg.GunfireBlipRadius, cfg.GunfireBlipSeconds, cfg.GunfireBlipInterval);
            hud.Minimap.SetBlips(_blips);
        }
        if (shooter == _ctx.MyId) return;
        var g = me.GlobalPosition;
        var dx = origin.X - g.X; var dz = origin.Z - g.Z;
        if (dx * dx + dz * dz > cfg.GunfireBlipRadius * cfg.GunfireBlipRadius) return; // outside the blip radius: nothing to add, whoever it is
        var match = _ctx.Match;
        var kind = weapon < weapons.Weapons.Count ? weapons.Weapons[weapon].Kind : WeaponKind.Melee;
        var known = match.Knows(shooter);
        if (!GunfireBlipRules.Qualifies(shooter, _ctx.MyId, known, match.AreFriends(_ctx.MyId, shooter), weapon, weapons.Weapons.Count, kind)) return;
        _blips.Add(shooter, new Vector2(origin.X, origin.Z), new Vector2(g.X, g.Z), _ctx.Now);
    }
}
