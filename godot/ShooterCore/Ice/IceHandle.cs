namespace Drycastle.ShooterCore.Ice;

/// <summary>
/// Where the ice sheet of the map will be: the sheet is built on a worker after the map loads, so what needs it (a player's movement, a vehicle) holds this and reads
/// <see cref="Sheet"/> each step. Null until built, and on a map without water: the plain water rules.
/// </summary>
public sealed class IceHandle
{
    public IceSheet? Sheet { get; set; }
}
