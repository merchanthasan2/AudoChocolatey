using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Text.RegularExpressions;

namespace QuantumUpdater.Services;

/// <summary>
/// Pure C# icon decoder, PNG encoder, and homepage icon ranker.
/// Ensures multi-resolution ICO frames, 32-bit DIB masks, and high-res website icons
/// produce crisp transparent PNGs instead of blurry 16 px or zero-alpha bitmaps.
/// </summary>
public static partial class IconCodec
{
    private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static readonly Regex LinkTagRegex = new(
        @"<link\b([^>]+)>",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex MetaTagRegex = new(
        @"<meta\b([^>]+)>",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex AttrRegex = new(
        @"([a-zA-Z0-9:-]+)\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>True when bytes begin with an 8-byte PNG signature.</summary>
    public static bool IsPng(ReadOnlySpan<byte> data) =>
        data.Length >= 8 && data[..8].SequenceEqual(PngSignature);

    /// <summary>Reads width and height from a valid PNG buffer.</summary>
    public static bool TryGetPngDimensions(ReadOnlySpan<byte> data, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (!IsPng(data) || data.Length < 24)
        {
            return false;
        }

        if (data[12] != (byte)'I' || data[13] != (byte)'H' || data[14] != (byte)'D' || data[15] != (byte)'R')
        {
            return false;
        }

        width = BinaryPrimitives.ReadInt32BigEndian(data.Slice(16, 4));
        height = BinaryPrimitives.ReadInt32BigEndian(data.Slice(20, 4));
        return width > 0 && height > 0;
    }

    /// <summary>
    /// Selects the highest-resolution frame from an ICO payload and returns valid PNG bytes.
    /// Supports both PNG-compressed Vista+ frames and DIB (32/24/8/4/1 bpp + AND mask) frames.
    /// </summary>
    public static byte[]? DecodeBestIcoFrameToPng(ReadOnlySpan<byte> icoBytes, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (icoBytes.Length < 6)
        {
            return null;
        }

        ushort reserved = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.Slice(0, 2));
        ushort type = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.Slice(2, 2));
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.Slice(4, 2));
        if (reserved != 0 || type != 1 || count == 0 || icoBytes.Length < 6 + count * 16)
        {
            return null;
        }

        var candidates = new List<(int Score, int Width, int Height, int Offset, int Size)>();
        for (int i = 0; i < count; i++)
        {
            int entryOff = 6 + i * 16;
            int w = icoBytes[entryOff] == 0 ? 256 : icoBytes[entryOff];
            int h = icoBytes[entryOff + 1] == 0 ? 256 : icoBytes[entryOff + 1];
            ushort bpp = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.Slice(entryOff + 6, 2));
            int size = (int)BinaryPrimitives.ReadUInt32LittleEndian(icoBytes.Slice(entryOff + 8, 4));
            int offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(icoBytes.Slice(entryOff + 12, 4));

            if (size <= 0 || offset < 6 || (long)offset + size > icoBytes.Length)
            {
                continue;
            }

            // Prefer 48..256 px and 32-bit/PNG over small 16 px or indexed frames.
            int effectiveBpp = bpp == 0 ? 32 : bpp;
            int score = (Math.Min(w, 256) * Math.Min(h, 256)) * 64 + effectiveBpp;
            candidates.Add((score, w, h, offset, size));
        }

        foreach (var cand in candidates.OrderByDescending(c => c.Score))
        {
            var frame = icoBytes.Slice(cand.Offset, cand.Size);
            if (IsPng(frame))
            {
                if (TryGetPngDimensions(frame, out width, out height))
                {
                    return frame.ToArray();
                }

                width = cand.Width;
                height = cand.Height;
                return frame.ToArray();
            }

            var png = DecodeBmpIcoFrameToPng(frame, out int bw, out int bh);
            if (png is not null)
            {
                width = bw;
                height = bh;
                return png;
            }
        }

        return null;
    }

    private static byte[]? DecodeBmpIcoFrameToPng(ReadOnlySpan<byte> dib, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (dib.Length < 40)
        {
            return null;
        }

        uint headerSize = BinaryPrimitives.ReadUInt32LittleEndian(dib.Slice(0, 4));
        if (headerSize < 40 || headerSize > dib.Length)
        {
            return null;
        }

        int w = BinaryPrimitives.ReadInt32LittleEndian(dib.Slice(4, 4));
        int hRaw = BinaryPrimitives.ReadInt32LittleEndian(dib.Slice(8, 4));
        ushort bpp = BinaryPrimitives.ReadUInt16LittleEndian(dib.Slice(14, 2));
        uint compression = BinaryPrimitives.ReadUInt32LittleEndian(dib.Slice(16, 4));
        uint colorsUsed = BinaryPrimitives.ReadUInt32LittleEndian(dib.Slice(32, 4));

        // In ICO DIBs, biHeight includes BOTH XOR color mask and AND transparency mask.
        int h = Math.Abs(hRaw) / 2;
        if (w <= 0 || h <= 0 || w > 512 || h > 512 || (compression != 0 && compression != 3))
        {
            return null;
        }

        int paletteCount = bpp <= 8 ? (int)(colorsUsed > 0 ? colorsUsed : (1u << bpp)) : 0;
        int paletteOffset = (int)headerSize;
        int paletteBytes = paletteCount * 4;
        if (paletteOffset + paletteBytes > dib.Length)
        {
            return null;
        }

        int xorStride = ((w * bpp + 31) / 32) * 4;
        int xorOffset = paletteOffset + paletteBytes;
        int xorBytes = xorStride * h;
        if (xorOffset + xorBytes > dib.Length)
        {
            return null;
        }

        int andStride = ((w + 31) / 32) * 4;
        int andOffset = xorOffset + xorBytes;
        bool hasAndMask = andOffset + andStride * h <= dib.Length;

        var rgba = new byte[w * h * 4];
        bool hasAnyAlpha = false;

        for (int y = 0; y < h; y++)
        {
            int srcRow = hRaw > 0 ? (h - 1 - y) : y;
            int rowStart = xorOffset + srcRow * xorStride;
            int maskRowStart = andOffset + srcRow * andStride;

            for (int x = 0; x < w; x++)
            {
                byte r = 0, g = 0, b = 0, a = 255;
                if (bpp == 32)
                {
                    int p = rowStart + x * 4;
                    b = dib[p];
                    g = dib[p + 1];
                    r = dib[p + 2];
                    a = dib[p + 3];
                    if (a != 0) hasAnyAlpha = true;
                }
                else if (bpp == 24)
                {
                    int p = rowStart + x * 3;
                    b = dib[p];
                    g = dib[p + 1];
                    r = dib[p + 2];
                }
                else if (bpp is 8 or 4 or 1)
                {
                    int idx = bpp switch
                    {
                        8 => dib[rowStart + x],
                        4 => (dib[rowStart + (x >> 1)] >> ((x & 1) == 0 ? 4 : 0)) & 0x0F,
                        _ => (dib[rowStart + (x >> 3)] >> (7 - (x & 7))) & 0x01,
                    };
                    if (idx < paletteCount)
                    {
                        int p = paletteOffset + idx * 4;
                        b = dib[p];
                        g = dib[p + 1];
                        r = dib[p + 2];
                    }
                }
                else
                {
                    return null;
                }

                bool maskedTransparent = false;
                if (hasAndMask)
                {
                    int maskByte = dib[maskRowStart + (x >> 3)];
                    maskedTransparent = ((maskByte >> (7 - (x & 7))) & 1) != 0;
                }

                if (bpp < 32 && maskedTransparent)
                {
                    a = 0;
                }

                int dst = (y * w + x) * 4;
                rgba[dst] = r;
                rgba[dst + 1] = g;
                rgba[dst + 2] = b;
                rgba[dst + 3] = a;
            }
        }

        // Legacy 32-bit DIBs sometimes leave all alpha bytes at 0 and store transparency in AND mask.
        if (bpp == 32 && !hasAnyAlpha)
        {
            for (int y = 0; y < h; y++)
            {
                int srcRow = hRaw > 0 ? (h - 1 - y) : y;
                int maskRowStart = andOffset + srcRow * andStride;
                for (int x = 0; x < w; x++)
                {
                    bool transparent = hasAndMask && (((dib[maskRowStart + (x >> 3)] >> (7 - (x & 7))) & 1) != 0);
                    rgba[(y * w + x) * 4 + 3] = transparent ? (byte)0 : (byte)255;
                }
            }
        }

        width = w;
        height = h;
        return EncodeRgbaToPng(rgba, w, h);
    }

    /// <summary>
    /// Converts top-down BGRA pixels (plus optional 32-bit BGRA mask DIB) into straight RGBA PNG bytes.
    /// Fixes zero-alpha legacy HICONs using the mask bitmap instead of producing invisible icons.
    /// </summary>
    public static byte[] NormalizeBgraAndEncodePng(byte[] bgraTopDown, byte[]? maskBgraTopDown, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(bgraTopDown);
        if (width <= 0 || height <= 0 || bgraTopDown.Length < width * height * 4)
        {
            throw new ArgumentException("Invalid image buffer dimensions.");
        }

        bool hasNonZeroAlpha = false;
        for (int i = 3; i < width * height * 4; i += 4)
        {
            if (bgraTopDown[i] != 0)
            {
                hasNonZeroAlpha = true;
                break;
            }
        }

        var rgba = new byte[width * height * 4];
        bool useMask = !hasNonZeroAlpha && maskBgraTopDown is not null && maskBgraTopDown.Length >= width * height * 4;

        for (int i = 0; i < width * height * 4; i += 4)
        {
            byte b = bgraTopDown[i];
            byte g = bgraTopDown[i + 1];
            byte r = bgraTopDown[i + 2];
            byte a = bgraTopDown[i + 3];

            if (!hasNonZeroAlpha)
            {
                if (useMask)
                {
                    // AND mask: non-zero pixel (white=255) is transparent background; 0 (black) is opaque icon pixel.
                    bool transparent = maskBgraTopDown![i] > 127 || maskBgraTopDown[i + 1] > 127 || maskBgraTopDown[i + 2] > 127;
                    a = transparent ? (byte)0 : (byte)255;
                }
                else
                {
                    a = 255;
                }
            }

            rgba[i] = r;
            rgba[i + 1] = g;
            rgba[i + 2] = b;
            rgba[i + 3] = a;
        }

        return EncodeRgbaToPng(rgba, width, height);
    }

    /// <summary>Encodes top-down straight RGBA bytes to a spec-compliant 32-bit PNG.</summary>
    public static byte[] EncodeRgbaToPng(ReadOnlySpan<byte> rgbaTopDown, int width, int height)
    {
        if (width <= 0 || height <= 0 || rgbaTopDown.Length < width * height * 4)
        {
            throw new ArgumentException("Invalid RGBA pixel buffer.");
        }

        int stride = width * 4;
        byte[] rawScanlines = new byte[height * (stride + 1)];
        for (int y = 0; y < height; y++)
        {
            int dstRow = y * (stride + 1);
            rawScanlines[dstRow] = 0; // Filter type 0 (None)
            rgbaTopDown.Slice(y * stride, stride).CopyTo(rawScanlines.AsSpan(dstRow + 1, stride));
        }

        byte[] idatPayload;
        using (var compressed = new MemoryStream())
        {
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(rawScanlines, 0, rawScanlines.Length);
            }
            idatPayload = compressed.ToArray();
        }

        byte[] ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), height);
        ihdr[8] = 8;  // 8-bit depth
        ihdr[9] = 6;  // RGBA
        ihdr[10] = 0; // Deflate
        ihdr[11] = 0; // Adaptive filter
        ihdr[12] = 0; // No interlace

        using var ms = new MemoryStream(64 + idatPayload.Length);
        ms.Write(PngSignature, 0, PngSignature.Length);
        WriteChunk(ms, "IHDR"u8, ihdr);
        WriteChunk(ms, "IDAT"u8, idatPayload);
        WriteChunk(ms, "IEND"u8, ReadOnlySpan<byte>.Empty);
        return ms.ToArray();
    }

    /// <summary>
    /// Extracts and ranks candidate HTTPS icon URLs from HTML metadata, strongly preferring
    /// high-res Apple Touch Icons and sized PNGs before falling back to /favicon.ico.
    /// </summary>
    public static IReadOnlyList<Uri> RankHomepageIconCandidates(string html, Uri pageUri)
    {
        ArgumentNullException.ThrowIfNull(pageUri);
        var scored = new Dictionary<string, (Uri Uri, int Score)>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(html))
        {
            foreach (Match m in LinkTagRegex.Matches(html))
            {
                var attrs = ParseAttributes(m.Groups[1].Value);
                if (!attrs.TryGetValue("rel", out var rel) || !attrs.TryGetValue("href", out var href))
                {
                    continue;
                }

                if (!rel.Contains("icon", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!TryResolveHttpsIcon(pageUri, href, out var uri))
                {
                    continue;
                }

                var lowerPath = uri.AbsolutePath.ToLowerInvariant();
                if (lowerPath.EndsWith(".svg", StringComparison.Ordinal))
                {
                    continue;
                }

                int score = 100;
                if (rel.Contains("apple-touch-icon", StringComparison.OrdinalIgnoreCase))
                {
                    score += 450;
                }
                if (lowerPath.EndsWith(".png", StringComparison.Ordinal))
                {
                    score += 220;
                }
                else if (lowerPath.EndsWith(".ico", StringComparison.Ordinal))
                {
                    score += 40;
                }

                if (attrs.TryGetValue("sizes", out var sizes))
                {
                    int maxDim = ParseMaxDimension(sizes);
                    if (maxDim >= 64)
                    {
                        score += Math.Min(maxDim, 256) * 4;
                    }
                    else if (maxDim is > 0 and <= 24)
                    {
                        score -= 300;
                    }
                    else if (maxDim > 24)
                    {
                        score += maxDim * 2;
                    }
                }

                AddCandidate(scored, uri, score);
            }

            foreach (Match m in MetaTagRegex.Matches(html))
            {
                var attrs = ParseAttributes(m.Groups[1].Value);
                attrs.TryGetValue("property", out var prop);
                attrs.TryGetValue("name", out var name);
                var key = prop ?? name ?? string.Empty;
                if (!string.Equals(key, "og:image", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(key, "twitter:image", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!attrs.TryGetValue("content", out var content) || !TryResolveHttpsIcon(pageUri, content, out var uri))
                {
                    continue;
                }

                var path = uri.AbsolutePath.ToLowerInvariant();
                if (!path.EndsWith(".png", StringComparison.Ordinal) && !path.EndsWith(".jpg", StringComparison.Ordinal) && !path.EndsWith(".jpeg", StringComparison.Ordinal))
                {
                    continue;
                }

                int score = path.Contains("logo", StringComparison.Ordinal) || path.Contains("icon", StringComparison.Ordinal) ? 260 : 90;
                AddCandidate(scored, uri, score);
            }
        }

        if (Uri.TryCreate(pageUri.GetLeftPart(UriPartial.Authority) + "/apple-touch-icon.png", UriKind.Absolute, out var appleFallback)
            && appleFallback.Scheme == Uri.UriSchemeHttps)
        {
            AddCandidate(scored, appleFallback, 150);
        }

        if (Uri.TryCreate(pageUri.GetLeftPart(UriPartial.Authority) + "/favicon.ico", UriKind.Absolute, out var favFallback)
            && favFallback.Scheme == Uri.UriSchemeHttps)
        {
            AddCandidate(scored, favFallback, 10);
        }

        return scored.Values
            .OrderByDescending(v => v.Score)
            .Select(v => v.Uri)
            .ToList();
    }

    private static void AddCandidate(Dictionary<string, (Uri Uri, int Score)> map, Uri uri, int score)
    {
        if (map.TryGetValue(uri.AbsoluteUri, out var existing) && existing.Score >= score)
        {
            return;
        }
        map[uri.AbsoluteUri] = (uri, score);
    }

    private static bool TryResolveHttpsIcon(Uri baseUri, string rawHref, out Uri resolved)
    {
        resolved = null!;
        var decoded = WebUtility.HtmlDecode(rawHref).Trim();
        if (string.IsNullOrEmpty(decoded) || decoded.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!Uri.TryCreate(baseUri, decoded, out var candidate) || candidate.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        resolved = candidate;
        return true;
    }

    private static Dictionary<string, string> ParseAttributes(string raw)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in AttrRegex.Matches(raw))
        {
            var name = match.Groups[1].Value;
            var val = match.Groups[2].Success ? match.Groups[2].Value
                : match.Groups[3].Success ? match.Groups[3].Value
                : match.Groups[4].Value;
            dict[name] = val;
        }
        return dict;
    }

    private static int ParseMaxDimension(string sizes)
    {
        int best = 0;
        foreach (var token in sizes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            int x = token.IndexOf('x', StringComparison.OrdinalIgnoreCase);
            if (x > 0 && int.TryParse(token[..x], out int w))
            {
                best = Math.Max(best, w);
            }
        }
        return best;
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        output.Write(len);
        output.Write(type);
        if (!data.IsEmpty)
        {
            output.Write(data);
        }

        uint crc = 0xFFFFFFFFu;
        crc = UpdateCrc(crc, type);
        crc = UpdateCrc(crc, data);
        crc ^= 0xFFFFFFFFu;

        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        output.Write(crcBytes);
    }

    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (byte b in bytes)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }
        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }
            table[n] = c;
        }
        return table;
    }
}
