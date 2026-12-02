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
}
