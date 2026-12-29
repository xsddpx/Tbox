using System.Buffers.Binary;
using SkiaSharp;
using Tbox.Core;

namespace Tbox.Desktop.Models;

// Skia encodes individual WebP images. Keep the source animation clock and loop settings
// when assembling the resized, composited frames. https://developers.google.com/speed/webp/docs/riff_container
internal sealed record WebpAnimation(byte[] Settings, IReadOnlyList<int> Durations)
{
    public static WebpAnimation? Read(Stream input)
    {
        Span<byte> header = stackalloc byte[30];
        if (input.Length < header.Length) return null;
        input.ReadExactly(header);
        if (!header[..4].SequenceEqual("RIFF"u8) || !header[8..16].SequenceEqual("WEBPVP8X"u8) ||
            (header[20] & 2) == 0) return null;

        var end = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) + 8L;
        if (end > input.Length || BinaryPrimitives.ReadUInt32LittleEndian(header[16..]) != 10)
            throw new InvalidDataException("WebP 动图数据不完整。");
        byte[]? settings = null;
        var durations = new List<int>();
        while (input.Position < end)
        {
            input.ReadExactly(header[..8]);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
            var next = input.Position + size + (size & 1);
            if (next > end) throw new InvalidDataException("WebP 动图帧不完整。");
            if (header[..4].SequenceEqual("ANIM"u8))
            {
                if (size != 6 || settings is not null) throw new InvalidDataException("WebP 循环设置无效。");
                settings = new byte[6];
                input.ReadExactly(settings);
            }
            else if (header[..4].SequenceEqual("ANMF"u8))
            {
                if (size <= 16 || settings is null) throw new InvalidDataException("WebP 动图帧无效。");
                input.ReadExactly(header[..16]);
                durations.Add(header[12] | header[13] << 8 | header[14] << 16);
            }
            input.Position = next;
        }
        if (settings is null || durations.Count == 0) throw new InvalidDataException("无法读取 WebP 动图。");
        return new(settings, durations);
    }

    public void Write(Stream output, ImagePixelSize size, int quality, Func<int, SKBitmap> frameAt)
    {
        using var writer = new BinaryWriter(output, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write(0); // Patched once all frame lengths are known.
        writer.Write("WEBPVP8X"u8);
        writer.Write(10);
        writer.Write(2); // Animation flag.
        WriteSize(writer, size);
        writer.Write("ANIM"u8);
        writer.Write(Settings.Length);
        writer.Write(Settings);
        var alpha = false;
        for (var i = 0; i < Durations.Count; i++)
        {
            var frame = frameAt(i);
            using var encoded = frame.Encode(SKEncodedImageFormat.Webp, quality)
                ?? throw new InvalidDataException($"无法编码 WebP 第 {i + 1} 帧。");
            writer.Write("ANMF"u8);
            var lengthOffset = output.Position;
            writer.Write(0);
            Write24(writer, 0);
            Write24(writer, 0);
            WriteSize(writer, size);
            Write24(writer, Durations[i]);
            writer.Write((byte)2); // Each frame replaces the full canvas, including transparent pixels.
            alpha |= WriteImageChunks(writer, encoded.AsSpan());
            var end = output.Position;
            output.Position = lengthOffset;
            writer.Write(checked((uint)(end - lengthOffset - 4)));
            output.Position = end;
        }
        var length = output.Position;
        output.Position = 4;
        writer.Write(checked((uint)(length - 8)));
        if (alpha) { output.Position = 20; writer.Write((byte)0x12); }
        output.Position = length;
    }

    private static bool WriteImageChunks(BinaryWriter writer, ReadOnlySpan<byte> image)
    {
        var alpha = false;
        for (var offset = 12; offset <= image.Length - 8;)
        {
            var chunk = image[offset..];
            var size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            var length = checked(8 + (int)size + (int)(size & 1));
            if (chunk[..4].SequenceEqual("ALPH"u8))
            {
                alpha = true;
                writer.Write(chunk[..length]);
            }
            else if (chunk[..4].SequenceEqual("VP8 "u8) || chunk[..4].SequenceEqual("VP8L"u8))
            {
                writer.Write(chunk[..length]);
                return alpha || (chunk[..4].SequenceEqual("VP8L"u8) && (chunk[12] & 0x10) != 0);
            }
            offset = checked(offset + length);
        }
        throw new InvalidDataException("缺少 WebP 帧画面。");
    }

    private static void WriteSize(BinaryWriter writer, ImagePixelSize size)
    {
        Write24(writer, size.Width - 1);
        Write24(writer, size.Height - 1);
    }

    private static void Write24(BinaryWriter writer, int value)
    {
        writer.Write((byte)value);
        writer.Write((byte)(value >> 8));
        writer.Write((byte)(value >> 16));
    }
}
