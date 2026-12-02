using Godot;
using Drycastle.Shooter.Models;
using Drycastle.ShooterCore.Citizens;

namespace Drycastle.Shooter.Citizens;

/// <summary>
/// What every drawn villager shares (the citizens of <see cref="CitizenView"/>, the Footballers of the Soccer event): the hash of a look number, the model and recolour
/// it picks, and the clip library on the model. A look number is the same on every client, so is the body.
/// </summary>
public static class PeasantBody
{
    /// <summary>The number a look's choices (model, recolour, idle clip) are read from.</summary>
    public static uint HashOf(ushort look) => look * 2654435761u;

    /// <summary>The peasant model of a look (<see cref="CitizensConfig.Models"/>).</summary>
    public static CitizenModelDef ModelFor(CitizensConfig cfg, uint hash) => cfg.Models[(int)((hash >> 8) % cfg.Models.Count)];

    public static bool IsFemale(CitizenModelDef def) => def.File.Contains("female");

    /// <summary>The pack's recolour (an atlas under synty/) of a look: 5 palettes in 3 variants.</summary>
    public static string AtlasFor(uint hash) => $"fantasy-characters/textures/PolygonFantasyCharacters_0{1 + (hash >> 12) % 5}_{"ABC"[(int)((hash >> 16) % 3)]}.png";

    /// <summary>Every atlas <see cref="AtlasFor"/> can pick (5 palettes in 3 variants): what a warm-up loads.</summary>
    public static readonly string[] AllAtlases = Enumerable.Range(1, 5).SelectMany(p => "ABC".Select(v => $"fantasy-characters/textures/PolygonFantasyCharacters_0{p}_{v}.png")).ToArray();

    /// <summary>A library of the named pack clips (a name that is not baked is left out; SyntyLib logs it).</summary>
    public static AnimationLibrary Library(IEnumerable<string> names)
    {
        var lib = new AnimationLibrary();
        foreach (var name in names.Distinct())
            if (SyntyLib.Clip(name) is { } clip) lib.AddAnimation(name, clip);
        return lib;
    }

    /// <summary>An AnimationPlayer for <paramref name="lib"/> under the model (its root is "..": the tracks are Skeleton3D:Bone under the model).</summary>
    public static AnimationPlayer Player(Node3D model, AnimationLibrary lib)
    {
        var anim = new AnimationPlayer { Name = "Clips" };
        model.AddChild(anim);
        anim.AddAnimationLibrary("", lib);
        return anim;
    }
}
