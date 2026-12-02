using System.Numerics;
using Drycastle.ShooterCore.Buildings.Destruction;
using Drycastle.ShooterCore.Waters;

namespace Drycastle.ShooterCore.Ice;

/// <summary>
/// An ice tile's greedy quads as an indexed triangle mesh in Godot map local metres (docs/ice.md, #513): four vertices and six indices a quad, so a sheet of
/// 2.9 M cells stays small. Each vertex also carries the water's depth under it (<see cref="Beds"/>), which the ice shader turns into its tone: shallow ice lighter, deep
/// ice near-black blue (the faked translucency, docs/ice.md). Reused: <see cref="Clear"/> keeps the lists' capacity. Pure, so a worker thread can fill it and a test can read it.
/// </summary>
public sealed class IceMeshData
{
    public readonly List<Vector3> Positions = [];
    public readonly List<Vector3> Normals = [];
    public readonly List<int> Indices = [];
    /// <summary>
    /// Per vertex, parallel to <see cref="Positions"/>: how near the bed is, 1 - depth / <see cref="IceConsts.DepthScaleM"/> clamped to 0..1 (1: the bed right under the ice, 0: deep).
    /// 1 when the data was added without a body. Becomes the vertex colour's red.
    /// </summary>
    public readonly List<float> Beds = [];

    public int QuadCount => Positions.Count / 4;

    public void Clear() { Positions.Clear(); Normals.Clear(); Indices.Clear(); Beds.Clear(); }

    /// <summary>
    /// Appends the quads of tile grid <paramref name="g"/> (<see cref="IceMesher.Surface(IceSheet, IceTile, List{Quad})"/>), their corners in Godot map local metres
    /// (<see cref="HouseFrame.Affine"/>, the same frame as the colliders') and each quad wound clockwise seen from its normal (Godot's front face), whatever the
    /// order of its edges. Normals are the quad's, in Godot's frame. With a <paramref name="body"/> each vertex gets the water's depth there (<see cref="Beds"/>), and a
    /// quad facing up or down is first cut on the lattice of <see cref="IceConsts.DepthLatticeCells"/> cells (aligned to the grid, so neighbouring quads and chunks cut on
    /// the same lines) so the depth is sampled every 2 m, not only at the corners of a greedy rectangle that may be 16 m wide. Without a body no quad is cut.
    /// </summary>
    public void Add(HouseGrid g, List<Quad> quads, WaterBody? body = null)
    {
        var (ax, ay, az, o) = HouseFrame.Affine(g);
        Vector3 P(Vector3 q) => o + ax * q.X + ay * q.Y + az * q.Z;
        foreach (var q in quads)
        {
            var n = Vector3.Normalize(ax * q.Normal.X + ay * q.Normal.Y + az * q.Normal.Z);
            if (body is null || MathF.Abs(q.Normal.Z) < 0.5f)
            {
                Emit(P(q.Corner), P(q.Corner + q.U), P(q.Corner + q.U + q.V), P(q.Corner + q.V), n, body);
                continue;
            }
            // U and V lie along grid x and y (either way round): the cut coordinates are set on the corner exactly, not lerped, so every quad cuts on identical lines
            var uIsX = MathF.Abs(q.U.X) >= MathF.Abs(q.U.Y);
            var cu = Cuts(uIsX ? q.Corner.X : q.Corner.Y, uIsX ? q.U.X : q.U.Y);
            var cv = Cuts(uIsX ? q.Corner.Y : q.Corner.X, uIsX ? q.V.Y : q.V.X);
            Vector3 At(int i, int j) => uIsX ? new Vector3(cu[i], cv[j], q.Corner.Z) : new Vector3(cv[j], cu[i], q.Corner.Z);
            for (var i = 0; i + 1 < cu.Count; i++)
                for (var j = 0; j + 1 < cv.Count; j++)
                    Emit(P(At(i, j)), P(At(i + 1, j)), P(At(i + 1, j + 1)), P(At(i, j + 1)), n, body);
        }
    }

    void Emit(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 n, WaterBody? body)
    {
        if (Vector3.Dot(Vector3.Cross(b - a, c - a), n) > 0) (b, d) = (d, b); // counter-clockwise from the front: flip
        var i = Positions.Count;
        Positions.Add(a); Positions.Add(b); Positions.Add(c); Positions.Add(d);
        for (var k = 0; k < 4; k++) Normals.Add(n);
        Beds.Add(Bed(body, a)); Beds.Add(Bed(body, b)); Beds.Add(Bed(body, c)); Beds.Add(Bed(body, d));
        Indices.Add(i); Indices.Add(i + 1); Indices.Add(i + 2);
        Indices.Add(i); Indices.Add(i + 2); Indices.Add(i + 3);
    }

    /// <summary>1 - depth / <see cref="IceConsts.DepthScaleM"/> of the body at a Godot map local point, clamped to 0..1; 1 without a body.</summary>
    static float Bed(WaterBody? body, Vector3 p)
        => body is null ? 1f : Math.Clamp(1f - body.DepthAt(p.X, p.Z) / IceConsts.DepthScaleM, 0f, 1f);

    /// <summary>
    /// The grid coordinates along an edge from <paramref name="c0"/> by <paramref name="len"/> (cells, either sign): the start, every multiple of
    /// <see cref="IceConsts.DepthLatticeCells"/> strictly between, and the end, in the edge's own order.
    /// </summary>
    static List<float> Cuts(float c0, float len)
    {
        var res = new List<float> { c0 };
        float lo = MathF.Min(c0, c0 + len), hi = MathF.Max(c0, c0 + len), step = IceConsts.DepthLatticeCells;
        var mids = new List<float>();
        for (var m = MathF.Floor(lo / step) * step + step; m < hi - 1e-4f; m += step) mids.Add(m);
        if (len < 0) mids.Reverse();
        res.AddRange(mids);
        res.Add(c0 + len);
        return res;
    }

    /// <summary>FNV-1a over the vertices' bits; 0 for no faces (a chunk that was never drawn and is still empty is not drawn), else odd, so never 0.</summary>
    public uint Hash()
    {
        if (Positions.Count == 0) return 0;
        var h = 2166136261u;
        foreach (var v in Positions)
        {
            h = (h ^ (uint)BitConverter.SingleToInt32Bits(v.X)) * 16777619u;
            h = (h ^ (uint)BitConverter.SingleToInt32Bits(v.Y)) * 16777619u;
            h = (h ^ (uint)BitConverter.SingleToInt32Bits(v.Z)) * 16777619u;
        }
        return h | 1;
    }
}
