using System.Numerics;
using Drycastle.ShooterCore.Buildings.Destruction;

namespace Drycastle.ShooterCore.Ice;

/// <summary>
/// An ice tile's greedy quads as an indexed triangle mesh in Godot map local metres (docs/ice.md, #513): four vertices and six indices a quad, so a sheet of
/// 2.9 M cells stays small. Reused: <see cref="Clear"/> keeps the lists' capacity. Pure, so a worker thread can fill it and a test can read it.
/// </summary>
public sealed class IceMeshData
{
    public readonly List<Vector3> Positions = [];
    public readonly List<Vector3> Normals = [];
    public readonly List<int> Indices = [];

    public int QuadCount => Positions.Count / 4;

    public void Clear() { Positions.Clear(); Normals.Clear(); Indices.Clear(); }

    /// <summary>
    /// Appends the quads of tile grid <paramref name="g"/> (<see cref="IceMesher.Surface(IceSheet, IceTile, List{Quad})"/>), their corners in Godot map local metres
    /// (<see cref="HouseFrame.Affine"/>, the same frame as the colliders') and each quad wound clockwise seen from its normal (Godot's front face), whatever the
    /// order of its edges. Normals are the quad's, in Godot's frame.
    /// </summary>
    public void Add(HouseGrid g, List<Quad> quads)
    {
        var (ax, ay, az, o) = HouseFrame.Affine(g);
        Vector3 P(Vector3 q) => o + ax * q.X + ay * q.Y + az * q.Z;
        foreach (var q in quads)
        {
            Vector3 a = P(q.Corner), b = P(q.Corner + q.U), c = P(q.Corner + q.U + q.V), d = P(q.Corner + q.V);
            var n = Vector3.Normalize(ax * q.Normal.X + ay * q.Normal.Y + az * q.Normal.Z);
            if (Vector3.Dot(Vector3.Cross(b - a, c - a), n) > 0) (b, d) = (d, b); // counter-clockwise from the front: flip
            var i = Positions.Count;
            Positions.Add(a); Positions.Add(b); Positions.Add(c); Positions.Add(d);
            for (var k = 0; k < 4; k++) Normals.Add(n);
            Indices.Add(i); Indices.Add(i + 1); Indices.Add(i + 2);
            Indices.Add(i); Indices.Add(i + 2); Indices.Add(i + 3);
        }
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
