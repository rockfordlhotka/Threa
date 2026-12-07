using System;
using System.Buffers.Binary;
using System.IO;

namespace GameMechanics.Map;

/// <summary>An image's type and size, read from its header.</summary>
public sealed record MapImageHeaderInfo(string ContentType, int Width, int Height);

/// <summary>
/// Reads what kind of image a stream holds, and its size in pixels, from the bytes themselves
/// (PNG IHDR, JPEG SOFn, WebP VP8/VP8L/VP8X), not from a file name or a declared content type.
/// Only PNG, JPEG and WebP are recognized.
/// </summary>
public static class MapImageHeader
{
    public const string Png = "image/png";
    public const string Jpeg = "image/jpeg";
    public const string WebP = "image/webp";

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>
    /// The image's type and size, or null when the stream isn't a PNG, JPEG or WebP image whose
    /// header can be read. Reads from the stream's current position.
    /// </summary>
    public static MapImageHeaderInfo? Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        try
        {
            Span<byte> head = stackalloc byte[30];
            var got = ReadUpTo(stream, head);
            head = head[..got];

            if (head.Length >= 24 && head[..8].SequenceEqual(PngSignature) && head.Slice(12, 4).SequenceEqual("IHDR"u8))
                return Result(Png, BinaryPrimitives.ReadInt32BigEndian(head.Slice(16, 4)), BinaryPrimitives.ReadInt32BigEndian(head.Slice(20, 4)));

            if (head.Length >= 16 && head[..4].SequenceEqual("RIFF"u8) && head.Slice(8, 4).SequenceEqual("WEBP"u8))
                return ReadWebP(head);

            if (head.Length >= 4 && head[0] == 0xFF && head[1] == 0xD8)
                return ReadJpeg(stream, head[2..]);

            return null;
        }
        catch (EndOfStreamException)
        {
            return null;
        }
    }

    private static MapImageHeaderInfo? ReadWebP(ReadOnlySpan<byte> head)
    {
        if (head.Length < 30)
            return null;
        var chunk = head.Slice(12, 4);
        if (chunk.SequenceEqual("VP8 "u8))
        {
            // Lossy: a 3-byte frame tag, the start code 9D 01 2A, then 14-bit width and height
            if (head[23] != 0x9D || head[24] != 0x01 || head[25] != 0x2A)
                return null;
            return Result(WebP,
                BinaryPrimitives.ReadUInt16LittleEndian(head.Slice(26, 2)) & 0x3FFF,
                BinaryPrimitives.ReadUInt16LittleEndian(head.Slice(28, 2)) & 0x3FFF);
        }
        if (chunk.SequenceEqual("VP8L"u8))
        {
            // Lossless: signature 0x2F, then width - 1 and height - 1 in 14 bits each
            if (head[20] != 0x2F)
                return null;
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(head.Slice(21, 4));
            return Result(WebP, (int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1);
        }
        if (chunk.SequenceEqual("VP8X"u8))
        {
            // Extended: flags and 3 reserved bytes, then canvas width - 1 and height - 1 in 24 bits each
            return Result(WebP, ReadUInt24LittleEndian(head.Slice(24, 3)) + 1, ReadUInt24LittleEndian(head.Slice(27, 3)) + 1);
        }
        return null;
    }

    /// <summary>Walks the JPEG's segments to the first start-of-frame. <paramref name="read"/> holds
    /// the bytes already read after the SOI marker.</summary>
    private static MapImageHeaderInfo? ReadJpeg(Stream stream, ReadOnlySpan<byte> read)
    {
        var reader = new ByteReader(stream, read);
        while (true)
        {
            if (reader.Next() != 0xFF)
                return null;
            int marker;
            do
            {
                marker = reader.Next();
            } while (marker == 0xFF); // fill bytes

            // Markers without a length
            if (marker is 0x01 or (>= 0xD0 and <= 0xD7))
                continue;
            // End of image or start of scan before any frame header
            if (marker is 0xD9 or 0xDA or 0xD8)
                return null;

            var length = (reader.Next() << 8) | reader.Next();
            if (length < 2)
                return null;

            // SOF0..SOF15, except DHT (C4), JPG (C8) and DAC (CC)
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                reader.Next(); // sample precision
                var height = (reader.Next() << 8) | reader.Next();
                var width = (reader.Next() << 8) | reader.Next();
                return Result(Jpeg, width, height);
            }
            reader.Skip(length - 2);
        }
    }

    private static MapImageHeaderInfo? Result(string contentType, int width, int height) =>
        width > 0 && height > 0 ? new MapImageHeaderInfo(contentType, width, height) : null;

    private static int ReadUInt24LittleEndian(ReadOnlySpan<byte> bytes) => bytes[0] | (bytes[1] << 8) | (bytes[2] << 16);

    private static int ReadUpTo(Stream stream, Span<byte> buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var n = stream.Read(buffer[total..]);
            if (n == 0)
                break;
            total += n;
        }
        return total;
    }

    /// <summary>Reads bytes one at a time: first from what was already read, then from the stream.</summary>
    private sealed class ByteReader(Stream stream, ReadOnlySpan<byte> already)
    {
        private readonly byte[] _already = already.ToArray();
        private int _position;

        public int Next()
        {
            if (_position < _already.Length)
                return _already[_position++];
            var b = stream.ReadByte();
            if (b < 0)
                throw new EndOfStreamException();
            return b;
        }

        public void Skip(int count)
        {
            var fromAlready = Math.Min(count, _already.Length - _position);
            _position += fromAlready;
            count -= fromAlready;
            if (count == 0)
                return;
            if (stream.CanSeek)
            {
                if (stream.Position + count > stream.Length)
                    throw new EndOfStreamException();
                stream.Seek(count, SeekOrigin.Current);
                return;
            }
            var buffer = new byte[Math.Min(count, 8192)];
            while (count > 0)
            {
                var n = stream.Read(buffer, 0, Math.Min(count, buffer.Length));
                if (n == 0)
                    throw new EndOfStreamException();
                count -= n;
            }
        }
    }
}
