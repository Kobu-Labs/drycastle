using Godot;
using Drycastle.Shooter.Citizens;
using Drycastle.Shooter.Models;
using Drycastle.Shooter.Weapons;
using Drycastle.ShooterCore.Citizens;
using Drycastle.ShooterCore.Soccer;

namespace Drycastle.Shooter.Soccer;

/// <summary>
/// A Footballer's body on the client (Soccer event, #509): the same Synty peasant as a citizen's (<see cref="PeasantBody"/>: model and recolour from the look number),
/// with the jersey in the team's kit colour and the pack clips for standing, jogging, running, celebrating, collapsing and dying. No pack clip kicks, so the kick is made
/// here: <see cref="KickSwing"/> swings the right leg over the idle clip for <see cref="KickSwing.Seconds"/>.
/// <para>
/// The kit: the model is one mesh with one atlas, so its jersey cannot be told from its trousers by material. FootballerView marks the jersey's vertices once per model
/// (chest, back and short sleeves, found in the model's rest pose: <see cref="JerseyBottomM"/>..<see cref="JerseyTopM"/> up, <see cref="SleeveM"/> out) in the vertex colour
/// of a copy of the mesh, and <c>footballer_kit.gdshader</c> paints the marked vertices in the kit colour and everything else from the atlas, as a citizen is drawn.
/// A keeper's colour is its team's darker shade (<see cref="SoccerKits"/>).
/// </para>
/// </summary>
public sealed partial class FootballerView : Node3D
{
    /// <summary>The clips of a Footballer (assets-private/synty/anim/baked; the gendered ones take the body's suffix). One table, so a wrong name is fixed in one place.</summary>
    static class Clips
    {
        public static string Idle(string s) => "idle_standing_" + s;
        public static string Hold(string s) => "idle_base_" + s;
        public static string Run(string s) => "run_f_" + s;
        public static string Sprint(string s) => "sprint_f_" + s;
        public static string Kneel(string s) => "kneel_enter_" + s;
        public static string KneelLoop(string s) => "kneel_loop_" + s;
        public const string KnockBegin = "knockdown_begin", KnockLoop = "knockdown_loop", Crying = "emote_sad_crying_masc";
        public static readonly string[] Deaths = { "death_back_sword", "death_left_sword", "death_front_sword" };
        /// <summary>What the winners do: each look plays two of these, one after the other, then stands.</summary>
        public static string[] Cheers(string s) => new[]
        {
            "emote_celebrate_dab_femn", "emote_celebrate_clapping_polite_femn", "emote_sporty_flex_combo_femn", "taunt_shake_fist_" + s, "taunt_laugh_point_" + s, "taunt_menacing_fists_" + s,
        };

        public static IEnumerable<string> All(string s) =>
            new[] { Idle(s), Hold(s), Run(s), Sprint(s), Kneel(s), KneelLoop(s), KnockBegin, KnockLoop, Crying }.Concat(Deaths).Concat(Cheers(s));
    }

    public const string KitShaderPath = "res://shaders/footballer_kit.gdshader";

    /// <summary>Every clip a Footballer of either body can play (what a warm-up loads).</summary>
    public static IEnumerable<string> AllClips => Clips.All("masc").Concat(Clips.All("femn")).Distinct();

    /// <summary>Jogging is the run clip slowed (the clip is about the 4 m/s of a dribble; a jog is 3.2).</summary>
    const float JogScale = 0.8f;
    /// <summary>The jersey in the rest pose (a T-pose, 1.82 m tall, hips at 0.88 m, neck at about 1.5 m): waist up to the neck, across to mid upper arm.</summary>
    public const float JerseyBottomM = 0.98f, JerseyTopM = 1.5f, SleeveM = 0.55f;

    static readonly Dictionary<Mesh, Mesh?> JerseyMeshes = new();
    static readonly Dictionary<(ulong Texture, uint Colour), ShaderMaterial> KitMaterials = new();
    static Shader? _kitShader;

    /// <summary>
    /// Starts reading what the first Footballers need off the main thread: the peasant models, every clip, every atlas (<see cref="SyntyLib.Prefetch"/>). Without it the first
    /// match spawns twelve bodies in one frame and each reads its model, about eighteen clip files and an atlas from disk.
    /// </summary>
    public static void Prefetch(CitizensConfig cfg) => SyntyLib.Prefetch(cfg.Models.Select(m => m.File), AllClips, PeasantBody.AllAtlases);

    /// <summary>
    /// The load-time steps that leave nothing for the first match to build the slow way: the kit shader, each peasant model with its clips, its jersey mesh and kit material (a
    /// throwaway body per model), then the atlases. One step each, so the loading screen keeps drawing. None without a display or the pack.
    /// </summary>
    public static List<(string Name, Action Run)> WarmSteps(CitizensConfig cfg, SoccerKits kits)
    {
        var steps = new List<(string Name, Action Run)>();
        if (!ShotFx.Enabled || cfg.Models.Count == 0) return steps;
        steps.Add(("footballer kit shader", () => _kitShader ??= GD.Load<Shader>(KitShaderPath)));
        foreach (var def in cfg.Models)
        {
            var d = def;
            steps.Add(("footballer " + d.File, () =>
            {
                var h = PeasantBody.HashOf(1);
                var body = new FootballerView(h, PeasantBody.IsFemale(d) ? "femn" : "masc");
                body.Build(d, h, kits.Home);
                body.Free(); // it was never in the tree: only the caches (model, clips, jersey mesh, kit material) stay
            }));
        }
        steps.Add(("footballer atlases", () => { foreach (var a in PeasantBody.AllAtlases) SyntyLib.WarmAtlas(a); }));
        return steps;
    }

    readonly uint _hash;
    readonly string _sex;
    Node3D? _model;
    AnimationPlayer? _anim;
    KickSwing? _kick;
    byte _shown = 255;

    FootballerView(uint hash, string sex) { _hash = hash; _sex = sex; }

    /// <summary>The body of a look in the kit <paramref name="jerseyHex"/> (#rrggbb). Without a display (or without the pack) it is an empty node.</summary>
    public static FootballerView Make(CitizensConfig cfg, ushort look, string jerseyHex)
    {
        var h = PeasantBody.HashOf(look);
        var def = PeasantBody.ModelFor(cfg, h);
        var v = new FootballerView(h, PeasantBody.IsFemale(def) ? "femn" : "masc");
        v.Build(def, h, jerseyHex);
        return v;
    }

    void Build(CitizenModelDef def, uint h, string jerseyHex)
    {
        _model = SyntyLib.Instance(def.File, PeasantBody.AtlasFor(h));
        if (_model == null) return;
        _model.RotationDegrees = new Vector3(0, 180, 0); // the pack faces +Z, an entity's forward is -Z
        AddChild(_model);
        Dress(_model, Color.FromHtml(jerseyHex));
        _anim = PeasantBody.Player(_model, PeasantBody.Library(Clips.All(_sex)));
        if (_model.FindChildren("*", "Skeleton3D", true, false).FirstOrDefault() is Skeleton3D skeleton)
        {
            _kick = new KickSwing { Name = "Kick", Influence = 1 };
            skeleton.AddChild(_kick);
        }
    }

    // ---- the kit ----

    /// <summary>Puts the kit shader on every mesh of the model, over the atlas the model came with.</summary>
    static void Dress(Node3D model, Color jersey)
    {
        _kitShader ??= GD.Load<Shader>(KitShaderPath);
        if (_kitShader == null) return;
        foreach (var mi in model.FindChildren("*", "MeshInstance3D", true, false).OfType<MeshInstance3D>())
        {
            if (mi.MaterialOverride is not StandardMaterial3D { AlbedoTexture: { } atlas } || mi.Mesh == null) continue;
            if (JerseyMesh(mi.Mesh) is not { } marked) continue; // no kit rather than a wholly painted body
            mi.Mesh = marked;
            var key = (atlas.GetInstanceId(), jersey.ToRgba32());
            if (!KitMaterials.TryGetValue(key, out var mat))
            {
                mat = new ShaderMaterial { Shader = _kitShader };
                mat.SetShaderParameter("atlas", atlas);
                mat.SetShaderParameter("kit", jersey);
                KitMaterials[key] = mat;
            }
            mi.MaterialOverride = mat;
        }
    }

    /// <summary>A copy of the mesh whose vertex colour is red on the jersey's vertices and black elsewhere (made once per mesh); null when it cannot be made.</summary>
    static Mesh? JerseyMesh(Mesh src)
    {
        if (JerseyMeshes.TryGetValue(src, out var done)) return done;
        if (src is not ArrayMesh from) return JerseyMeshes[src] = null;
        try
        {
            var mesh = new ArrayMesh();
            for (var s = 0; s < from.GetSurfaceCount(); s++)
            {
                var arrays = from.SurfaceGetArrays(s);
                var verts = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var colours = new Color[verts.Length];
                for (var i = 0; i < verts.Length; i++)
                {
                    var v = verts[i];
                    var jersey = v.Y >= JerseyBottomM && v.Y < JerseyTopM && Mathf.Abs(v.X) < SleeveM;
                    colours[i] = new Color(jersey ? 1f : 0f, 0f, 0f);
                }
                arrays[(int)Mesh.ArrayType.Color] = colours;
                for (var c = 0; c < 4; c++) arrays[(int)Mesh.ArrayType.Custom0 + c] = default; // some looks carry custom channels (a third and fourth UV set); a copy without them is a drawable mesh, and the format flags below do not declare them
                var flags = from.SurfaceGetFormat(s) & Mesh.ArrayFormat.FlagUse8BoneWeights; // the bones array has 8 per vertex when it says so
                mesh.AddSurfaceFromArrays(from.SurfaceGetPrimitiveType(s), arrays, null, null, flags);
            }
            return JerseyMeshes[src] = mesh;
        }
        catch (Exception e)
        {
            GD.PrintErr($"footballer: no jersey mesh ({e.Message}); Footballers are drawn without a kit colour");
            return JerseyMeshes[src] = null;
        }
    }

    // ---- what it does ----

    /// <summary>Shows what the Footballer is doing. A body that is already collapsed or dead when first seen takes its final pose at once.</summary>
    public void Show(FootballerState state)
    {
        if ((byte)state == _shown) return;
        var first = _shown == 255;
        _shown = (byte)state;
        if (_model == null || _anim == null) return;
        var blend = first ? 0.0 : 0.2;
        _anim.ClearQueue(); // a sequence of the last state does not play on
        switch (state)
        {
            case FootballerState.Jogging: Play(Clips.Run(_sex), blend, JogScale); break;
            case FootballerState.Dribbling: Play(Clips.Run(_sex), blend); break;
            case FootballerState.Running: Play(Clips.Sprint(_sex), blend); break;
            case FootballerState.Kicking:
                Play(Clips.Idle(_sex), 0.1);
                _kick?.Start();
                break;
            case FootballerState.Holding: Play(Clips.Hold(_sex), blend); break;
            case FootballerState.Celebrating:
                var cheers = Clips.Cheers(_sex).Where(c => _anim.HasAnimation(c)).ToArray();
                if (cheers.Length == 0) { Play(Clips.Idle(_sex), blend); break; }
                Sequence(blend, cheers[(int)((_hash >> 4) % (uint)cheers.Length)], cheers[(int)((_hash >> 9) % (uint)cheers.Length)], Clips.Idle(_sex));
                break;
            case FootballerState.Collapsed:
                var down = ((_hash >> 6) % 3) switch
                {
                    0 => new[] { Clips.KnockBegin, Clips.KnockLoop },
                    1 => new[] { Clips.Kneel(_sex), Clips.KneelLoop(_sex) },
                    _ => new[] { Clips.Crying, Clips.KneelLoop(_sex) },
                };
                if (first) Play(down[^1], 0); // joined late: already down
                else Sequence(blend, down);
                break;
            case FootballerState.Dead:
                var death = Clips.Deaths[(int)((_hash >> 24) % (uint)Clips.Deaths.Length)];
                Play(death, blend);
                if (first && _anim.HasAnimation(death)) _anim.Seek(_anim.GetAnimation(death).Length, true);
                break;
            default: Play(Clips.Idle(_sex), blend); break;
        }
    }

    /// <summary>The clips one after another (a name that is not baked is skipped); the last one stays.</summary>
    void Sequence(double blend, params string[] clips)
    {
        var have = clips.Where(c => _anim!.HasAnimation(c)).ToArray();
        if (have.Length == 0) return;
        _anim!.Play(have[0], blend);
        for (var i = 1; i < have.Length; i++) _anim.Queue(have[i]);
    }

    void Play(string clip, double blend, float speed = 1f)
    {
        if (_anim!.HasAnimation(clip)) _anim.Play(clip, blend, speed);
    }
}

/// <summary>
/// A kick, laid over whatever clip plays (no pack clip kicks): the right thigh swings back with the knee bent, through to the front, and back to rest in
/// <see cref="Seconds"/> (the Footballer's Kicking state lasts as long: <c>kick_seconds</c> of soccer.json). Skeleton space: the character faces +Z, y is up, so a turn
/// about the left-right axis by a negative angle carries a leg forward.
/// </summary>
public sealed partial class KickSwing : SkeletonModifier3D
{
    public const float Seconds = 0.35f;

    /// <summary>The swing: time (0..1), thigh angle and extra shin angle (radians, positive = backwards). Wind-up, strike, follow-through back to rest.</summary>
    static readonly (float T, float Thigh, float Shin)[] Keys = { (0f, 0f, 0f), (0.4f, 0.55f, 1.0f), (0.62f, -1.05f, 0.05f), (1f, 0f, 0f) };

    float _t = 1;

    public void Start() => _t = 0;

    public override void _ProcessModificationWithDelta(double delta)
    {
        if (_t >= 1) return;
        _t = Mathf.Min(1f, _t + (float)delta / Seconds);
        var s = GetSkeleton();
        if (s == null) return;
        var i = 1;
        while (i < Keys.Length - 1 && _t > Keys[i].T) i++;
        var (a, b) = (Keys[i - 1], Keys[i]);
        var u = Mathf.SmoothStep(0f, 1f, Mathf.Clamp((_t - a.T) / (b.T - a.T), 0f, 1f));
        Turn(s, s.FindBone("UpperLeg_R"), Mathf.Lerp(a.Thigh, b.Thigh, u));
        Turn(s, s.FindBone("LowerLeg_R"), Mathf.Lerp(a.Shin, b.Shin, u));
    }

    /// <summary>Turns a bone about its own joint round the skeleton's left-right axis.</summary>
    static void Turn(Skeleton3D s, int bone, float angle)
    {
        if (bone < 0) return;
        var g = s.GetBoneGlobalPose(bone);
        g.Basis = new Basis(Vector3.Right, angle) * g.Basis;
        s.SetBoneGlobalPose(bone, g);
    }
}
