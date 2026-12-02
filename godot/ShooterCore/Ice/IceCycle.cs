using Drycastle.ShooterCore.Buildings.Destruction;
using Drycastle.ShooterCore.Fsm;

namespace Drycastle.ShooterCore.Ice;

/// <summary>Where the world's ice is in its year (docs/ice.md): the state of <see cref="IceCycle"/>.</summary>
public enum IcePhase { Open, Freezing, Frozen, Thawing }

/// <summary>
/// The server's clock for the ice: when it snows the water freezes, when the snow stops the ice thaws (docs/ice.md, ADR 0048). Owns the
/// <see cref="StateMachine{TState}"/> of <see cref="IcePhase"/> and drives the <see cref="IceSheet"/> from it: Open has no ice (every cell removed), a new
/// Freezing makes every cell whole at once (the 60 s are the client's fade, <see cref="Fade"/>), Thawing melts it along an <see cref="IceThaw"/>.
/// The thaw's seed is <c>Hash(seed, thaws so far)</c>: the same cycle makes the same thaws.
/// </summary>
public sealed class IceCycle
{
    public static readonly StateMachineSpec<IcePhase> Spec = StateMachineSpec<IcePhase>.Define(
            "Ice.Phase", "The ice of the water bodies over the year: none, fading in while it snows, whole, melting away when the snow stops.", IcePhase.Open)
        .Allow(IcePhase.Open, IcePhase.Freezing)
        .Allow(IcePhase.Freezing, IcePhase.Frozen)
        .Allow(IcePhase.Frozen, IcePhase.Thawing)
        .Allow(IcePhase.Thawing, IcePhase.Open, IcePhase.Freezing)
        .Note(IcePhase.Open, "No ice: every cell removed, the water reads as water. Snow starts the freeze.")
        .Note(IcePhase.Freezing, "Every cell whole again at once (also after a thaw: full restore); the countdown is freeze_fade_s, the client's fade-in. Ends in Frozen even if the snow stops.")
        .Note(IcePhase.Frozen, "Whole (or as carved). Holes stay until it thaws. The snow stopping starts the thaw.")
        .Note(IcePhase.Thawing, "Cells melt along the thaw plan; the countdown is its total time. Snow returning restores everything and goes to Freezing.")
        .Build();

    readonly IceSheet _sheet;
    readonly IceSection _cfg;
    readonly uint _seed;
    readonly StateMachine<IcePhase> _phase = new(Spec);
    int _thaws;

    /// <summary>Starts Open: melts the whole <paramref name="sheet"/>.</summary>
    public IceCycle(IceSheet sheet, IceSection cfg, uint seed)
    {
        _sheet = sheet; _cfg = cfg; _seed = seed;
        sheet.Melt();
    }

    public IcePhase Phase => _phase.Current;
    /// <summary>Seconds in the current phase.</summary>
    public float Elapsed => _phase.Elapsed;
    /// <summary>The plan of the running thaw (Thawing only), else null.</summary>
    public IceThaw? Thaw { get; private set; }
    /// <summary>Thaws started so far: the next one's seed is <see cref="ThawSeed"/> of this.</summary>
    public int Thaws => _thaws;

    /// <summary>How much of the ice shows: 0 Open, 0..1 over <c>freeze_fade_s</c> while Freezing, 1 after.</summary>
    public float Fade => Phase switch
    {
        IcePhase.Open => 0f,
        IcePhase.Freezing => _cfg.FreezeFadeS <= 0 ? 1f : Math.Clamp(_phase.Elapsed / _cfg.FreezeFadeS, 0f, 1f),
        _ => 1f,
    };

    /// <summary>The seed of thaw number <paramref name="thawNo"/> (0 for the first).</summary>
    public uint ThawSeed(int thawNo) => IceThaw.Hash(_seed, (uint)thawNo, 0x1CE);

    /// <summary>
    /// Advances the clock by <paramref name="dt"/> with the weather (<paramref name="snowing"/>), and moves the phase and the cells. Tiles whose cells changed
    /// (a restore: all; a melt: the tiles that lost cells) are added to <paramref name="changedTiles"/>. True when the phase changed.
    /// </summary>
    public bool Update(float dt, bool snowing, List<int>? changedTiles = null)
    {
        var before = Phase;
        _phase.Tick(dt);
        switch (Phase)
        {
            case IcePhase.Open:
                if (snowing) Freeze(changedTiles);
                break;
            case IcePhase.Freezing:
                if (_phase.Expired) _phase.Enter(IcePhase.Frozen);
                break;
            case IcePhase.Frozen:
                if (!snowing)
                {
                    Thaw = IceThaw.Plan(_sheet, ThawSeed(_thaws++), _cfg);
                    _phase.Enter(IcePhase.Thawing, Thaw.TotalMs / 1000f);
                }
                break;
            case IcePhase.Thawing:
                if (snowing) { Freeze(changedTiles); break; }
                if (_phase.Expired)
                {
                    Thaw!.Advance(Thaw.TotalMs, changedTiles); // the last cells, whatever the float clock says
                    Thaw = null;
                    _phase.Enter(IcePhase.Open);
                }
                else Thaw!.Advance((int)(_phase.Elapsed * 1000f), changedTiles);
                break;
        }
        return Phase != before;
    }

    void Freeze(List<int>? changedTiles)
    {
        Thaw = null;
        _sheet.Restore();
        if (changedTiles is not null) for (var t = 0; t < _sheet.Tiles.Count; t++) changedTiles.Add(t);
        _phase.Enter(IcePhase.Freezing, _cfg.FreezeFadeS);
    }
}
