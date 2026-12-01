using System.Diagnostics;
using System.Globalization;

namespace Smz.MirrorMaster;

internal sealed record SmzScreenSample(
    int Sequence,
    bool InWorld,
    bool InstanceKnown,
    bool InInstance,
    bool PositionValid,
    bool FacingValid,
    ushort MapId,
    int XHundredths,
    int YHundredths,
    int ZHundredths,
    int FacingHundredths,
    long CapturedAtTicks)
{
    internal bool CanForward => InWorld && InstanceKnown && !InInstance && PositionValid && MapId != 0;

    internal double AgeMilliseconds => Stopwatch.GetElapsedTime(CapturedAtTicks).TotalMilliseconds;

    internal static bool TryParse(string text, long capturedAtTicks, out SmzScreenSample? sample)
    {
        sample = null;
        string[] fields = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 14 || !fields[0].Equals("SMZDATA", StringComparison.OrdinalIgnoreCase) ||
            !ParseInt(fields[1], out int version) || version != 1 ||
            !ParseInt(fields[2], out int sequence) || sequence is < 0 or > 999999 ||
            !ParseFlag(fields[3], out bool inWorld) ||
            !ParseFlag(fields[4], out bool instanceKnown) ||
            !ParseFlag(fields[5], out bool inInstance) ||
            !ParseFlag(fields[6], out bool positionValid) ||
            !ParseFlag(fields[7], out bool facingValid) ||
            !ParseInt(fields[8], out int mapId) || mapId is < 0 or > ushort.MaxValue ||
            !ParseInt(fields[9], out int x) || Math.Abs((long)x) > 50_000_000L ||
            !ParseInt(fields[10], out int y) || Math.Abs((long)y) > 50_000_000L ||
            !ParseInt(fields[11], out int z) || Math.Abs((long)z) > 50_000_000L ||
            !ParseInt(fields[12], out int facing) || facing is < 0 or >= 36000 ||
            !ParseInt(fields[13], out int checksum) || checksum is < 0 or >= 997)
        {
            return false;
        }

        long expectedChecksum = (sequence + (inWorld ? 3L : 0L) + (instanceKnown ? 5L : 0L) +
            (inInstance ? 7L : 0L) + (positionValid ? 11L : 0L) + (facingValid ? 13L : 0L) +
            (long)mapId * 17 + (long)x * 19 + (long)y * 23 + (long)z * 29 + (long)facing * 31) % 997;
        if (expectedChecksum < 0) expectedChecksum += 997;
        if (checksum != expectedChecksum) return false;

        sample = new SmzScreenSample(sequence, inWorld, instanceKnown, inInstance,
            positionValid, facingValid, (ushort)mapId, x, y, z, facing, capturedAtTicks);
        return true;
    }

    private static bool ParseInt(string value, out int result)
        => int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out result);

    private static bool ParseFlag(string value, out bool result)
    {
        result = value switch
        {
            "0" => false,
            "1" => true,
            _ => false
        };
        return value is "0" or "1";
    }
}
