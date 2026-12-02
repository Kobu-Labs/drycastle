using System.Numerics;
using Drycastle.ShooterCore.Movement;

namespace Drycastle.ShooterCore.Wildlife;

/// <summary>What became of a grenade a dog is after this tick: in its mouth (at <see cref="Pos"/>, moving at <see cref="Vel"/>) or not, and whether it was taken just now.</summary>
public readonly record struct FetchStep(bool Held, bool JustTaken, Vector3 Pos, Vector3 Vel);

/// <summary>
/// The Labradors and the grenades (GLOSSARY "Labradorite"): a thrown grenade near a pet whose look fetches (<see cref="AnimalVariant.Fetches"/>) makes it run there (<see cref="AnimalState.Fetch"/>), take it and
/// run off from the thrower with it (<see cref="AnimalState.Flee"/>: a pet flees from nothing else) until it blows up. A grenade that blows up in its mouth leaves labradorite. What the dog is doing is its
/// own state; this only knows which dog is after which grenade. The server's rocket sim calls it for each grenade, each tick; Godot-free.
/// </summary>
public sealed class GrenadeFetch
{
    public const string MineralId = "labradorite";
    /// <summary>A grenade nearer than this (m, flat) is noticed, in the air too.</summary>
    public const float NoticeM = 12f;
    /// <summary>A dog this near (m, flat; more than its turning circle at a run) takes it, if it is no farther than <see cref="TakeUpDownM"/> above or below.</summary>
    public const float TakeM = 1.3f, TakeUpDownM = 1.2f;
    /// <summary>The fuse once the dog has it: long enough to see it run off.</summary>
    public const float CarrySeconds = 2.5f;
    /// <summary>A dog that has not reached the grenade by then gives up (longer than any fuse).</summary>
    public const float GiveUpSeconds = 5f;
    /// <summary>How far behind the server a client draws an animal, seconds (the interpolation delay).</summary>
    public const float DrawnBehindSeconds = 0.1f;

    readonly PetKeeper _pets;
    readonly Dictionary<ushort, (ushort Entity, Animal Dog)> _byGrenade = new();
    readonly List<LivePet> _scratch = new();

    public GrenadeFetch(PetKeeper pets) => _pets = pets;

    /// <summary>One tick of the grenade <paramref name="grenade"/> at <paramref name="at"/>.</summary>
    public FetchStep Step(ushort grenade, Vector3 at, ushort thrower)
    {
        if (DogOf(grenade) is not { } dog)
        {
            if (Nearest(at) is not { } near) return default;
            _byGrenade[grenade] = (near.Entity, near.Pet);
            dog = near.Pet;
            dog.Fetch(at);
        }
        if (dog.State == AnimalState.Flee) return new FetchStep(true, false, dog.DrawnMouth, dog.RunVelocity);
        dog.Fetch(at);
        if (Planar.Flat(dog.Position, at) > TakeM || MathF.Abs(dog.Position.Y - at.Y) > TakeUpDownM) return default;
        dog.RunOff(thrower);
        return new FetchStep(true, true, dog.DrawnMouth, dog.RunVelocity);
    }

    /// <summary>The grenade blows up now (call before the blast hurts anyone): where its labradorite lies when a dog had it, else null. Its dog is free again.</summary>
    public Vector3? BlowUp(ushort grenade)
    {
        var dog = DogOf(grenade);
        _byGrenade.Remove(grenade);
        if (dog?.State == AnimalState.Flee) return dog.Position;
        dog?.StopFetch();
        return null;
    }

    /// <summary>The dog after this grenade; null (and forgotten) once it died, gave up, calmed down, was taken by a Thief or went with the round.</summary>
    Animal? DogOf(ushort grenade)
    {
        if (!_byGrenade.TryGetValue(grenade, out var f)) return null;
        if (_pets.TryGet(f.Entity, out var pet, out _) && ReferenceEquals(pet, f.Dog) && pet.State is (AnimalState.Fetch or AnimalState.Flee)) return f.Dog;
        _byGrenade.Remove(grenade);
        return null;
    }

    LivePet? Nearest(Vector3 at)
    {
        _scratch.Clear();
        _pets.LivePets(_scratch);
        LivePet? best = null;
        var bestM = NoticeM;
        foreach (var p in _scratch)
            if (p.Pet.CanFetch && Planar.Flat(p.Pet.Position, at) is var d && d < bestM) (best, bestM) = (p, d);
        return best;
    }
}
