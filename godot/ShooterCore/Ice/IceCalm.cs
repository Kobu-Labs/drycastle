using Drycastle.ShooterCore.Fsm;
using Drycastle.ShooterCore.Waters;

namespace Drycastle.ShooterCore.Ice;

/// <summary>
/// How calm each water body's waves are while it wears ice (docs/ice.md, #513, anti-flicker): 1 is open water, 0 is a flat sheet. A body with an intact cell, or any
/// body with ice tiles while the sheet is Freezing (the first cells are about to grow), eases to 0; once its last cell has melted it eases back. The waves'
/// crests (up to 16 cm) must never rise through the slab's top (10 cm over the surface), and the water in a hole stays still. The client feeds the result to
/// <c>WaterPalettes.SetCalm</c>. Pure: it reads the sheet and the phase, and keeps one float a body.
/// </summary>
public sealed class IceCalm
{
    /// <summary>Seconds from open waves to flat, or back.</summary>
    public const float EaseSeconds = 1.5f;

    readonly IceSheet _sheet;
    readonly WaterBody[] _bodies;
    readonly bool[] _hasTiles;
    readonly int[] _intact;
    readonly float[] _calm;

    public IceCalm(IceSheet sheet)
    {
        _sheet = sheet;
        var n = 0;
        foreach (var t in sheet.Tiles) n = Math.Max(n, t.BodyIndex + 1);
        _bodies = new WaterBody[n];
        _hasTiles = new bool[n];
        _intact = new int[n];
        _calm = new float[n];
        Array.Fill(_calm, 1f);
        foreach (var t in sheet.Tiles) { _bodies[t.BodyIndex] = t.Body; _hasTiles[t.BodyIndex] = true; }
    }

    /// <summary>The calm of the body at lattice index <paramref name="bodyIndex"/> (1 open, 0 frozen); 1 for a body without ice.</summary>
    public float Of(int bodyIndex) => (uint)bodyIndex < (uint)_calm.Length ? _calm[bodyIndex] : 1f;

    float Target(int bodyIndex, IcePhase phase) => _intact[bodyIndex] > 0 || phase == IcePhase.Freezing && _hasTiles[bodyIndex] ? 0f : 1f;

    /// <summary>Counts what is intact, eases every body toward its target by <paramref name="dt"/> and adds each body whose calm changed, with its new calm, to <paramref name="changed"/>.</summary>
    public void Update(float dt, IcePhase phase, List<(WaterBody Body, float Calm)> changed)
    {
        Array.Clear(_intact);
        foreach (var t in _sheet.Tiles) _intact[t.BodyIndex] += t.CellCount - t.Cells.RemovedCount;
        var step = dt / EaseSeconds;
        for (var i = 0; i < _calm.Length; i++)
        {
            if (!_hasTiles[i]) continue;
            var next = Ramp.MoveToward(_calm[i], Target(i, phase), step);
            if (next == _calm[i]) continue;
            _calm[i] = next;
            changed.Add((_bodies[i], next));
        }
    }

    /// <summary>Every body back to open waves, at once (a new server): <paramref name="changed"/> gets the bodies that were not.</summary>
    public void Reset(List<(WaterBody Body, float Calm)> changed)
    {
        for (var i = 0; i < _calm.Length; i++)
        {
            if (!_hasTiles[i] || _calm[i] == 1f) continue;
            _calm[i] = 1f;
            changed.Add((_bodies[i], 1f));
        }
    }
}
