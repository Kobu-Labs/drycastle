using System.Numerics;
using Xunit;
using Drycastle.ShooterCore.Net;
using Drycastle.ShooterCore.Wildlife;

namespace Drycastle.ShooterCore.Tests.Wildlife;

/// <summary>A Labrador takes a grenade and runs off with it (GLOSSARY "Labradorite").</summary>
public class GrenadeFetchTests
{
    const float Dt = 1f / 30;
    const ushort Grenade = 0x8001, Thrower = 7;

    sealed class Flat : IAnimalWorld
    {
        public float? GroundY(float x, float z) => 0f;
        public Vector3? NearestThreat(Vector3 from, float radius) => null;
        public Vector3? PositionOf(ushort player) => new Vector3(5, 0, 20);
    }

    readonly WorldEntityManager _entities;
    readonly PetKeeper _keeper;
    readonly GrenadeFetch _fetch;

    public GrenadeFetchTests() => (_entities, _keeper, _fetch) = Make("lab");

    static (WorldEntityManager, PetKeeper, GrenadeFetch) Make(string asset)
    {
        var animals = AnimalsFile.Parse("""
            {"version":1,"animals":[{"id":"dog","name":"Dog","model":"a/beagle.glb","hp":35,"flees":false,"one_hit":true,"walk_speed":1.4,"run_speed":6,"turn_rate_deg_per_s":300,
              "flee_radius":5,"wander_radius":8,"hit_box":[0.2,0.5,0.7],"variants":[{"id":"lab","model":"a/lab.glb","fetches":true}]}]}
            """);
        var pets = PetsFile.Parse($$"""
            {"version":1,"group_chance":0,"max_pets":10,"pets_per_group_min":1,"pets_per_group_max":1,"species":[{"id":"dog","weight":1}],
             "poop_min_seconds":1000,"poop_max_seconds":2000,"poop_lifetime_seconds":30,"poop_max_per_group":3,
             "pinned":[{"group":"G-0001","species":"dog","asset":"{{asset}}","count":1}]}
            """).CheckAgainst(animals);
        var types = new WorldEntityRegistry();
        AnimalRules.Register(types); PoopRules.Register(types);
        var entities = new WorldEntityManager(types);
        var keeper = new PetKeeper(pets, animals, entities, 3);
        var pen = new Pen(new[] { (IReadOnlyList<Vector2[]>)new[] { new Vector2[] { new(0, 0), new(10, 0), new(10, 10), new(0, 10) } } });
        Assert.Equal(1, keeper.Populate(new Dictionary<string, Pen> { ["G-0001"] = pen }, new Flat()));
        return (entities, keeper, new GrenadeFetch(keeper));
    }

    Animal Dog => _keeper.Pets.First();

    /// <summary>Ticks until the dog has the grenade, which lies at <paramref name="at"/>.</summary>
    void Take(Vector3 at)
    {
        for (var i = 0; i < 120; i++)
        {
            _entities.Tick(Dt);
            var s = _fetch.Step(Grenade, at, Thrower);
            if (!s.JustTaken) { Assert.False(s.Held); Assert.Equal(AnimalState.Fetch, Dog.State); continue; }
            Assert.True(s.Held);
            return;
        }
        Assert.Fail("never taken");
    }

    [Fact]
    public void ItLeavesItsPenForTheGrenadeRunsOffFromTheThrowerAndLeavesLabradorite()
    {
        Take(new Vector3(5, 0, 13)); // 3 m outside its pen
        Assert.Equal(AnimalState.Flee, Dog.State);
        var from = Dog.Position;
        for (var i = 0; i < 60; i++)
        {
            _entities.Tick(Dt);
            Assert.True(_fetch.Step(Grenade, Vector3.Zero, Thrower) is { Held: true, JustTaken: false });
        }
        Assert.True(Dog.Position.Z < from.Z - 5); // the thrower stands at z 20
        Assert.Equal(Dog.Position, _fetch.BlowUp(Grenade));
    }

    [Fact]
    public void AShotDogDropsTheGrenadeAndLeavesNothing()
    {
        Take(new Vector3(5, 0, 5));
        Dog.OnDamage(1, 9);
        Assert.False(_fetch.Step(Grenade, Vector3.Zero, Thrower).Held);
        Assert.Null(_fetch.BlowUp(Grenade));
    }

    [Fact]
    public void ABlastBeforeItGotThereLeavesNothingAndItStands()
    {
        _fetch.Step(Grenade, Dog.Position + new Vector3(10, 0, 0), Thrower);
        Assert.Equal(AnimalState.Fetch, Dog.State);
        Assert.Null(_fetch.BlowUp(Grenade));
        Assert.Equal(AnimalState.Idle, Dog.State);
    }

    [Fact]
    public void ItMindsNoFarGrenadeAndAnotherBreedMindsNone()
    {
        Assert.False(_fetch.Step(Grenade, Dog.Position + new Vector3(GrenadeFetch.NoticeM + 1, 0, 0), Thrower).Held);
        Assert.NotEqual(AnimalState.Fetch, Dog.State);
        var (_, keeper, fetch) = Make("base");
        Assert.False(fetch.Step(Grenade, keeper.Pets.First().Position, Thrower).Held);
        Assert.NotEqual(AnimalState.Fetch, keeper.Pets.First().State);
    }

    [Fact]
    public void ALookIsWornAsOftenAsItWeighs()
    {
        var def = AnimalsFile.Load(Path.Combine(AppContext.BaseDirectory, "data", "animals.json")).Find("dog")!;
        var rng = new Random(1);
        var n = new int[def.VariantCount];
        for (var i = 0; i < 20000; i++) n[def.PickVariant(rng)]++;
        Assert.InRange(n[0], 480, 780); // 20000 / 32.3 = 619
        Assert.InRange(Enumerable.Range(0, n.Length).Where(def.FetchesOf).Sum(v => n[v]), 120, 260); // 3 * 0.1 * 619 = 186
    }

    [Fact]
    public void ARoundsEndForgetsTheDog()
    {
        Take(new Vector3(5, 0, 5));
        _keeper.Clear();
        Assert.False(_fetch.Step(Grenade, Vector3.Zero, Thrower).Held);
        Assert.Null(_fetch.BlowUp(Grenade));
    }
}
