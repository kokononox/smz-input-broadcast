using System.Buffers.Binary;
using System.IO.Ports;

namespace CoordinateSyncClient;

internal static class Program
{
    private const byte Sync0 = 0xA5;
    private const byte Sync1 = 0x5A;
    private const byte Version = 1;
    private const byte CoordinateFrameType = 3;
    private const byte CoordinateEventType = 0x0A;
    private const int HeaderSize = 11;
    private const int MaxPayloadSize = 16;
    private const int CoordinatePayloadSize = 15;
    private const string DefaultOutputPath = @"C:\temp\smz_rx_coords.txt";

    private static int Main(string[] args)
    {
        string portName = args.Length > 0 ? args[0] : "COM5";
        string outputPath = args.Length > 1 ? args[1] : DefaultOutputPath;
        using var port = new SerialPort(portName, 115200, Parity.None, 8, StopBits.One)
        {
            ReadTimeout = 250,
            DtrEnable = true,
            RtsEnable = false,
            Handshake = Handshake.None
        };

        try
        {
            string? outputDirectory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(outputDirectory)) Directory.CreateDirectory(outputDirectory);
            port.Open();
            Console.WriteLine($"Coordinate CDC receiver listening on {portName}; output: {outputPath}");
            Console.WriteLine("Press Ctrl+C to stop. Coordinates are signed integers in 0.01-unit scale.");
            var parser = new FrameParser();
            var input = new byte[256];
            while (true)
            {
                try
                {
                    int read = port.Read(input, 0, input.Length);
                    for (int i = 0; i < read; i++)
                    {
                        if (parser.Feed(input[i], out var frame) &&
                            TryDecodeCoordinates(frame, out int mapId, out int x, out int y, out int z))
                        {
                            string line = $"{mapId} {x} {y} {z}";
                            File.WriteAllText(outputPath, line + Environment.NewLine);
                            Console.WriteLine(line);
                        }
                    }
                }
                catch (TimeoutException) { }
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Receiver failed: {ex.Message}");
            return 1;
        }
    }

    private static bool TryDecodeCoordinates(byte[] frame, out int mapId, out int x, out int y, out int z)
    {
        mapId = x = y = z = 0;
        if (frame[2] != Version || frame[3] != CoordinateFrameType ||
            frame[6] != CoordinatePayloadSize || frame[11] != CoordinateEventType)
            return false;
        mapId = BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(12, 2));
        x = BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(14, 4));
        y = BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(18, 4));
        z = BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(22, 4));
        return true;
    }

    private sealed class FrameParser
    {
        private readonly List<byte> _bytes = new();

        public bool Feed(byte value, out byte[] frame)
        {
            frame = Array.Empty<byte>();
            _bytes.Add(value);
            while (_bytes.Count >= 2 && (_bytes[0] != Sync0 || _bytes[1] != Sync1))
                _bytes.RemoveAt(0);
            if (_bytes.Count < HeaderSize) return false;
            if (_bytes[2] != Version || _bytes[6] > MaxPayloadSize)
            {
                _bytes.RemoveAt(0);
                return false;
            }

            int frameSize = HeaderSize + _bytes[6] + 2;
            if (_bytes.Count < frameSize) return false;
            byte[] candidate = _bytes.GetRange(0, frameSize).ToArray();
            _bytes.RemoveRange(0, frameSize);
            ushort expected = BinaryPrimitives.ReadUInt16LittleEndian(candidate.AsSpan(frameSize - 2, 2));
            if (Crc16(candidate, 2, 9 + candidate[6]) != expected)
            {
                _bytes.InsertRange(0, candidate.AsSpan(1).ToArray());
                return false;
            }
            frame = candidate;
            return true;
        }

        private static ushort Crc16(byte[] bytes, int offset, int length)
        {
            ushort crc = 0xFFFF;
            for (int i = offset; i < offset + length; i++)
            {
                crc ^= (ushort)(bytes[i] << 8);
                for (int bit = 0; bit < 8; bit++)
                    crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
            }
            return crc;
        }
    }
}
