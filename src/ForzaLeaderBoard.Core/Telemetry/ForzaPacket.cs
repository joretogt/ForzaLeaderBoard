using System.Buffers.Binary;

namespace ForzaLeaderBoard.Core.Telemetry;

/// <summary>
/// The subset of the Forza "Data Out" packet the leaderboard needs.
/// </summary>
public readonly record struct ForzaPacket(
    bool IsRaceOn,
    uint TimestampMs,
    int CarOrdinal,
    int CarClass,
    int CarPerformanceIndex,
    int DrivetrainType,
    float Speed,
    float DistanceTraveled,
    float BestLap,
    float LastLap,
    float CurrentLap,
    float CurrentRaceTime,
    ushort LapNumber,
    byte RacePosition,
    int? TrackOrdinal,
    // Only used for the per-lap telemetry traces (lap compare).
    float PositionX = 0,
    float PositionY = 0,
    float PositionZ = 0,
    float EngineRpm = 0,
    /// <summary>Car-local acceleration in m/s²: X = right, Z = forward.</summary>
    float AccelerationX = 0,
    float AccelerationZ = 0,
    byte Throttle = 0,
    byte Brake = 0,
    byte Clutch = 0,
    byte HandBrake = 0,
    byte Gear = 0,
    sbyte Steer = 0);

public enum PacketFormat
{
    Unknown,
    /// <summary>232 bytes: physics only, no lap data. Useless for a leaderboard.</summary>
    Sled,
    /// <summary>311 bytes: Forza Motorsport 7 dash, no track ordinal.</summary>
    Fm7Dash,
    /// <summary>324 bytes: Forza Horizon dash (12 extra bytes inserted after the sled block).</summary>
    HorizonDash,
    /// <summary>331 bytes: Forza Motorsport (2023) dash, includes tire wear and track ordinal.</summary>
    Fm2023Dash,
}

public static class ForzaPacketParser
{
    public const int SledLength = 232;
    public const int Fm7DashLength = 311;
    public const int HorizonDashLength = 324;
    public const int Fm2023DashLength = 331;

    public static PacketFormat DetectFormat(int length) => length switch
    {
        SledLength => PacketFormat.Sled,
        Fm7DashLength => PacketFormat.Fm7Dash,
        HorizonDashLength => PacketFormat.HorizonDash,
        >= Fm2023DashLength => PacketFormat.Fm2023Dash,
        _ => PacketFormat.Unknown,
    };

    /// <summary>
    /// Parses a dash packet. Returns false for sled-only or unrecognised packets,
    /// which carry no lap timing.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<byte> data, out ForzaPacket packet, out PacketFormat format)
    {
        packet = default;
        format = DetectFormat(data.Length);
        if (format is PacketFormat.Unknown or PacketFormat.Sled)
            return false;

        // Horizon inserts 12 unknown bytes between the sled and dash sections.
        int d = format == PacketFormat.HorizonDash ? 244 : 232;

        packet = new ForzaPacket(
            IsRaceOn: I32(data, 0) != 0,
            TimestampMs: BinaryPrimitives.ReadUInt32LittleEndian(data[4..]),
            CarOrdinal: I32(data, 212),
            CarClass: I32(data, 216),
            CarPerformanceIndex: I32(data, 220),
            DrivetrainType: I32(data, 224),
            Speed: F32(data, d + 12),
            DistanceTraveled: F32(data, d + 48),
            BestLap: F32(data, d + 52),
            LastLap: F32(data, d + 56),
            CurrentLap: F32(data, d + 60),
            CurrentRaceTime: F32(data, d + 64),
            LapNumber: BinaryPrimitives.ReadUInt16LittleEndian(data[(d + 68)..]),
            RacePosition: data[d + 70],
            TrackOrdinal: format == PacketFormat.Fm2023Dash ? I32(data, 327) : null,
            PositionX: F32(data, d),
            PositionY: F32(data, d + 4),
            PositionZ: F32(data, d + 8),
            EngineRpm: F32(data, 16),
            AccelerationX: F32(data, 20),
            AccelerationZ: F32(data, 28),
            Throttle: data[d + 71],
            Brake: data[d + 72],
            Clutch: data[d + 73],
            HandBrake: data[d + 74],
            Gear: data[d + 75],
            Steer: (sbyte)data[d + 76]);
        return true;
    }

    private static int I32(ReadOnlySpan<byte> d, int o) => BinaryPrimitives.ReadInt32LittleEndian(d[o..]);
    private static float F32(ReadOnlySpan<byte> d, int o) => BinaryPrimitives.ReadSingleLittleEndian(d[o..]);
}
