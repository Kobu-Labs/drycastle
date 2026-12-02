using System.Buffers.Binary;
using System.Numerics;
using Drycastle.ShooterCore.Events;
using Drycastle.ShooterCore.Fsm;
using Drycastle.ShooterCore.Items;
using Drycastle.ShooterCore.Net;
using Drycastle.ShooterCore.Vehicles;
using Drycastle.ShooterCore.Weapons;

namespace Drycastle.ShooterCore.Corpses;

/// <summary>Corpse rules (ticket #130): what a killed player leaves behind and who may take it.</summary>
public static class CorpseRules
{
    /// <summary>Wire id of the corpse world entity type.</summary>
    public const byte TypeId = 1;
    public const float LifetimeSeconds = 120f;
    /// <summary>Map-wide cap; the oldest corpse goes first when a new one would exceed it.</summary>
    public const int MaxCorpses = 16;
    /// <summary>Reach of the pickup, metres from the corpse.</summary>
    public const float ReachMetres = 2.5f;
    /// <summary>Extra reach the server allows for latency: the client prompts at <see cref="ReachMetres"/>, the packet arrives later.</summary>
    public const float LatencySlackMetres = 0.5f;

    /// <summary>A body thrown by a blast or a car (the ragdoll): the push is the blast knockback (or the car's velocity) times <see cref="ThrowScale"/>, plus lift.</summary>
    public const float ThrowScale = 3f, ThrowLift = 0.4f, MaxThrowSpeed = 30f, Gravity = 20f, BodyRadius = 0.4f, MaxFlightSeconds = 6f;
    /// <summary>Pitch value (rad) a flying corpse carries in its replicated state; a corpse at rest carries 0.</summary>
    public const float FlightPitch = 1f;
    /// <summary>
    /// A body that rolls on landing (a harvester's bale, #351): the pitch it carries while it rolls, the deceleration (m/s2), the share of its horizontal speed it keeps on landing, the speed (m/s) under which it stops,
    /// the longest roll (s), and how far the ground may drop under it before it flies on.
    /// </summary>
    public const float RollPitch = 0.25f, RollFriction = 3.5f, RollLandingKeep = 0.7f, RollStopSpeed = 0.4f, RollMaxSeconds = 6f, RollStepDown = 0.6f, RollRadius = 0.65f;
    /// <summary>A pilot's or driver's corpse stays seated until its vehicle has been at rest (no faster than <see cref="RestSpeed"/>, a helicopter also on the ground) for <see cref="SeatedRestSeconds"/>, then it drops (ADR 0026).</summary>
    public const float RestSpeed = 0.5f, SeatedRestSeconds = 1f;

    /// <summary>The velocity a killed player is thrown with from a blast knockback (<see cref="ProjectileMath.Knockback(float, Vector3, Vector3, float)"/>): scaled up, with extra lift that grows with the horizontal speed.</summary>
    public static Vector3 ThrowFromBlast(Vector3 knockback)
    {
        var v = knockback * ThrowScale;
        v.Y += MathF.Sqrt(v.X * v.X + v.Z * v.Z) * ThrowLift;
        return v;
    }

    /// <summary>
    /// The velocity of a body run over: thrown the way the car goes, faster than the car (so it leaves the bumper and is not carried along inside the hull), with a hop that grows with
    /// the speed. <paramref name="speed"/> is signed: a reversing car throws it backwards.
    /// </summary>
    public static Vector3 ThrowFromCar(Vector3 forward, float speed) =>
        forward * (speed * ThrowFromCarScale + MathF.Sign(speed) * ThrowFromCarExtra) + Vector3.UnitY * (2.5f + MathF.Abs(speed) * 0.2f);

    /// <summary>
    /// The velocity of a seated corpse a boarder kicks out (#330): flung sideways out of the door on the boarder's side (the vehicle's right, signed by which side of
    /// it <paramref name="boarder"/> stands), with a hop, on top of <paramref name="vehicleVelocity"/>. <paramref name="yaw"/> is as in <see cref="CarState"/>.
    /// </summary>
    public static Vector3 ThrowFromSeat(Vector3 carPos, float yaw, Vector3 boarder, Vector3 vehicleVelocity)
    {
        var right = new Vector3(MathF.Cos(yaw), 0, -MathF.Sin(yaw));
        var side = Vector3.Dot(boarder - carPos, right) < 0 ? -1f : 1f;
        return right * (side * KickSpeed) + Vector3.UnitY * KickLift + vehicleVelocity;
    }

    /// <summary>Sideways speed (m/s) and hop of a corpse kicked out of its seat by a boarder.</summary>
    public const float KickSpeed = 5f, KickLift = 4f;

    /// <summary>The share of the car's speed a run-over body leaves with, and the speed (m/s) added on top of it.</summary>
    public const float ThrowFromCarScale = 1.1f, ThrowFromCarExtra = 1.5f;

    /// <summary>Hotbar positions a corpse weapon can go into: 0 = primary, 1 = secondary (the knife is never replaced).</summary>
    public const int PrimaryPos = 0, SecondaryPos = 1;

    /// <summary>Registers the corpse type once (idempotent), so the snapshot encoder knows it carries hp (here: ammo).</summary>
    public static void Register(WorldEntityRegistry registry)
    {
        if (registry.Find(TypeId) == null) registry.Register(new WorldEntityDef(TypeId, "corpse", HasHp: true));
    }

    /// <summary>
    /// A point of a lying body in the world: <paramref name="local"/> is in the body's own frame as its model has it (x to its right, y up, z behind
    /// it; it faces -Z at yaw 0), <paramref name="yaw"/> the yaw it lies at.
    /// </summary>
    public static Vector3 ReachPoint(Vector3 corpse, float yaw, Vector3 local)
    {
        var (s, c) = MathF.SinCos(yaw);
        return corpse + new Vector3(local.X * c + local.Z * s, local.Y, -local.X * s + local.Z * c);
    }

    public static bool InReach(Vector3 player, Vector3 corpse, float slack = 0) =>
        Vector3.Distance(player, corpse) <= ReachMetres + slack;

    /// <summary>
    /// Whether a weapon may go into a hotbar position. A primary replaces the primary or the secondary position;
    /// a pistol (secondary) replaces only the secondary position; nothing else is a valid replacement.
    /// </summary>
    public static bool CanReplace(WeaponDef weapon, int hotbarPos) => weapon.Slot switch
    {
        WeaponSlot.Primary => hotbarPos is PrimaryPos or SecondaryPos,
        WeaponSlot.Secondary => hotbarPos == SecondaryPos,
        _ => false,
    };
}

public enum PickUpResult : byte { Ok, Gone, OutOfReach, BadSlot, WrongKind, AlreadyHeld }

/// <summary>
/// A killed player's body on the ground. It carries one weapon (weapons.json index) and its remaining rounds (magazine
/// plus reserve, capped at 255 on the wire). The state is replicated as <see cref="WorldState"/>: the weapon in
/// <see cref="WorldState.State"/> and the rounds in <see cref="WorldState.Hp"/> (corpses have no hit points).
/// Corpses take no damage. They despawn after <see cref="CorpseRules.LifetimeSeconds"/>, but not while they lie in a bunker (<see cref="Bunker"/>).
/// <para>
/// A corpse can also carry <see cref="Items"/>, up to <see cref="ItemRules.MaxCarried"/> (all its player wore and bagged, ADR 0018):
/// not in the world state, but announced by <see cref="EventKind.CorpseItems"/>. They live and die with the corpse.
/// </para>
/// </summary>
public sealed class Corpse : IWorldEntity
{
    readonly float _yaw;
    Lifetime _life;
    Countdown _still; // seated: runs while the vehicle is at rest, then the body drops
    readonly float _lifetime;

    readonly List<ItemStack> _items = new();

    /// <param name="lifetime">How long it lies, seconds: a player's corpse lasts <see cref="CorpseRules.LifetimeSeconds"/>; the Bigfoot's (issue #264) lasts longer, since it has to be found.</param>
    /// <param name="reachFrom">Where it is looted from, in its own frame (<see cref="CorpseRules.ReachPoint"/>); zero is the corpse itself.</param>
    public Corpse(ushort owner, Vector3 position, float yaw, int weapon, int rounds, IEnumerable<ItemStack>? items = null, float lifetime = CorpseRules.LifetimeSeconds, Vector3 reachFrom = default)
    {
        Owner = owner; _body = new ThrownBody(position); _yaw = yaw; Weapon = weapon; Rounds = rounds; _lifetime = lifetime; _reachFrom = reachFrom;
        if (items != null) _items.AddRange(items.Take(ItemRules.MaxCarried));
    }

    public byte TypeId => CorpseRules.TypeId;
    public ushort Owner { get; }
    public WorldDespawnReason? Ended { get; private set; }
    readonly ThrownBody _body;
    public Vector3 Position => _body.Position;
    readonly Vector3 _reachFrom;
    /// <summary>
    /// The point a taker must be near (<see cref="CorpseRules.InReach"/>): the corpse itself, or for a body much longer than the reach (the Bigfoot's,
    /// looted at its head) a point of that body.
    /// </summary>
    public Vector3 ReachPoint => CorpseRules.ReachPoint(Position, _yaw, _reachFrom);
    /// <summary>Velocity while thrown (a blast, a car); zero at rest.</summary>
    public Vector3 Velocity => _body.Velocity;
    /// <summary>True while the body is thrown and has not landed. Replicated in the pitch field (<see cref="CorpseRules.FlightPitch"/>) so the client tumbles it.</summary>
    public bool Airborne => _body.Airborne;
    /// <summary>True while the body rolls along the ground after a landing (see <see cref="Launch"/>, <c>rolls</c>): it slows by <see cref="CorpseRules.RollFriction"/> and stops. Replicated in the pitch field (<see cref="CorpseRules.RollPitch"/>).</summary>
    public bool Rolling => _body.Rolling;
    /// <summary>True while the body still sits in its vehicle's pilot or driver seat (ADR 0026): its position follows the vehicle.</summary>
    public bool Seated => _body.Seated;
    /// <summary>True while the body floats on water (ADR 0026): at the surface height, not stepped; the client bobs it cosmetically.</summary>
    public bool Floating => _body.Floating;
    /// <summary>Whether a taker may loot it: not while it rides a vehicle that is still moving.</summary>
    public bool CanLoot => !Seated || _still.Running;
    /// <summary>weapons.json index of the weapon the corpse carries.</summary>
    public int Weapon { get; private set; }
    public int Rounds { get; private set; }
    /// <summary>The items the corpse carries (each with how often it has been taken), in the order they were put on it: what was worn, then the bag.</summary>
    public IReadOnlyList<ItemStack> Items => _items;
    /// <summary>The first item the corpse carries, or null: what the single-row chooser and the prompt name.</summary>
    public ItemStack? Item => _items.Count > 0 ? _items[0] : null;

    /// <summary>Whether a player killed it (not a suicide, a fall or the Respawn action): only such a body counts for Nazium (<see cref="Mining.MineralRules.NaziumCorpses"/>).</summary>
    public bool FromKill { get; init; }
    /// <summary>The bunker it lies at rest in (<see cref="CorpseBook.TrackBunkers"/>), or null. In a bunker it does not expire and the corpse cap does not take it.</summary>
    public string? Bunker { get; set; }

    public void Tick(float dt)
    {
        if (Bunker == null && _life.Tick(dt, _lifetime)) Ended = WorldDespawnReason.Expired;
    }

    public void OnDamage(float amount, ushort attacker) { }

    public WorldState Serialize() => WorldState.Make(Position, _yaw, Airborne ? CorpseRules.FlightPitch : Rolling ? CorpseRules.RollPitch : 0, Owner, (byte)Weapon, Rounds);

    /// <summary>Throws the body with <paramref name="velocity"/> (m/s). A zero push leaves it lying where it fell. <paramref name="rolls"/>: it rolls on after landing (a bale) instead of stopping dead.</summary>
    public void Launch(Vector3 velocity, bool rolls = false) => _body.Launch(velocity, rolls);

    /// <summary>One step of the flight, see <see cref="ThrownBody.Fly"/>.</summary>
    public void Fly(float dt, Func<Vector3, Vector3, float, float?> cast, Func<Vector3, float?>? waterSurface = null) => _body.Fly(dt, cast, waterSurface);

    /// <summary>Seats the body at <paramref name="seat"/> (a dead pilot or driver stays in the vehicle, ADR 0026); <see cref="Follow"/> keeps it there.</summary>
    public void Attach(Vector3 seat) { _body.Attach(seat); _still.Cancel(); }

    /// <summary>Moves a seated body with its vehicle (to <paramref name="seat"/>); nothing when it is not seated.</summary>
    public void Follow(Vector3 seat) => _body.Follow(seat);

    /// <summary>
    /// Sends the body out of the vehicle: thrown with <paramref name="velocity"/> (the vehicle's, plus a blast's), or just dropped (zero), so it falls from a
    /// parked or hovering vehicle too. Capped as <see cref="Launch"/>.
    /// </summary>
    public void Throw(Vector3 velocity) { _still.Cancel(); _body.Launch(velocity); _body.Drop(); }

    /// <summary>
    /// One tick of a seated body: <paramref name="vehicleStopped"/> says the vehicle is at rest (see <see cref="CorpseRules.RestSpeed"/>). After
    /// <see cref="CorpseRules.SeatedRestSeconds"/> of rest it drops and this returns true; any movement starts the count over.
    /// </summary>
    public bool TickSeated(float dt, bool vehicleStopped)
    {
        if (!Seated) return false;
        if (!vehicleStopped) { _still.Cancel(); return false; }
        _still.StartIfReady(CorpseRules.SeatedRestSeconds);
        if (!_still.Tick(dt)) return false;
        _body.Drop();
        return true;
    }

    /// <summary>Puts a weapon on the corpse (the one a taker swapped out).</summary>
    public void Carry(int weapon, int rounds)
    {
        Weapon = weapon;
        Rounds = rounds;
    }

    /// <summary>Puts an item on the corpse at the end of its list. False (nothing changes) when it already carries <see cref="ItemRules.MaxCarried"/>.</summary>
    public bool AddItem(ItemStack item)
    {
        if (_items.Count >= ItemRules.MaxCarried) return false;
        _items.Add(item);
        return true;
    }

    /// <summary>Takes the item at <paramref name="index"/> off the corpse (taken, or crumbled); the ones after it move up. An index out of range is ignored.</summary>
    public void RemoveItem(int index)
    {
        if (index >= 0 && index < _items.Count) _items.RemoveAt(index);
    }

    /// <summary>Puts <paramref name="item"/> in the place of the one at <paramref name="index"/> (the one a taker swapped out). An index out of range is ignored.</summary>
    public void ReplaceItem(int index, ItemStack item)
    {
        if (index >= 0 && index < _items.Count) _items[index] = item;
    }
}

/// <summary>
/// The corpses and the ground items on the map, in spawn order: enforces the cap (oldest first) and the pickup rules against the taker's
/// <see cref="PlayerWeapons"/>, <see cref="Equipment"/> and <see cref="Bag"/>. A ground item (ADR 0018) counts against the corpse cap, so
/// a busy fight cannot fill the map with either. Owned by the match next to <see cref="WorldEntityManager"/>; it forgets one when the
/// manager despawns it, whatever the reason (expiry, cap, round end).
/// </summary>
public sealed class CorpseBook
{
    readonly WorldEntityManager _world;
    readonly List<(ushort Id, Corpse Body)> _order = new();
    readonly List<(ushort Id, GroundItem Item)> _ground = new();
    /// <summary>When each thing was put on the map (a running number), so the cap can find the oldest across both lists.</summary>
    readonly Dictionary<ushort, long> _born = new();
    long _clock;

    public CorpseBook(WorldEntityManager world)
    {
        _world = world;
        world.Despawned += d =>
        {
            _order.RemoveAll(x => x.Id == d.Id);
            _ground.RemoveAll(x => x.Id == d.Id);
            _born.Remove(d.Id);
        };
    }

    /// <summary>The most bales of the harvester (#331) that may lie at once, a safety net: past it the oldest bale is removed. Otherwise a bale never despawns (no lifetime, not for the corpse cap, not when its items are taken).</summary>
    public const int MaxBales = 60;

    static bool IsBale(Corpse c) => HarvesterRules.IsBale(c.Owner);

    /// <summary>The most corpses that lie in one bunker, a safety net: past it the oldest goes, one that is no kill first.</summary>
    public const int MaxPerBunker = 20;

    /// <summary>Whether the corpse cap passes over it: a bale, or a corpse in a bunker.</summary>
    static bool Uncapped(Corpse c) => IsBale(c) || c.Bunker != null;

    /// <summary>Notes which bunker each corpse at rest lies in (<paramref name="bunkerAt"/>, null in none), and holds <see cref="MaxPerBunker"/>. True when one came to lie in a bunker.</summary>
    public bool TrackBunkers(Func<Vector3, string?> bunkerAt)
    {
        var came = false;
        foreach (var (_, c) in _order)
        {
            var bunker = c.Seated || c.Airborne || c.Rolling || IsBale(c) ? null : bunkerAt(c.Position);
            came |= bunker != null && bunker != c.Bunker;
            c.Bunker = bunker;
        }
        if (!came) return false;
        foreach (var over in _order.Where(x => x.Body.Bunker != null).GroupBy(x => x.Body.Bunker).Where(g => g.Count() > MaxPerBunker).ToList())
            foreach (var (id, _) in over.OrderBy(x => x.Body.FromKill).Take(over.Count() - MaxPerBunker).ToList()) // a stable sort: oldest first among equals
                _world.Despawn(id, WorldDespawnReason.Removed);
        return true;
    }

    /// <summary>The bunkers with at least <paramref name="kills"/> corpses from kills in them, each with where the newest of them lies.</summary>
    public IEnumerable<(string Bunker, Vector3 At)> BunkersWithKills(int kills) =>
        _order.Where(x => x.Body is { FromKill: true, Bunker: not null }).GroupBy(x => x.Body.Bunker!).Where(g => g.Count() >= kills).Select(g => (g.Key, g.Last().Body.Position));

    int BaleCount => _order.Count(x => IsBale(x.Body));

    int UncappedCount => _order.Count(x => Uncapped(x.Body));

    /// <summary>Everything the cap counts: the corpses and the ground items.</summary>
    public int Count => _order.Count + _ground.Count;

    public int CorpseCount => _order.Count;

    public int GroundCount => _ground.Count;

    /// <summary>The corpses on the map, oldest first.</summary>
    public IEnumerable<Corpse> Bodies => _order.Select(x => x.Body);

    /// <summary>The corpses on the map with their ids, oldest first.</summary>
    public IEnumerable<(ushort Id, Corpse Body)> WithIds => _order;

    /// <summary>A corpse a player at <paramref name="player"/> could loot (in reach, with the latency slack): it owns the interact key (the plantation yields to it).</summary>
    public bool AnyBodyInReach(Vector3 player, float slack = CorpseRules.LatencySlackMetres) =>
        _order.Any(x => x.Body.CanLoot && CorpseRules.InReach(player, x.Body.ReachPoint, slack));

    /// <summary>An item lying on the ground a player at <paramref name="player"/> could take (in reach, with the latency slack).</summary>
    public bool AnyGroundInReach(Vector3 player, float slack = GroundItemRules.LatencySlackMetres) =>
        _ground.Any(x => x.Item.Ended == null && GroundItemRules.InReach(player, x.Item.Position, slack));

    /// <summary>The corpse with this id, or null.</summary>
    public Corpse? Get(ushort id) => _order.FirstOrDefault(x => x.Id == id).Body;

    /// <summary>The ground item with this id, or null.</summary>
    public GroundItem? GetGround(ushort id) => _ground.FirstOrDefault(x => x.Id == id).Item;

    /// <summary>
    /// Removes the oldest things until there is room for one more under <see cref="CorpseRules.MaxCorpses"/>. A thing that carries an item
    /// goes last (every ground item does, and a corpse with items): a busy fight must not wipe out an event reward, so the oldest corpse
    /// without one is taken first.
    /// </summary>
    void MakeRoom()
    {
        while (Count - UncappedCount >= CorpseRules.MaxCorpses) // a harvester's bale is no corpse to the cap (#331): it stays until the round ends, it is burnt, or the bale cap below; a corpse in a bunker stays until the round ends
        {
            var plain = _order.Where(x => x.Body.Items.Count == 0 && !Uncapped(x.Body)).Select(x => (ushort?)x.Id).OrderBy(id => _born.GetValueOrDefault(id!.Value)).FirstOrDefault();
            var victim = plain ?? _born.Where(kv => !_order.Any(x => x.Id == kv.Key && Uncapped(x.Body))).OrderBy(kv => kv.Value).Select(kv => (ushort?)kv.Key).FirstOrDefault();
            if (victim is not { } id) return;
            if (!_world.Despawn(id, WorldDespawnReason.Removed)) { _order.RemoveAll(x => x.Id == id); _ground.RemoveAll(x => x.Id == id); _born.Remove(id); }
        }
    }

    /// <summary>
    /// Puts a new corpse on the map, removing the oldest things first to stay within <see cref="CorpseRules.MaxCorpses"/> (see
    /// <see cref="MakeRoom"/>).
    /// </summary>
    public ushort? Add(Corpse body)
    {
        MakeRoom();
        if (IsBale(body))
            while (BaleCount >= MaxBales && _order.Where(x => IsBale(x.Body)).Select(x => (ushort?)x.Id).OrderBy(id => _born.GetValueOrDefault(id!.Value)).FirstOrDefault() is { } oldest)
                _world.Despawn(oldest, WorldDespawnReason.Removed);
        var id = _world.Spawn(body);
        if (id is { } i) { _order.Add((i, body)); _born[i] = ++_clock; }
        return id;
    }

    /// <summary>Puts a dropped item on the map at <paramref name="at"/> (the terrain height under the dropper), under the same cap as the corpses. Null when the world refuses it.</summary>
    public ushort? Drop(ushort dropper, Vector3 at, ItemStack stack)
    {
        MakeRoom();
        var item = new GroundItem(dropper, at, stack);
        var id = _world.Spawn(item);
        if (id is { } i) { _ground.Add((i, item)); _born[i] = ++_clock; }
        return id;
    }

    /// <summary>
    /// Pickup: the taker at <paramref name="player"/> takes the corpse's weapon into hotbar position <paramref name="hotbarPos"/>
    /// (fresh magazine, half reserve). The weapon it replaces is dropped on the corpse, so it can be swapped back.
    /// </summary>
    public PickUpResult TryPickUp(ushort corpseId, Vector3 player, PlayerWeapons taker, WeaponsFile file, int hotbarPos, float slack = CorpseRules.LatencySlackMetres)
    {
        var entry = _order.FirstOrDefault(x => x.Id == corpseId);
        if (entry.Body == null) return PickUpResult.Gone;
        var body = entry.Body;
        if (!CorpseRules.InReach(player, body.ReachPoint, slack) || !body.CanLoot) return PickUpResult.OutOfReach;
        if (hotbarPos < 0 || hotbarPos >= taker.HotbarCount) return PickUpResult.BadSlot;
        if (!CorpseRules.CanReplace(file.Weapons[body.Weapon], hotbarPos)) return PickUpResult.WrongKind;
        if (taker.HotbarHolds(body.Weapon)) return PickUpResult.AlreadyHeld;
        taker.ReplaceHotbar(hotbarPos, body.Weapon, out var dropped, out var rounds);
        body.Carry(dropped, rounds);
        return PickUpResult.Ok;
    }

    /// <summary>
    /// Item pickup: the taker at <paramref name="player"/> takes the item at <paramref name="index"/> of the corpse's list
    /// (<see cref="ItemRules.Take"/> counts the pickup). It goes into its empty slot, else the bag; with both full it is worn and what was worn
    /// in that slot takes its place on the corpse (<see cref="ItemRules.Place"/>, <paramref name="placed"/> says which). An item taken as often
    /// as its definition allows crumbles instead: it is gone from the corpse and the taker gets nothing. The corpse's weapon is not involved;
    /// this is a separate action.
    /// </summary>
    public ItemPickUp TryPickUpItem(ushort corpseId, int index, Vector3 player, Equipment worn, Bag bag, ItemsFile items, out ItemPlace placed, float slack = CorpseRules.LatencySlackMetres)
    {
        placed = ItemPlace.None;
        var entry = _order.FirstOrDefault(x => x.Id == corpseId);
        if (entry.Body == null) return ItemPickUp.Gone;
        var body = entry.Body;
        if (!CorpseRules.InReach(player, body.ReachPoint, slack) || !body.CanLoot) return ItemPickUp.OutOfReach;
        if (index < 0 || index >= body.Items.Count) return ItemPickUp.NoItem;
        if (items.At(body.Items[index].Item) is { BagOnly: true } && bag.IsFull) return ItemPickUp.NoRoom; // a plain item has no slot to swap into: before the count
        var result = ItemRules.Take(items, body.Items[index], out var taken);
        if (result == ItemPickUp.Crumbled) body.RemoveItem(index);
        if (result != ItemPickUp.Ok) return result;
        placed = ItemRules.Place(items, taken, worn, bag, swap: true, out var displaced);
        if (placed == ItemPlace.Swapped) body.ReplaceItem(index, displaced!.Value); else body.RemoveItem(index);
        return ItemPickUp.Ok;
    }

    /// <summary>
    /// Ground item pickup: the taker at <paramref name="player"/> takes it (the dropper too), counting one pickup, into its empty slot, else the
    /// bag. With both full nothing is taken or counted (<see cref="ItemPickUp.NoRoom"/>, the item stays where it is): there is no swap, since the
    /// item that would be left behind has no corpse to go on. An item taken as often as its definition allows crumbles: it is gone.
    /// </summary>
    public ItemPickUp TryTakeGround(ushort id, Vector3 player, Equipment worn, Bag bag, ItemsFile items, out ItemPlace placed, float slack = GroundItemRules.LatencySlackMetres)
    {
        placed = ItemPlace.None;
        var entry = _ground.FirstOrDefault(x => x.Id == id);
        if (entry.Item == null) return ItemPickUp.Gone;
        if (!GroundItemRules.InReach(player, entry.Item.Position, slack)) return ItemPickUp.OutOfReach;
        if (items.At(entry.Item.Stack.Item) is { } def && (def.BagOnly || worn.Get(def.Slot) != null) && bag.IsFull) return ItemPickUp.NoRoom; // before the count: a futile attempt must not crumble it
        var result = ItemRules.Take(items, entry.Item.Stack, out var taken);
        if (result == ItemPickUp.Crumbled) _world.Despawn(id, WorldDespawnReason.Removed);
        if (result != ItemPickUp.Ok) return result;
        placed = ItemRules.Place(items, taken, worn, bag, swap: false, out _);
        _world.Despawn(id, WorldDespawnReason.Opened);
        return ItemPickUp.Ok;
    }
}

/// <summary>Payloads of the corpse event kinds (little-endian).</summary>
public static class CorpseCodec
{
    /// <summary>Client to server, <see cref="EventKind.PickUpCorpse"/>: u16 corpse id, u8 hotbar position (0 primary, 1 secondary).</summary>
    public static byte[] EncodePickUp(ushort corpse, byte hotbarPos)
    {
        var b = new byte[3];
        BinaryPrimitives.WriteUInt16LittleEndian(b, corpse);
        b[2] = hotbarPos;
        return b;
    }

    public static bool TryDecodePickUp(ReadOnlySpan<byte> p, out ushort corpse, out byte hotbarPos)
    {
        corpse = 0; hotbarPos = 0;
        if (p.Length != 3) return false;
        corpse = BinaryPrimitives.ReadUInt16LittleEndian(p);
        hotbarPos = p[2];
        return true;
    }

    /// <summary>Server to one player, <see cref="EventKind.Hotbar"/>: u8 count, count * u8 weapons.json index (primary, secondary, knife order).</summary>
    public static byte[] EncodeHotbar(IReadOnlyList<int> weapons)
    {
        var b = new byte[1 + weapons.Count];
        b[0] = (byte)weapons.Count;
        for (var i = 0; i < weapons.Count; i++) b[1 + i] = (byte)weapons[i];
        return b;
    }

    public static bool TryDecodeHotbar(ReadOnlySpan<byte> p, out int[] weapons)
    {
        weapons = Array.Empty<int>();
        if (p.Length < 1 || p.Length != 1 + p[0]) return false;
        weapons = new int[p[0]];
        for (var i = 0; i < weapons.Length; i++) weapons[i] = p[1 + i];
        return true;
    }
}

/// <summary>Where a <see cref="ThrownBody"/> is: at rest, in flight, seated in a vehicle (a dead pilot or driver, ADR 0026), floating on water or rolling along the ground (a harvester's bale, #351).</summary>
public enum BodyFlightState : byte { Grounded, Airborne, Seated, Floating, Rolling }

/// <summary>
/// A body in flight (the ragdoll): thrown with a velocity, falls under gravity, stops against walls and lands. Used by corpses and by
/// target dummies. <see cref="Fly"/> is stepped by the server with a world ray cast; nothing here knows the physics engine.
/// </summary>
public sealed class ThrownBody
{
    public static readonly StateMachineSpec<BodyFlightState> Spec = StateMachineSpec<BodyFlightState>
        .Define("Corpse.Flight", "A thrown body (corpse or target dummy): at rest on the ground, airborne after a launch or a drop until it lands, seated in a vehicle (a dead pilot or driver), floating on water, or rolling along the ground (a bale).", BodyFlightState.Grounded)
        .Allow(BodyFlightState.Grounded, BodyFlightState.Airborne)
        .Allow(BodyFlightState.Grounded, BodyFlightState.Seated)
        .Allow(BodyFlightState.Airborne, BodyFlightState.Grounded)
        .Allow(BodyFlightState.Airborne, BodyFlightState.Floating)
        .Allow(BodyFlightState.Seated, BodyFlightState.Airborne)
        .Allow(BodyFlightState.Seated, BodyFlightState.Grounded)
        .Allow(BodyFlightState.Floating, BodyFlightState.Airborne)
        .Allow(BodyFlightState.Floating, BodyFlightState.Grounded)
        .Allow(BodyFlightState.Airborne, BodyFlightState.Rolling)
        .Allow(BodyFlightState.Rolling, BodyFlightState.Grounded)
        .Allow(BodyFlightState.Rolling, BodyFlightState.Airborne)
        .Allow(BodyFlightState.Rolling, BodyFlightState.Floating)
        .Note(BodyFlightState.Grounded, "At rest. A launch (a push that is not zero) or a drop throws it; a dummy standing up again (Reset) comes back here.")
        .Note(BodyFlightState.Airborne, "Flying: the time in flight counts up and the flight ends after CorpseRules.MaxFlightSeconds whatever happens (it then snaps to the ground under it). Lands Grounded, or Floating when it lands in water. A new launch while airborne restarts the count.")
        .Note(BodyFlightState.Seated, "A dead pilot or driver still in the seat: the server moves it with the vehicle (Follow), it is not flown. Leaves by a drop or a throw (the vehicle at rest for CorpseRules.SeatedRestSeconds, or destroyed) or when a player boards its seat, which flings it out sideways.")
        .Note(BodyFlightState.Floating, "Lies at the water surface height where it landed, not flown. The client bobs and drifts it on the waves (cosmetic, nothing on the wire); it stays lootable until its lifetime ends.")
        .Note(BodyFlightState.Rolling, "Only a body launched with rolls (a harvester's bale): it landed with speed and keeps going along the ground, slowing by CorpseRules.RollFriction, the ground followed under it. Stops (Grounded) when slow enough, against a wall or after CorpseRules.RollMaxSeconds; flies on (Airborne) when the ground drops away; Floating in water.")
        .Build();

    readonly StateMachine<BodyFlightState> _fsm = new(Spec);

    public ThrownBody(Vector3 position) => Position = position;

    public Vector3 Position { get; private set; }
    public Vector3 Velocity { get; private set; }
    public bool Airborne => _fsm.Is(BodyFlightState.Airborne);
    public bool Seated => _fsm.Is(BodyFlightState.Seated);
    public bool Floating => _fsm.Is(BodyFlightState.Floating);
    public bool Rolling => _fsm.Is(BodyFlightState.Rolling);
    /// <summary>The body rolls on after landing instead of stopping dead (set by <see cref="Launch"/>).</summary>
    public bool Rolls { get; private set; }

    /// <summary>
    /// Throws the body with <paramref name="velocity"/> (m/s), capped at <see cref="CorpseRules.MaxThrowSpeed"/>. A zero push does nothing (<see cref="Drop"/> makes it fall).
    /// <paramref name="rolls"/>: on landing it keeps part of its horizontal speed and rolls with friction until it stops (<see cref="BodyFlightState.Rolling"/>).
    /// </summary>
    public void Launch(Vector3 velocity, bool rolls = false)
    {
        var v = velocity.Length() > CorpseRules.MaxThrowSpeed ? Vector3.Normalize(velocity) * CorpseRules.MaxThrowSpeed : velocity;
        if (v.LengthSquared() < 1e-4f) return;
        Velocity = v;
        Rolls = rolls;
        TakeOff();
    }

    /// <summary>Lets the body fall from where it is, at zero velocity (a parked or hovering vehicle leaves no push to throw it with). Nothing while it is already in flight or floating.</summary>
    public void Drop()
    {
        if (Airborne || Floating) return;
        Velocity = Vector3.Zero;
        TakeOff();
    }

    void TakeOff()
    {
        _fsm.Enter(BodyFlightState.Airborne);
        _fsm.Restart(); // a re-launch in flight starts the flight time over too
        Position += Vector3.UnitY * 0.05f; // clear of the floor it stands on
    }

    /// <summary>Sits the body at <paramref name="seat"/> (from rest only); <see cref="Follow"/> moves it with the vehicle.</summary>
    public void Attach(Vector3 seat)
    {
        if (!_fsm.Is(BodyFlightState.Grounded)) return;
        Position = seat;
        Velocity = Vector3.Zero;
        _fsm.Enter(BodyFlightState.Seated);
    }

    /// <summary>Moves a seated body to <paramref name="seat"/>; nothing otherwise.</summary>
    public void Follow(Vector3 seat) { if (Seated) Position = seat; }

    /// <summary>Back on <paramref name="position"/> at rest (a dummy standing up again).</summary>
    public void Reset(Vector3 position)
    {
        Position = position;
        Velocity = Vector3.Zero;
        Rolls = false;
        _fsm.Enter(BodyFlightState.Grounded);
    }

    /// <summary>
    /// One step of the flight: gravity, then the horizontal move (stops dead against a wall), then the vertical one (lands on
    /// the ground, bumps the ceiling). <paramref name="cast"/> gives the distance to the first solid along a ray from a point
    /// (direction is unit length), or null when nothing is hit within the length. <paramref name="waterSurface"/> gives the water
    /// surface height at a point, or null when it is not over water: a body that reaches it floats there. The flight ends after
    /// <see cref="CorpseRules.MaxFlightSeconds"/> whatever happens, on the ground under the body when there is one.
    /// </summary>
    public void Fly(float dt, Func<Vector3, Vector3, float, float?> cast, Func<Vector3, float?>? waterSurface = null)
    {
        if (Rolling) { Roll(dt, cast, waterSurface); return; }
        if (!Airborne) return;
        _fsm.Tick(dt); // Elapsed is the flight time: the same float running sum as before
        var v = Velocity;
        v.Y -= CorpseRules.Gravity * dt;
        var p = Position;

        var h = new Vector3(v.X, 0, v.Z) * dt;
        var hl = h.Length();
        if (hl > 1e-4f)
        {
            var dir = h / hl;
            var r = Rolls ? CorpseRules.RollRadius : CorpseRules.BodyRadius; // a bale is wider than a body: it stops its own radius short of a wall
            var hit = cast(p + Vector3.UnitY * 0.6f, dir, hl + r);
            if (hit is { } d) { p += dir * MathF.Max(0, d - r); v.X = 0; v.Z = 0; }
            else p += h;
        }

        var dy = v.Y * dt;
        if (dy < 0)
        {
            if (waterSurface?.Invoke(p) is { } w && p.Y + dy <= w) { Settle(new Vector3(p.X, p.Y + dy, p.Z), w, v); return; } // reached the surface
            var hit = cast(p + Vector3.UnitY * 0.3f, -Vector3.UnitY, 0.3f - dy);
            if (hit is { } d) { p.Y += 0.3f - d; Settle(p, waterSurface?.Invoke(p), v); return; }
            p.Y += dy;
        }
        else
        {
            var hit = cast(p + Vector3.UnitY * 0.9f, Vector3.UnitY, dy + 0.1f);
            if (hit != null) v.Y = 0; else p.Y += dy;
        }
        Position = p;
        Velocity = v;
        if (_fsm.Elapsed >= CorpseRules.MaxFlightSeconds)
        {
            if (cast(p + Vector3.UnitY * 0.3f, -Vector3.UnitY, GroundSearchMetres) is { } g) p.Y += 0.3f - g; // out of time with ground below: down on it, not frozen in mid-air
            Settle(p, waterSurface?.Invoke(p), Vector3.Zero);
        }
    }

    /// <summary>How far under a body that ran out of flight time the ground is looked for.</summary>
    const float GroundSearchMetres = 500f;

    /// <summary>
    /// Comes to rest at <paramref name="at"/>: on the ground, or floating at <paramref name="surface"/> when that is at or above it. A body that <see cref="Rolls"/> and lands with enough
    /// horizontal speed (<paramref name="velocity"/>) starts rolling instead.
    /// </summary>
    void Settle(Vector3 at, float? surface, Vector3 velocity)
    {
        Velocity = Vector3.Zero;
        if (surface is { } s && at.Y <= s)
        {
            Position = new Vector3(at.X, s, at.Z);
            _fsm.Enter(BodyFlightState.Floating);
            return;
        }
        Position = at;
        var keep = new Vector3(velocity.X, 0, velocity.Z) * CorpseRules.RollLandingKeep;
        if (Rolls && keep.Length() >= CorpseRules.RollStopSpeed)
        {
            Velocity = keep;
            _fsm.Enter(BodyFlightState.Rolling);
            return;
        }
        _fsm.Enter(BodyFlightState.Grounded);
    }

    /// <summary>
    /// One step of a roll: friction slows the horizontal speed, the body moves along its heading (stops dead against a wall) and follows the ground under it (up to
    /// <see cref="CorpseRules.RollStepDown"/> down; further and it flies on). It stops when slow enough or after <see cref="CorpseRules.RollMaxSeconds"/>; in water it floats.
    /// </summary>
    void Roll(float dt, Func<Vector3, Vector3, float, float?> cast, Func<Vector3, float?>? waterSurface)
    {
        _fsm.Tick(dt);
        var p = Position;
        var h = new Vector3(Velocity.X, 0, Velocity.Z);
        var old = h.Length();
        var speed = MathF.Max(0, old - CorpseRules.RollFriction * dt);
        if (old < 1e-4f || speed < CorpseRules.RollStopSpeed || _fsm.Elapsed >= CorpseRules.RollMaxSeconds) { Stop(p); return; }
        var dir = h / old;
        var step = speed * dt;
        if (cast(p + Vector3.UnitY * 0.6f, dir, step + CorpseRules.RollRadius) is { } wall) { Stop(p + dir * MathF.Max(0, wall - CorpseRules.RollRadius)); return; }
        p += dir * step;
        Velocity = dir * speed;
        if (cast(p + Vector3.UnitY * 0.3f, -Vector3.UnitY, 0.3f + CorpseRules.RollStepDown) is not { } down)
        {
            Position = p;
            _fsm.Enter(BodyFlightState.Airborne); // the ground fell away: flies on
            _fsm.Restart();
            return;
        }
        p.Y += 0.3f - down;
        if (waterSurface?.Invoke(p) is { } w && p.Y <= w) { Position = new Vector3(p.X, w, p.Z); Velocity = Vector3.Zero; _fsm.Enter(BodyFlightState.Floating); return; }
        Position = p;
    }

    void Stop(Vector3 at)
    {
        Velocity = Vector3.Zero;
        Position = at;
        _fsm.Enter(BodyFlightState.Grounded);
    }
}
