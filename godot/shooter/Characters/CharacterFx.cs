using Godot;
using Drycastle.Shooter.Models;
using Drycastle.Shooter.Net.Client.Gear;
using Drycastle.Shooter.Weapons;
using Drycastle.ShooterCore.Diagnostics;
using Drycastle.ShooterCore.Items;
using Drycastle.ShooterCore.Movement;
using Drycastle.ShooterCore.Waters;
using Drycastle.ShooterCore.Weapons;
using Drycastle.ShooterCore.Camo;

namespace Drycastle.Shooter.Characters;

/// <summary>
/// A remote player's body: one of the animated character models listed in camo.json <c>bodies</c> (one shared 23-bone rig with Idle, Walk,
/// Run, Death and melee clips), holding its weapon in the right fist. While armed the arms are posed on the weapon by
/// <see cref="ArmsReadyPose"/> over whatever clip plays. Falls back to the capsule when the model is missing (headless runs).
/// The look (body, skin tone, headgear, suit, foliage, face paint) is applied by <see cref="SetCamo"/>, see CharacterView.Camo.cs.
/// </summary>
public sealed partial class CharacterView : Node3D
{
    /// <summary>The model worn until a look arrives: the first body of camo.json (the default look).</summary>
    public const string DefaultModel = "animated-characters/soldier-male.glb";
    /// <summary>The model is 3.147 units tall as authored (measured, see <see cref="PlayerHitBox"/>); scaled to the 1.8 m stand height so the drawn body matches the hit volume.</summary>
    const float Scale = PlayerHitBox.DrawScale;
    AnimationPlayer? _anim;
    Node3D? _model;
    Skeleton3D? _skeleton;
    MeshInstance3D? _mesh;
    string _modelPath = "";
    Stance _stance;
    bool _swim;
    BoneAttachment3D? _hand;
    Node3D? _grip;
    ArmsReadyPose? _arms;
    RagdollFlail? _flail;
    /// <summary>A thrown body (the ragdoll): the limbs flail over a neutral clip instead of the death clip playing.</summary>
    bool _ragdoll;
    float _flailAmount;
    bool _flailFrozen;
    Node3D? _aim;
    bool _aimed, _shooting;
    bool _armsOn; // what _arms.Active was last set to: set only on a change (an engine call per remote a frame otherwise)
    float _fireTimer;
    /// <summary>Flash the muzzle on every animated shot. Off for real remote players (the server's shot events flash them); on for the pose demo.</summary>
    public bool FlashOnShot;
    Node3D? _held;
    string _heldId = "";
    string _playing = "";
    string _lastWeapon = "";
    bool _lastFiring, _lastDead;
    float _lastSpeed;
    /// <summary>
    /// Steps the clip and the skeleton by hand at <see cref="FarUpdate"/>'s rate instead of every frame (far or off-screen remote players, #449).
    /// Off (the default) leaves the engine to drive them every frame: the own body, the menu preview and the model shots.
    /// </summary>
    public bool ThrottleFar;
    /// <summary>The skeleton the manual stepping was set up on (a new body has its own), the time since the last step, and whether a settled corpse stands still for good (<see cref="Freeze"/>).</summary>
    Skeleton3D? _steppedSkeleton;
    float _sinceStep = GD.Randf() * 0.1f; // spreads the characters over the frames
    bool _frozen;
    public bool HasModel { get; private set; }

    bool _shadowOnly;
    /// <summary>
    /// The camera does not draw this figure, it only casts its shadow (the local player's own body, on foot or in the cockpit view). Kept for whatever is put on it
    /// later (another body, worn Items, the camouflage's tufts, the weapon in the hand). One way: a figure that is to be seen again is made anew.
    /// </summary>
    public bool ShadowOnly { get => _shadowOnly; set { _shadowOnly = value; if (value && _eyes != null && GodotObject.IsInstanceValid(_eyes)) _eyes.Visible = false; KeepShadowOnly(this); } }

    /// <summary>Under <see cref="ShadowOnly"/>, every mesh under <paramref name="n"/> that casts a shadow keeps only that.</summary>
    void KeepShadowOnly(Node? n)
    {
        if (!_shadowOnly || n == null) return;
        if (n is GeometryInstance3D g && g.CastShadow != GeometryInstance3D.ShadowCastingSetting.Off) g.CastShadow = GeometryInstance3D.ShadowCastingSetting.ShadowsOnly;
        foreach (var c in n.GetChildren()) KeepShadowOnly(c);
    }
    public string CurrentAnim => _playing;

    public static CharacterView Make()
    {
        var v = new CharacterView();
        v.Build(DefaultModel);
        return v;
    }

    /// <summary>A view built straight on <paramref name="model"/> (the body of the look it is about to wear: <see cref="ModelFor"/>), so <see cref="SetCamo"/> has no second body to build. The default body when the model is missing.</summary>
    public static CharacterView Make(string model)
    {
        var v = new CharacterView();
        if (!v.Build(model) && model != DefaultModel) v.Build(DefaultModel);
        return v;
    }

    /// <summary>The body model a look wears: its camo.json body, or the default body when the look or the data is missing or rejected.</summary>
    public static string ModelFor(CamoSpec? look, CamoFile? data) =>
        look != null && data != null && look.Validate(data) == null ? data.Bodies[look.Body].Model : DefaultModel;

    /// <summary>The model of the body now worn (see <see cref="ModelFor"/>), "" before one is built.</summary>
    public string ModelPath => _modelPath;

    /// <summary>The first AnimationPlayer, Skeleton3D and MeshInstance3D under <paramref name="root"/> (depth first, the order FindChildren gives), found in one walk.</summary>
    static (AnimationPlayer? Anim, Skeleton3D? Skeleton, MeshInstance3D? Mesh) FindParts(Node root)
    {
        AnimationPlayer? anim = null; Skeleton3D? skeleton = null; MeshInstance3D? mesh = null;
        var todo = new Stack<Node>();
        for (var i = root.GetChildCount() - 1; i >= 0; i--) todo.Push(root.GetChild(i));
        while (todo.Count > 0 && (anim == null || skeleton == null || mesh == null))
        {
            var n = todo.Pop();
            if (anim == null && n is AnimationPlayer a) anim = a;
            else if (skeleton == null && n is Skeleton3D sk) skeleton = sk;
            else if (mesh == null && n is MeshInstance3D mi) mesh = mi;
            for (var i = n.GetChildCount() - 1; i >= 0; i--) todo.Push(n.GetChild(i));
        }
        return (anim, skeleton, mesh);
    }

    /// <summary>
    /// Puts a finished corpse view back to a fresh one, for the pool (<see cref="NetClient"/> keeps the views of gone corpses): thawed, nothing worn or held, no ragdoll,
    /// upright, the look cleared (<see cref="SetCamo"/> draws the next one), the clip back at Idle.
    /// </summary>
    public void ResetForReuse()
    {
        Thaw();
        _binoculars = null;
        _stance = Stance.Stand; _swim = false;
        ApplyPose();
        SetRagdoll(false);
        SetWeapon("");
        SetAimed(false);
        for (var i = 0; i < _worn.Length; i++) { _worn[i] = null; BuildWorn((EquipSlot)i); } // no ReapplyCamo: the look is cleared next
        ClearCamo();
        _playing = "";
        Play("Idle", 0);
        Apply(0f, false, false, "");
    }

    /// <summary>Loads <paramref name="path"/> as the body, replacing the current one. Keeps the stance, swim pose, weapon and animation. False (nothing changed) when the model is missing.</summary>
    bool Build(string path)
    {
        var m = ModelLib.Instance(path);
        if (m == null)
        {
            if (_model == null)
                AddChild(new MeshInstance3D { Mesh = new CapsuleMesh { Radius = MoveConsts.CapsuleRadius, Height = MoveConsts.CapsuleHeight }, Position = new Vector3(0, MoveConsts.CapsuleHeight / 2, 0) });
            return false;
        }
        _held?.QueueFree();
        _held = null;
        _heldId = "";
        ClearCamo();
        Array.Clear(_wornNodes); // they hang on the old skeleton, which goes with the old model
        DropHigh(true); // so do the eyes and the cigarette; the light and the smoke are the view's own and are made again for the new body
        _model?.QueueFree();
        _modelPath = path;
        HasModel = true;
        _model = m;
        m.Scale = Vector3.One * Scale;
        AddChild(m);
        (_anim, _skeleton, _mesh) = FindParts(m);
        if (_anim != null)
            foreach (var n in new[] { "Idle", "Walk", "Run", "Walk_Carry", "Run_Carry" })
                if (_anim.HasAnimation(n)) _anim.GetAnimation(n).LoopMode = Animation.LoopModeEnum.Linear;
        _hand = null; _grip = null; _arms = null; _aim = null; _aimed = false; _armsOn = false; _look = null;
        if (_skeleton != null && _mesh?.Skin != null)
        {
            PrepareMesh(_mesh, path);
            _look = LookPose.Create(_skeleton);
            if (_look != null) _skeleton.AddChild(_look); // before the arms: a rider's look moves the body, the weapon's hands follow
            BuildHandSlot(_skeleton, _mesh.Skin);
            BuildEyes(_skeleton, _mesh);
            BuildCigarette(); // a high figure's (CharacterView.High.cs)
            RebuildWorn(); // what is worn goes on the new body
        }
        _flail = _skeleton != null ? RagdollFlail.Create(_skeleton) : null;
        if (_flail != null) { _skeleton!.AddChild(_flail); ApplyFlail(); }
        _playing = "";
        _frozen = false; _steppedSkeleton = null; SetProcess(true);
        ApplyPose();
        Apply(_lastSpeed, _lastFiring, _lastDead, _lastWeapon);
        KeepShadowOnly(this);
        return true;
    }

    /// <summary>The right fist carries the weapon; a pivot turns the weapon's barrel (-Z) along the forearm with the weapon's up on the character's up.</summary>
    void BuildHandSlot(Skeleton3D sk, Skin skin)
    {
        var bind = BindPoses(sk, skin);
        var fist = sk.FindBone("Fist.R");
        var lower = sk.FindBone("LowerArm.R");
        if (fist < 0 || lower < 0 || !bind.ContainsKey(fist) || !bind.ContainsKey(lower)) return;
        _hand = new BoneAttachment3D { Name = "HandSlot", BoneName = "Fist.R" };
        sk.AddChild(_hand);
        // in the T-pose the right forearm runs along -X; the weapon's barrel must follow it and its up stay up
        var arm = (bind[fist].Origin - bind[lower].Origin).Normalized();
        var z = -arm;
        var y = Vector3.Up;
        var x = y.Cross(z).Normalized();
        var weapon = new Basis(x, y, z).Orthonormalized();
        _grip = new Node3D { Name = "Grip", Transform = new Transform3D(bind[fist].Basis.Inverse() * weapon, new Vector3(0, 0.1f, 0)) };
        _hand.AddChild(_grip);
        _arms = ArmsReadyPose.Create(sk, bind, 1f / Scale);
        if (_arms != null)
        {
            _aim = new Node3D { Name = "Aim" };
            sk.AddChild(_aim);
            _arms.Aim = _aim;
            sk.AddChild(_arms);
        }
    }

    /// <summary>The bind-pose (T-pose) global transform of every skinned bone, by bone index.</summary>
    static Dictionary<int, Transform3D> BindPoses(Skeleton3D sk, Skin skin)
    {
        var d = new Dictionary<int, Transform3D>();
        for (var i = 0; i < skin.GetBindCount(); i++)
        {
            var bone = skin.GetBindBone(i);
            if (bone < 0) bone = sk.FindBone(skin.GetBindName(i));
            if (bone >= 0) d[bone] = skin.GetBindPose(i).AffineInverse();
        }
        return d;
    }

    /// <summary>
    /// Remote stance pose, matching the hit volume (<see cref="HitMath.Axis"/>). Prone rolls the figure onto its front, rests it on the
    /// ground and centres it on the snapshot position. Crouch squashes the figure to the crouch height (no crouch animation exists).
    /// Stand is upright.
    /// </summary>
    public void SetStance(Stance stance)
    {
        if (stance == _stance) return;
        _stance = stance;
        ApplyPose();
    }

    /// <summary>
    /// How far up or down the held weapon points, radians (a rider aiming from a vehicle seat); 0 puts it level again, as everyone on foot holds it.
    /// </summary>
    public void SetAimPitch(float pitch)
    {
        if (_arms != null) _arms.Pitch = Mathf.Clamp(pitch, -1.1f, 1.1f);
    }

    LookPose? _look;

    /// <summary>
    /// Where a rider on a fixed seat looks (ADR 0026): the upper body's twist, the head's turn and its pitch, radians against the hips. All zero (everyone
    /// on foot) leaves the clip as it is.
    /// </summary>
    public void SetLook(float torsoYaw, float headYaw, float pitch) => _look?.Set(torsoYaw, headYaw, pitch);

    /// <summary>Swimming pose: the body leans forward (<see cref="UnderwaterFx.SwimLeanDegrees"/>) and moves at the slow walk; stands up again when not swimming.</summary>
    public void SetSwim(bool swimming)
    {
        if (swimming == _swim) return;
        _swim = swimming;
        ApplyPose();
    }

    /// <summary>Places the model for the current stance and swim state. The glTF characters face +Z, the game's forward is -Z, hence the 180 degrees.</summary>
    void ApplyPose()
    {
        if (_model == null) return;
        var prone = _stance == Stance.Prone;
        _model.RotationDegrees = new Vector3(_swim ? UnderwaterFx.SwimLeanDegrees : prone ? 90 : 0, 180, 0);
        _model.Position = prone ? new Vector3(0, PlayerHitBox.ProneDrawLift, PlayerHitBox.ProneCentreShift) : Vector3.Zero;
        var squash = _stance == Stance.Crouch ? MovementStep.CapsuleHeight(Stance.Crouch) / PlayerHitBox.StandHeight : 1f;
        _model.Scale = new Vector3(Scale, Scale * squash, Scale);
        if (_anim != null) _anim.SpeedScale = _swim ? 0.5f : 1f;
    }

    /// <summary>A corpse (ticket #130): the death pose, held at its last frame, with the weapon it carries in the hand. <see cref="Apply"/> hides weapons while dead, so corpses use this.</summary>
    public void ShowCorpse(string weaponId)
    {
        Thaw();
        SetWeapon(weaponId);
        SetAimed(false);
        Play("Death", 0);
        if (_anim != null && _anim.HasAnimation("Death")) _anim.Seek(_anim.GetAnimation("Death").Length, true);
    }

    /// <summary>
    /// A thrown body (ticket: the ragdoll): the limbs flail by <paramref name="amount"/> (0..1) over a neutral clip, frozen once it lies still, with the
    /// weapon it carries. Off again with <c>on = false</c> (the death clip or the normal clips play).
    /// </summary>
    public void SetRagdoll(bool on, float amount = 0, bool frozen = false)
    {
        if (!frozen || !on) Thaw();
        _ragdoll = on; _flailAmount = on ? amount : 0; _flailFrozen = frozen;
        ApplyFlail();
        if (on) Play("Idle", 0);
    }

    void ApplyFlail()
    {
        if (_flail == null) return;
        _flail.Amount = _flailAmount;
        _flail.Frozen = _flailFrozen;
    }

    /// <summary>A thrown corpse: the weapon it carries in the hand and the limbs flailing (<see cref="SetRagdoll"/> drives them). <see cref="ShowCorpse"/> is for a body that fell where it stood.</summary>
    public void ShowThrown(string weaponId)
    {
        Thaw();
        SetWeapon(weaponId);
        SetAimed(false);
        SetRagdoll(true, _flailAmount, _flailFrozen);
    }

    /// <summary>What <see cref="SetWeapon"/> holds for a pair of binoculars: this and the pair's item id, not a weapon id.</summary>
    const string BinocularsHeld = "#binoculars:";
    ItemDef? _binoculars;

    /// <summary>
    /// The player holds <paramref name="pair"/> at the face (GLOSSARY "Binoculars"; null: none): from the next <see cref="Apply"/> the pair replaces the
    /// weapon in the hands, both raised to the eyes, until it is set back. A dead body holds nothing.
    /// </summary>
    public void SetBinoculars(ItemDef? pair) => _binoculars = pair;

    /// <summary>How wide a held pair is drawn, metres: the width of the soldier's face under the helmet, readable from a few metres (real binoculars are about 17 cm).</summary>
    const float BinocularsWidth = 0.28f;

    /// <summary>
    /// The pair a character holds: the item's own model (items.json; the standard pair and the hunting pair differ), drawn <see cref="BinocularsWidth"/>
    /// wide, or two light barrels when the model is not there. Its origin is the middle of the eyepiece end and it reaches away along -Z, so
    /// <see cref="ArmsReadyPose"/> places the eyepieces at the eyes whatever the pair's length.
    /// </summary>
    static Node3D MakeBinoculars(ItemDef? pair)
    {
        var root = new Node3D { Name = "Binoculars" };
        if (pair is { Model: not "" } && ItemModels.Instance(pair) is { } model && ItemModels.Bounds(model, Transform3D.Identity, true) is { } box && box.Size.X > 0.001f)
        {
            // the packs' pairs face +Z (eyepieces at -Z), the hands hold things facing -Z: turned round, with the middle of the eyepiece end on the origin
            var s = BinocularsWidth / box.Size.X;
            var c = box.GetCenter();
            model.Transform = new Transform3D(new Basis(Vector3.Up, Mathf.Pi).Scaled(Vector3.One * s), new Vector3(c.X, -c.Y, box.Position.Z) * s);
            root.AddChild(model);
            return root;
        }
        var light = new StandardMaterial3D { AlbedoColor = new Color(0.62f, 0.55f, 0.42f), Roughness = 0.8f };
        foreach (var x in new[] { -0.085f, 0.085f })
            root.AddChild(new MeshInstance3D
            {
                Mesh = new CylinderMesh { TopRadius = 0.05f, BottomRadius = 0.062f, Height = 0.26f, RadialSegments = 12 },
                MaterialOverride = light, Position = new Vector3(x, 0, -0.13f), Rotation = new Vector3(Mathf.Pi / 2, 0, 0),
            });
        return root;
    }

    /// <summary>Update from snapshot state: horizontal speed (m/s), whether it fired in the last moments, dead, and the weapon id it holds.</summary>
    public void Apply(float speed, bool firing, bool dead, string weaponId)
    {
        if (_binoculars != null && !dead) { weaponId = BinocularsHeld + _binoculars.Id; firing = false; }
        if (_arms != null) _arms.Binoculars = weaponId.StartsWith(BinocularsHeld, StringComparison.Ordinal);
        _lastSpeed = speed; _lastFiring = firing; _lastDead = dead; _lastWeapon = weaponId;
        SetWeapon(dead ? "" : weaponId);
        if (!HasModel) return;
        var knife = weaponId == "knife";
        var swing = firing && knife && !dead && !_ragdoll;
        var armed = !dead && !_ragdoll && weaponId != "" && !swing; // a ragdoll holds its weapon in the fist, not aimed
        var twoHanded = weaponId is not ("pistol" or "glock17" or "deagle" or "knife"); // pistols are one-handed, every long gun is two-handed
        if (_arms != null) _arms.TwoHanded = twoHanded;
        SetAimed(armed);
        _shooting = armed && firing;
        Play(_ragdoll ? "Idle" // loose limbs over a neutral clip (a thrown corpse, a player in the Bigfoot's hand)
            : dead ? "Death"
            : swing ? "SwordSlash"
            : _swim ? (speed > 0.6f ? "Walk" : "Idle") // no swim clip in the rig: the slow walk, see SetSwim
            : speed > 6.2f ? "Run" : speed > 0.6f ? "Walk" : "Idle");
    }

    /// <summary>While a gun is firing the weapon kicks about every 0.11 s (a steady automatic rate; the real shots arrive as events, this is the pose only).</summary>
    public override void _Process(double delta)
    {
        if (ThrottleFar && !_frozen) { var pt = ClientProf.Begin(); StepFar((float)delta); ClientProf.End(ClientProf.S.Anim, pt); }
        HighFrame(); // the light and the smoke of a high figure follow its cigarette
        if (!_shooting || _arms == null) { _fireTimer = 0; return; }
        _fireTimer -= (float)delta;
        if (_fireTimer > 0) return;
        _fireTimer = 0.11f;
        _arms.Kick();
        if (FlashOnShot) Flash();
    }

    /// <summary>Takes the clip and the skeleton's modifiers off the engine's every-frame update, so <see cref="StepNow"/> is the only thing that moves the pose.</summary>
    void TakeOverStepping()
    {
        if (_steppedSkeleton == _skeleton) return;
        _steppedSkeleton = _skeleton;
        if (_anim != null) _anim.CallbackModeProcess = AnimationMixer.AnimationCallbackModeProcess.Manual;
        if (_skeleton != null) _skeleton.ModifierCallbackModeProcess = Skeleton3D.ModifierCallbackModeProcessEnum.Manual;
    }

    /// <summary>Advances the clip and then the modifiers (the arms, the look, the flail) by <paramref name="dt"/>, the same order the engine runs them in.</summary>
    void StepNow(float dt)
    {
        _anim?.Advance(dt);
        _skeleton?.Advance(dt);
    }

    void StepFar(float delta)
    {
        TakeOverStepping();
        _sinceStep += delta;
        if (_sinceStep < FarUpdate.Interval(this, GlobalPosition, PlayerHitBox.StandHeight)) return;
        StepNow(_sinceStep);
        _sinceStep = 0f;
    }

    /// <summary>
    /// A corpse that has settled (the death pose held, or the ragdoll at rest, #450): poses it once more and stops every update of it, clip,
    /// skeleton and view, until something changes it (<see cref="ShowCorpse"/>, <see cref="ShowThrown"/>, <see cref="SetRagdoll"/>, a new body).
    /// </summary>
    public void Freeze()
    {
        if (_frozen || _skeleton == null) return;
        TakeOverStepping();
        StepNow(0f);
        _frozen = true;
        SetProcess(false);
    }

    void Thaw()
    {
        if (!_frozen) return;
        _frozen = false;
        SetProcess(true);
        if (ThrottleFar || _steppedSkeleton == null) return;
        _steppedSkeleton = null; // a corpse back to the engine's every-frame update
        if (_anim != null) _anim.CallbackModeProcess = AnimationMixer.AnimationCallbackModeProcess.Idle;
        if (_skeleton != null) _skeleton.ModifierCallbackModeProcess = Skeleton3D.ModifierCallbackModeProcessEnum.Idle;
    }

    /// <summary>Armed and posed: the weapon hangs on the aim node and the arms are posed onto it. Otherwise it sits in the right fist and the clip plays as it is.</summary>
    void SetAimed(bool aimed)
    {
        if (_arms == null || _aim == null) return;
        if (aimed != _armsOn) { _armsOn = aimed; _arms.Active = aimed; }
        if (aimed == _aimed) return;
        _aimed = aimed;
        if (_held != null && GodotObject.IsInstanceValid(_held)) _held.Reparent(WeaponParent(), false);
    }

    Node3D? WeaponParent() => _aimed ? _aim : _grip;

    void Play(string anim, double blend = 0.12)
    {
        if (_anim == null || anim == _playing || !_anim.HasAnimation(anim)) return;
        _playing = anim;
        _anim.Play(anim, blend);
    }

    /// <summary>Barrel tip of the held weapon in world space, or null when nothing is held.</summary>
    public Vector3? MuzzlePosition => _held != null && GodotObject.IsInstanceValid(_held) && _held.IsInsideTree() && HeldMuzzle() is { } m && m.IsInsideTree() ? m.GlobalPosition : null;

    Node3D? _muzzleOf, _muzzle; // the held weapon the cached muzzle and its flash belong to
    MuzzleFlash? _muzzleFlash;

    /// <summary>The held weapon's Muzzle marker, looked up by name once per held weapon (not per shot); a weapon without one is looked up again next time.</summary>
    Node3D? HeldMuzzle()
    {
        if (_held == null || !GodotObject.IsInstanceValid(_held)) return null;
        if (!ReferenceEquals(_muzzleOf, _held) || _muzzle == null || !GodotObject.IsInstanceValid(_muzzle))
        {
            _muzzleOf = _held;
            _muzzle = _held.GetNodeOrNull<Node3D>("Muzzle");
            _muzzleFlash = _muzzle?.GetNodeOrNull<MuzzleFlash>("Flash");
        }
        return _muzzle;
    }

    /// <summary>Flash the held weapon's muzzle.</summary>
    public void Flash(float scale = 1f)
    {
        if (HeldMuzzle() == null) return;
        if (_muzzleFlash == null || !GodotObject.IsInstanceValid(_muzzleFlash)) _muzzleFlash = _muzzle!.GetNodeOrNull<MuzzleFlash>("Flash");
        _muzzleFlash?.Flash(scale);
    }

    void SetWeapon(string id)
    {
        if (id == _heldId || WeaponParent() == null) return;
        _heldId = id;
        _held?.QueueFree();
        _held = id == "" ? null : id.StartsWith(BinocularsHeld, StringComparison.Ordinal) ? MakeBinoculars(_binoculars) : WeaponFx.Make(id);
        if (_held == null) return;
        // the weapon is built in metres and the rig is scaled by Scale
        _held.Scale = Vector3.One / Scale;
        WeaponParent()!.AddChild(_held);
        KeepShadowOnly(_held);
    }
}
