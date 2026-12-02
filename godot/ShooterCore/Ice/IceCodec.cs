using System.Buffers.Binary;

namespace Drycastle.ShooterCore.Ice;

/// <summary>What an <see cref="Net.EventKind.IcePhase"/> says besides the phase.</summary>
[Flags]
public enum IcePhaseFlags : byte
{
    None = 0,
    /// <summary>A new round: every cell removed and every op count 0; the phase is Open.</summary>
    Reset = 1,
    /// <summary>
    /// To a joiner. Frozen: the tiles that are not whole follow as 243 messages. Freezing, Thawing: the state the plan was made from came before as 38 messages, and the
    /// ticks and carve ops said since the plan started follow, so the joiner makes the plan and replays what the others saw.
    /// </summary>
    Join = 2,
    /// <summary>Join: a tile with no 38 (Freezing, Thawing) or 243 (Frozen) message is fully removed (else whole).</summary>
    Removed = 4,
}

/// <summary>An <see cref="Net.EventKind.IcePhase"/>: the ice is in <see cref="Phase"/>; a Freezing or Thawing plan is made with <see cref="Seed"/> from the state at this point of the event stream. <see cref="Tick"/> is -1 (kept for the layout).</summary>
public readonly record struct IcePhaseMsg(IcePhase Phase, uint Seed, IcePhaseFlags Flags, int Tick)
{
    public bool Join => (Flags & IcePhaseFlags.Join) != 0;
    public bool Reset => (Flags & IcePhaseFlags.Reset) != 0;
}

/// <summary>Payloads of events 36 IcePhase (u8 phase, u8 flags, u32 seed, i32 tick) and 37 IceTick (u16 tick), little-endian. 38 IceStart is <see cref="Buildings.Destruction.HouseCodec"/>'s 243 layout. A payload of the wrong size or a phase out of range decodes to null.</summary>
public static class IceCodec
{
    public const int PhaseBytes = 10, TickBytes = 2;

    public static byte[] EncodePhase(IcePhaseMsg m)
    {
        var b = new byte[PhaseBytes];
        b[0] = (byte)m.Phase;
        b[1] = (byte)m.Flags;
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(2), m.Seed);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(6), m.Tick);
        return b;
    }

    public static IcePhaseMsg? DecodePhase(ReadOnlySpan<byte> p) =>
        p.Length != PhaseBytes || p[0] > (byte)IcePhase.Thawing ? null
            : new IcePhaseMsg((IcePhase)p[0], BinaryPrimitives.ReadUInt32LittleEndian(p[2..]), (IcePhaseFlags)p[1], BinaryPrimitives.ReadInt32LittleEndian(p[6..]));

    public static byte[] EncodeTick(int tick)
    {
        var b = new byte[TickBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(b, (ushort)Math.Clamp(tick, 0, ushort.MaxValue));
        return b;
    }

    public static int? DecodeTick(ReadOnlySpan<byte> p) => p.Length != TickBytes ? null : BinaryPrimitives.ReadUInt16LittleEndian(p);
}
