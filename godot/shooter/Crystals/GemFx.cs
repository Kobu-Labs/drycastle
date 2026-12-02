using Godot;

namespace Drycastle.Shooter.Crystals;

/// <summary>
/// A real-life stone (crystals.md): the crystal rock in the stone's own material and a soft light, no props. Emerald, sapphire, diamond and labradorite are translucent (<c>shaders/crystal_quartz.gdshader</c>), opal is
/// iridescent (<c>shaders/crystal_iridescent.gdshader</c>), agate opaque and banded (<c>shaders/crystal_veined.gdshader</c>). Tunables: data/crystals.json, by id.
/// </summary>
public sealed partial class GemFx : CrystalFx
{
    /// <summary>The stone's mineral id; set before the node enters the tree.</summary>
    public string Gem = "diamond";
    public override string Id => Gem;

    StandardMaterial3D _rock = null!;
    ShaderMaterial _crystal = null!;
    OmniLight3D _light = null!;

    protected override void Build()
    {
        _rock = CrystalAssets.Rock(Colors.White, 0.85f);
        _crystal = Gem switch
        {
            "opal" => new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/crystal_iridescent.gdshader") },
            "agate" => Veined(),
            _ => Quartz(),
        };
        Body.SetSurfaceOverrideMaterial(0, _rock);
        Body.SetSurfaceOverrideMaterial(1, _crystal);
        _light = new OmniLight3D { ShadowEnabled = false };
        AddChild(_light);
    }

    protected override void OnApply()
    {
        _rock.AlbedoColor = P.C("rock_tint", "#4a4e57");
        _rock.Roughness = P.F("rock_roughness", 0.85f);
        if (Gem == "opal")
        {
            _crystal.SetShaderParameter("saturation", P.F("saturation", 0.35f));
            _crystal.SetShaderParameter("shift", P.F("hue_shift", 2.0f));
            _crystal.SetShaderParameter("band", P.F("hue_band", 3.0f));
            _crystal.SetShaderParameter("drift", P.F("hue_drift", 0.02f));
            _crystal.SetShaderParameter("alpha", P.F("crystal_alpha", 0.85f));
            _crystal.SetShaderParameter("glow", P.F("base_glow", 0.2f));
        }
        else if (Gem == "agate") ApplyVeined(_crystal, new[] { "#b5622c", "#e08a4a", "#8a4418" }, "#f2d9b8", 0.6f, 0f, 0.25f, 1f);
        else
        {
            ApplyQuartz(_crystal, new[] { "#ffffff" }, "#ffffff");
            _crystal.SetShaderParameter("glow", P.F("base_glow", 0.3f));
            _crystal.SetShaderParameter("glow_opacity", P.F("glow_opacity", 0.15f));
        }
        _light.LightColor = P.C("light", "#ffffff");
        _light.LightEnergy = P.F("light_energy", 0.5f);
        _light.OmniRange = P.F("light_range", 2.2f);
        _light.Position = At(P.V("light_at", new Vector3(0.5f, 0.7f, 0.5f)));
    }

    protected override void Tick(double dt) { }
}
