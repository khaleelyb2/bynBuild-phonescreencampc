using System.Buffers.Binary;

namespace PhoneScreenWebcam;

/// <summary>
/// Contract shared with driver/src/FrameShared.h. The receiver converts each
/// phone JPEG into a fixed top-down BGR24 frame and broadcasts it to every
/// DirectShow filter instance over a named pipe.
/// </summary>
public static class FrameProtocol
{
    public const uint Magic = 0x50535743; // 'PSWC'
    public const uint Version = 1;
    public const int Width = 1280;
    public const int Height = 720;
    public const int BytesPerPixel = 3;
    public const int Stride = Width * BytesPerPixel;
    public const int FrameBytes = Stride * Height;
    public const int HeaderBytes = 32;
    public const string PipeName = "PhoneScreenWebcam";

    public static byte[] CreateHeader(ulong sequence)
    {
        var header = new byte[HeaderBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0), Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), Version);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), Width);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), Height);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), Stride);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), FrameBytes);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(24), sequence);
        return header;
    }
}
