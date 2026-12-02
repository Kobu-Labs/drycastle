using Godot;
using Drycastle.ShooterCore.Colliders;
using Drycastle.ShooterCore.Soccer;
using Num = System.Numerics;

namespace Drycastle.MapLoader;

public sealed partial class MapLoader
{
    /// <summary>
    /// Contents of soccer_pitch.json, the Pitches of the Soccer event from the edits (null when the map has none: the manifest lists it under <c>files.soccer_pitch</c> only
    /// when there is one); parsed by the server (<c>ShooterCore.Soccer.SoccerPitchFile</c>). A map without the file is not an error, it just has no Soccer event.
    /// </summary>
    public string? SoccerPitchJson { get; private set; }

    void ReadSoccerPitch(string mapDir, System.Text.Json.JsonElement manifest)
    {
        SoccerPitchJson = null;
        if (!manifest.TryGetProperty("files", out var listed) || !listed.TryGetProperty("soccer_pitch", out var name) || name.ValueKind != System.Text.Json.JsonValueKind.String) return;
        var path = Path.Combine(mapDir, name.GetString()!);
        if (File.Exists(path)) SoccerPitchJson = File.ReadAllText(path);
    }

    // Soccer pitches: the white lines and the two goals, drawn from the Pitch data (ShooterCore PitchMarkings), not baked into the map. The viewer redraws them from the
    // edits (SetSoccerPitches). One node per pitch: one mesh (lines + goal frames white, nets a grid texture) and one body with the colliders of the posts and the crossbar.

    /// <summary>The pitches the map shows now (those of soccer_pitch.json, or what the viewer set from the edits).</summary>
    public IReadOnlyList<Pitch> SoccerPitches { get; private set; } = Array.Empty<Pitch>();
    Node3D? _soccerRoot;
    static StandardMaterial3D? _pitchWhite, _pitchNet;
    const float LineLift = 0.05f, NetCell = 0.25f;

    /// <summary>Show these pitches (and no others): draw them, with their goal colliders, in place of the ones shown before.</summary>
    public void SetSoccerPitches(IReadOnlyList<Pitch> pitches)
    {
        SoccerPitches = pitches;
        if (_soccerRoot != null && GodotObject.IsInstanceValid(_soccerRoot)) { _soccerRoot.GetParent()?.RemoveChild(_soccerRoot); _soccerRoot.QueueFree(); }
        _soccerRoot = null;
        if (pitches.Count == 0) return;
        _soccerRoot = new Node3D { Name = "SoccerPitches" };
        for (var i = 0; i < pitches.Count; i++) _soccerRoot.AddChild(BuildPitch(i, pitches[i]));
        Root.AddChild(_soccerRoot);
    }

    /// <summary>The triangles of one surface of a pitch mesh.</summary>
    sealed class PitchSoup
    {
        public readonly List<Vector3> V = new(), N = new();
        public readonly List<Vector2> UV = new();
        public readonly List<int> I = new();

        public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 n, float cell = 0f)
        {
            var first = V.Count;
            V.AddRange(new[] { a, b, c, d });
            for (var k = 0; k < 4; k++) N.Add(n);
            float lu = cell > 0 ? a.DistanceTo(b) / cell : 0, lv = cell > 0 ? a.DistanceTo(d) / cell : 0;
            UV.AddRange(new[] { new Vector2(0, 0), new Vector2(lu, 0), new Vector2(lu, lv), new Vector2(0, lv) });
            I.AddRange(new[] { first, first + 1, first + 2, first, first + 2, first + 3 });
        }

        public void Disc(Vector3 centre, Func<float, Vector3> ring, int segments)
        {
            var first = V.Count;
            V.Add(centre); N.Add(Vector3.Up); UV.Add(Vector2.Zero);
            for (var i = 0; i < segments; i++) { V.Add(ring(Mathf.Tau * i / segments)); N.Add(Vector3.Up); UV.Add(Vector2.Zero); }
            for (var i = 0; i < segments; i++) I.AddRange(new[] { first, first + 1 + i, first + 1 + (i + 1) % segments });
        }
    }

    Node3D BuildPitch(int index, Pitch p)
    {
        Vector3 W(Num.Vector2 local, float y = 0) { var w = p.ToWorld(local, y); return new Vector3(w.X, w.Y, w.Z); }
        float Ground(Num.Vector2 local)
        {
            var w = p.ToWorld(local, 0);
            var h = GroundHeight(w.X, w.Z);
            return float.IsNaN(h) ? p.Centre.Y : h;
        }
        Vector3 OnGround(Num.Vector2 local, float lift = 0) => W(local, Ground(local) + lift);

        var node = new Node3D { Name = $"pitch_{index + 1}" };
        var white = new PitchSoup();
        var net = new PitchSoup();
        var body = new StaticBody3D { Name = "Goals", CollisionLayer = CollisionLayers.World };
        body.SetMeta("surface", "metal");

        // lines and spots follow the ground, a hand above it
        foreach (var line in PitchMarkings.Lines(p))
        {
            var strip = PitchMarkings.Strip(line, PitchMarkings.LineWidth / 2);
            for (var k = 0; k + 1 < strip.Length; k++)
                white.Quad(OnGround(strip[k].Left, LineLift), OnGround(strip[k].Right, LineLift), OnGround(strip[k + 1].Right, LineLift), OnGround(strip[k + 1].Left, LineLift), Vector3.Up);
        }
        foreach (var spot in PitchMarkings.Spots(p))
            white.Disc(OnGround(spot, LineLift), a => OnGround(spot + new Num.Vector2(PitchMarkings.SpotRadius * Mathf.Cos(a), PitchMarkings.SpotRadius * Mathf.Sin(a)), LineLift), 12);

        // goals: posts, crossbar, back posts and rails (mesh), a net round them (grid); only the posts and crossbar collide
        float t = PitchMarkings.PostSize, d = PitchMarkings.NetDepth, gw = p.GoalWidth, gh = p.GoalHeight;
        foreach (var side in new[] { 1, -1 })
        {
            var baseY = Ground(p.GoalCentre(side));
            var top = baseY + gh + t;
            var postY = gw / 2 + t / 2;
            // box(centre in pitch x/y, size along x, size across, bottom, top, collides)
            void Box(float cx, float cy, float sx, float sy, float y0, float y1, bool solid)
            {
                AddBox(white, p, new Num.Vector2(side * cx, cy), sx, sy, y0, y1);
                if (!solid) return;
                var shape = new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(sx, y1 - y0, sy) } };
                shape.Transform = new Transform3D(new Basis(Vector3.Up, p.Yaw), W(new Num.Vector2(side * cx, cy), (y0 + y1) / 2));
                body.AddChild(shape);
            }
            foreach (var s in new[] { 1, -1 })
            {
                var foot = Ground(new Num.Vector2(side * p.HalfLength, s * postY)) - 0.1f;
                Box(p.HalfLength, s * postY, t, t, foot, top, true); // front post
                Box(p.HalfLength + d, s * postY, t, t, Ground(new Num.Vector2(side * (p.HalfLength + d), s * postY)) - 0.1f, top, false); // back post
                Box(p.HalfLength + d / 2, s * postY, d, t, baseY + gh, top, false); // side rail
            }
            Box(p.HalfLength, 0, t, gw + 2 * t, baseY + gh, top, true); // crossbar
            Box(p.HalfLength + d, 0, t, gw + 2 * t, baseY + gh, top, false); // back rail

            // the net: back and sides down to the ground, the roof
            float xa = side * p.HalfLength, xb = side * (p.HalfLength + d), y = gw / 2;
            var netTop = baseY + gh;
            Vector3 P(float x, float cy, bool atTop) { var l = new Num.Vector2(x, cy); return atTop ? W(l, netTop) : OnGround(l); }
            net.Quad(P(xb, -y, false), P(xb, y, false), P(xb, y, true), P(xb, -y, true), Vector3.Up, NetCell);
            foreach (var s in new[] { 1, -1 })
                net.Quad(P(xa, s * y, false), P(xb, s * y, false), P(xb, s * y, true), P(xa, s * y, true), Vector3.Up, NetCell);
            net.Quad(P(xa, -y, true), P(xb, -y, true), P(xb, y, true), P(xa, y, true), Vector3.Up, NetCell);
        }

        if (!CollisionOnly)
        {
            var mesh = new ArrayMesh();
            AddSurface(mesh, white, _pitchWhite ??= new StandardMaterial3D { AlbedoColor = new Color(0.95f, 0.95f, 0.95f), Roughness = 1f, MetallicSpecular = 0f, CullMode = BaseMaterial3D.CullModeEnum.Disabled });
            AddSurface(mesh, net, _pitchNet ??= NetMaterial());
            node.AddChild(new MeshInstance3D { Name = "Marks", Mesh = mesh, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        }
        node.AddChild(body);
        return node;
    }

    /// <summary>A box in the pitch's frame: centre (x, y), size along x and across, from height <paramref name="y0"/> to <paramref name="y1"/>.</summary>
    static void AddBox(PitchSoup s, Pitch p, Num.Vector2 centre, float sx, float sy, float y0, float y1)
    {
        var c = new Vector3[8]; // bit 0: +x, bit 1: +y (across), bit 2: top
        for (var i = 0; i < 8; i++)
        {
            var w = p.ToWorld(centre + new Num.Vector2((i & 1) == 0 ? -sx / 2 : sx / 2, (i & 2) == 0 ? -sy / 2 : sy / 2), (i & 4) == 0 ? y0 : y1);
            c[i] = new Vector3(w.X, w.Y, w.Z);
        }
        var mid = (c[0] + c[7]) / 2;
        foreach (var f in new[] { new[] { 0, 2, 6, 4 }, new[] { 1, 3, 7, 5 }, new[] { 0, 1, 5, 4 }, new[] { 2, 3, 7, 6 }, new[] { 0, 1, 3, 2 }, new[] { 4, 5, 7, 6 } })
        {
            var n = ((c[f[0]] + c[f[2]]) / 2 - mid).Normalized();
            s.Quad(c[f[0]], c[f[1]], c[f[2]], c[f[3]], n);
        }
    }

    static void AddSurface(ArrayMesh mesh, PitchSoup s, Material material)
    {
        if (s.I.Count == 0) return;
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = s.V.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = s.N.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV] = s.UV.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = s.I.ToArray();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1, material);
    }

    /// <summary>A see-through grid: unlit, one cell per <see cref="NetCell"/> metres, nothing between the strings.</summary>
    static StandardMaterial3D NetMaterial()
    {
        var img = Image.CreateEmpty(32, 32, false, Image.Format.Rgba8);
        for (var x = 0; x < 32; x++)
            for (var y = 0; y < 32; y++)
                img.SetPixel(x, y, x < 3 || y < 3 ? new Color(1, 1, 1, 0.9f) : new Color(1, 1, 1, 0));
        img.GenerateMipmaps();
        return new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            AlbedoTexture = ImageTexture.CreateFromImage(img),
            AlbedoColor = new Color(0.9f, 0.9f, 0.9f),
        };
    }
}
