using System.Buffers.Binary;

namespace ForzaLeaderBoard.Core.Telemetry;

/// <summary>Builds Forza Motorsport (2023) 331-byte dash packets. Used by the simulator and tests.</summary>
public static class ForzaPacketWriter
{
    public static byte[] WriteFm2023(in ForzaPacket p)
    {
        var b = new byte[ForzaPacketParser.Fm2023DashLength];
        var s = b.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(s[0..], p.IsRaceOn ? 1 : 0);
        BinaryPrimitives.WriteUInt32LittleEndian(s[4..], p.TimestampMs);
        BinaryPrimitives.WriteInt32LittleEndian(s[212..], p.CarOrdinal);
        BinaryPrimitives.WriteInt32LittleEndian(s[216..], p.CarClass);
        BinaryPrimitives.WriteInt32LittleEndian(s[220..], p.CarPerformanceIndex);
        BinaryPrimitives.WriteInt32LittleEndian(s[224..], p.DrivetrainType);
        BinaryPrimitives.WriteSingleLittleEndian(s[244..], p.Speed);
        BinaryPrimitives.WriteSingleLittleEndian(s[280..], p.DistanceTraveled);
        BinaryPrimitives.WriteSingleLittleEndian(s[284..], p.BestLap);
        BinaryPrimitives.WriteSingleLittleEndian(s[288..], p.LastLap);
        BinaryPrimitives.WriteSingleLittleEndian(s[292..], p.CurrentLap);
        BinaryPrimitives.WriteSingleLittleEndian(s[296..], p.CurrentRaceTime);
        BinaryPrimitives.WriteUInt16LittleEndian(s[300..], p.LapNumber);
        b[302] = p.RacePosition;
        BinaryPrimitives.WriteInt32LittleEndian(s[327..], p.TrackOrdinal ?? 0);
        return b;
    }
}
