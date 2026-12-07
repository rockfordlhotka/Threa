using System;
using System.Collections.Generic;
using System.IO;
using GameMechanics.Map;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GameMechanics.Test;

/// <summary>
/// Sniffing a map image's type and size from its bytes (GameMechanics/Map/MapImageHeader.cs).
/// The images are just enough header for the reader, built here.
/// </summary>
[TestClass]
public class MapImageHeaderTests
{
    /// <summary>A PNG's signature and IHDR chunk (no image data: the reader stops there).</summary>
    public static byte[] Png(int width, int height)
    {
        var bytes = new List<byte> { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 };
        bytes.AddRange("IHDR"u8.ToArray());
        bytes.AddRange(BigEndian(width));
        bytes.AddRange(BigEndian(height));
        bytes.AddRange([8, 6, 0, 0, 0]); // 8-bit RGBA
        bytes.AddRange([0, 0, 0, 0]); // CRC (not checked)
        return [.. bytes];
    }

    /// <summary>A JPEG with an APP0 and a large APP1 segment before its frame header.</summary>
    public static byte[] Jpeg(int width, int height, byte frameMarker = 0xC0, int app1Length = 5000)
    {
        var bytes = new List<byte> { 0xFF, 0xD8 };
        // APP0 (JFIF), 16 bytes
        bytes.AddRange([0xFF, 0xE0, 0x00, 0x10]);
        bytes.AddRange(new byte[14]);
        // APP1 (EXIF), padded with 0xFF bytes that aren't markers
        bytes.AddRange([0xFF, 0xE1, (byte)(app1Length >> 8), (byte)app1Length]);
        for (var i = 0; i < app1Length - 2; i++)
            bytes.Add(0xFF);
        // DHT, which is in the C0..CF range but isn't a frame header
        bytes.AddRange([0xFF, 0xC4, 0x00, 0x04, 0x00, 0x00]);
        // Fill bytes before the frame header
        bytes.AddRange([0xFF, 0xFF, frameMarker, 0x00, 0x11, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width]);
        bytes.AddRange(new byte[12]);
        bytes.AddRange([0xFF, 0xD9]);
        return [.. bytes];
    }

    public static byte[] WebPLossy(int width, int height)
    {
        var bytes = RiffHeader("VP8 ");
        bytes.AddRange([0x10, 0, 0, 0]); // chunk size
        bytes.AddRange([0x00, 0x00, 0x00, 0x9D, 0x01, 0x2A]);
        bytes.AddRange([(byte)width, (byte)(width >> 8), (byte)height, (byte)(height >> 8)]);
        return [.. bytes];
    }

    public static byte[] WebPLossless(int width, int height)
    {
        var bytes = RiffHeader("VP8L");
        bytes.AddRange([0x10, 0, 0, 0]);
        var bits = (uint)(width - 1) | ((uint)(height - 1) << 14);
        bytes.Add(0x2F);
        bytes.AddRange(BitConverter.GetBytes(bits));
        bytes.AddRange(new byte[8]);
        return [.. bytes];
    }

    public static byte[] WebPExtended(int width, int height)
    {
        var bytes = RiffHeader("VP8X");
        bytes.AddRange([0x0A, 0, 0, 0]);
        bytes.AddRange([0x10, 0, 0, 0]); // flags (alpha), reserved
        bytes.AddRange([(byte)(width - 1), (byte)((width - 1) >> 8), (byte)((width - 1) >> 16)]);
        bytes.AddRange([(byte)(height - 1), (byte)((height - 1) >> 8), (byte)((height - 1) >> 16)]);
        return [.. bytes];
    }

    private static List<byte> RiffHeader(string chunk)
    {
        var bytes = new List<byte>();
        bytes.AddRange("RIFF"u8.ToArray());
        bytes.AddRange([0x40, 0, 0, 0]);
        bytes.AddRange("WEBP"u8.ToArray());
        bytes.AddRange(System.Text.Encoding.ASCII.GetBytes(chunk));
        return bytes;
    }

    private static byte[] BigEndian(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private static MapImageHeaderInfo? Read(byte[] bytes) => MapImageHeader.Read(new MemoryStream(bytes));

    [TestMethod]
    public void Read_Png_ReturnsTypeAndSize()
    {
        var info = Read(Png(4000, 3000));
        Assert.AreEqual(new MapImageHeaderInfo(MapImageHeader.Png, 4000, 3000), info);
    }

    [TestMethod]
    [DataRow((byte)0xC0)] // baseline
    [DataRow((byte)0xC1)] // extended sequential
    [DataRow((byte)0xC2)] // progressive
    public void Read_Jpeg_SkipsSegmentsToFrameHeader(byte frameMarker)
    {
        var info = Read(Jpeg(1920, 1080, frameMarker));
        Assert.AreEqual(new MapImageHeaderInfo(MapImageHeader.Jpeg, 1920, 1080), info);
    }

    [TestMethod]
    public void Read_JpegFromStreamThatCannotSeek_ReturnsSize()
    {
        var info = MapImageHeader.Read(new ForwardOnlyStream(Jpeg(800, 600, app1Length: 60000)));
        Assert.AreEqual(new MapImageHeaderInfo(MapImageHeader.Jpeg, 800, 600), info);
    }

    [TestMethod]
    public void Read_JpegCutOffBeforeFrameHeader_ReturnsNull()
    {
        var bytes = Jpeg(800, 600);
        Assert.IsNull(Read(bytes[..100]));
    }

    [TestMethod]
    public void Read_JpegWithScanBeforeFrameHeader_ReturnsNull()
    {
        byte[] bytes = [0xFF, 0xD8, 0xFF, 0xDA, 0x00, 0x04, 0x00, 0x00, 0xFF, 0xD9];
        Assert.IsNull(Read(bytes));
    }

    [TestMethod]
    public void Read_WebPLossy_ReturnsSize()
    {
        Assert.AreEqual(new MapImageHeaderInfo(MapImageHeader.WebP, 4000, 4000), Read(WebPLossy(4000, 4000)));
    }

    [TestMethod]
    public void Read_WebPLossless_ReturnsSize()
    {
        Assert.AreEqual(new MapImageHeaderInfo(MapImageHeader.WebP, 1234, 567), Read(WebPLossless(1234, 567)));
    }

    [TestMethod]
    public void Read_WebPExtended_ReturnsCanvasSize()
    {
        Assert.AreEqual(new MapImageHeaderInfo(MapImageHeader.WebP, 9000, 70000), Read(WebPExtended(9000, 70000)));
    }

    [TestMethod]
    public void Read_Gif_ReturnsNull()
    {
        Assert.IsNull(Read("GIF89a\x01\x00\x01\x00\x00\x00\x00"u8.ToArray()));
    }

    [TestMethod]
    public void Read_Text_ReturnsNull()
    {
        Assert.IsNull(Read("<svg xmlns='http://www.w3.org/2000/svg'></svg>"u8.ToArray()));
    }

    [TestMethod]
    public void Read_Empty_ReturnsNull()
    {
        Assert.IsNull(Read([]));
    }

    [TestMethod]
    public void Read_PngWithZeroWidth_ReturnsNull()
    {
        Assert.IsNull(Read(Png(0, 100)));
    }

    /// <summary>A stream that reads forward only, as a browser upload does.</summary>
    private sealed class ForwardOnlyStream(byte[] bytes) : Stream
    {
        private readonly MemoryStream _inner = new(bytes);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, Math.Min(count, 7));
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
