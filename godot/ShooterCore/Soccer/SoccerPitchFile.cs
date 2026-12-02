using System.Numerics;
using System.Text.Json;
using Drycastle.ShooterCore.Data;

namespace Drycastle.ShooterCore.Soccer;

/// <summary>
/// The Pitches of the map (soccer_pitch.json, GLOSSARY "Pitch"): the soccer fields set in the editor's edits (<c>soccer_pitches</c>) and baked by the pipeline. Scene-free,
/// like <see cref="Mining.MineralNodeFile"/>. A map without the file has none, and so no Soccer event.
/// </summary>
public static class SoccerPitchFile
{
    /// <summary>The newest format of the file this reader understands; an older or newer one is refused, which counts as no pitch.</summary>
    public const int SupportedVersion = 1;

    /// <summary>
    /// The pitches of the file contents, in file order (the pipeline sorts by id). Null or empty text is the map without the file; a broken file or a version this reader
    /// does not know is reported to <paramref name="log"/> and counts as no pitch; a pitch with a missing or unusable field (or that <see cref="Pitch"/> refuses) is skipped with a log line.
    /// Local metres (x east, y north, z the ground height) become Godot ground axes (x, z, -y); <c>yaw_deg</c> becomes radians.
    /// </summary>
    public static IReadOnlyList<Pitch> FromJsonOrEmpty(string? json, Action<string>? log)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<Pitch>();
        try
        {
            using var doc = DataFile.Document(json, "soccer_pitch.json");
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { log?.Invoke("soccer_pitch.json: not an object"); return Array.Empty<Pitch>(); }
            if (!root.TryGetProperty("version", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var version) || version != SupportedVersion)
            {
                log?.Invoke($"soccer_pitch.json: version {(v.ValueKind == JsonValueKind.Number ? v.ToString() : "missing")} is not the supported version {SupportedVersion}");
                return Array.Empty<Pitch>();
            }
            if (!root.TryGetProperty("pitches", out var list) || list.ValueKind != JsonValueKind.Array) { log?.Invoke("soccer_pitch.json: missing pitches array"); return Array.Empty<Pitch>(); }
            var pitches = new List<Pitch>(list.GetArrayLength());
            foreach (var e in list.EnumerateArray())
            {
                var id = e.ValueKind == JsonValueKind.Object && e.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() ?? "?" : "?";
                if (!Number(e, "x", out var x) || !Number(e, "y", out var y) || !Number(e, "z", out var z) || !Number(e, "yaw_deg", out var yaw)
                    || !Number(e, "length", out var length) || !Number(e, "width", out var width) || !Number(e, "goal_width", out var goalWidth) || !Number(e, "goal_height", out var goalHeight))
                {
                    log?.Invoke($"soccer_pitch.json: pitch {id} needs x, y, z, yaw_deg, length, width, goal_width and goal_height, skipped");
                    continue;
                }
                try { pitches.Add(new Pitch(new Vector3(x, z, -y), yaw * MathF.PI / 180f, length, width, goalWidth, goalHeight)); }
                catch (ArgumentException ex) { log?.Invoke($"soccer_pitch.json: pitch {id} skipped: {ex.Message}"); }
            }
            return pitches;
        }
        catch (DataFileException ex) { log?.Invoke(ex.Message); return Array.Empty<Pitch>(); }
    }

    static bool Number(JsonElement e, string property, out float f)
    {
        f = 0;
        return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(property, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetSingle(out f) && float.IsFinite(f);
    }
}
