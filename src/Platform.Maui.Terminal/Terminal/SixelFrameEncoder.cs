using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using SkiaSharp;

namespace Platform.Maui.Terminal.Terminal;

/// <summary>
/// High-performance native C# DEC Sixel graphics encoder with 256-color palette quantization,
/// 64KB RGB565 lookup table, single-pass 6-pixel band mask construction,
/// per-band Sixel payload caching, RLE compression, and VT synchronized output.
/// </summary>
public sealed class SixelFrameEncoder : ITerminalFrameEncoder
{
    private const int MaxPaletteColors = 256;
    private const int CubeSteps = 6; // 6x6x6 = 216 colors (indices 0..215)
    private const int GraySteps = 24; // indices 216..239
    private const int DynamicBaseIndex = 240; // indices 240..255 for exact high-frequency UI colors

    private readonly uint[] _paletteRgb = new uint[MaxPaletteColors];
    private readonly byte[] _rgb565Lut = new byte[65536];
    private readonly string[] _colorSelectStrings = new string[MaxPaletteColors];
    private readonly string[] _paletteDefStrings = new string[MaxPaletteColors];

    private ulong[] _previousBandHash1 = [];
    private ulong[] _previousBandHash2 = [];
    private string[] _cachedBandPayloads = [];
    private ulong[] _cachedBandColorBits = []; // 4 ulongs (256 bits) per band
    private int _previousWidth;
    private int _previousHeight;

    private readonly StringBuilder _frameSb = new(256 * 1024);
    private readonly StringBuilder _bandSb = new(8 * 1024);
    private byte[] _asciiBuffer = new byte[512 * 1024];

    public string Name => "Sixel";

    public bool UseSynchronizedOutput { get; set; } = true;

    public bool EnableBandDiffing { get; set; } = true;

    public SixelFrameEncoder()
    {
        InitializeStaticPalette();
    }

    private void InitializeStaticPalette()
    {
        int idx = 0;
        ReadOnlySpan<byte> levels = [0, 51, 102, 153, 204, 255];
        for (int r = 0; r < CubeSteps; r++)
        {
            for (int g = 0; g < CubeSteps; g++)
            {
                for (int b = 0; b < CubeSteps; b++)
                {
                    SetPaletteSlot(idx++, levels[r], levels[g], levels[b]);
                }
            }
        }

        for (int i = 0; i < GraySteps; i++)
        {
            byte v = (byte)Math.Clamp(8 + i * 10, 0, 255);
            SetPaletteSlot(idx++, v, v, v);
        }

        // Default common dark/light & dark-cyan UI theme slots in 240..255
        ReadOnlySpan<(byte R, byte G, byte B)> uiDefaults =
        [
            (15, 23, 42),    // Slate 900
            (30, 41, 59),    // Slate 800
            (51, 65, 85),    // Slate 700
            (5, 11, 20),     // Cyber Dark Background (#050B14)
            (148, 163, 184), // Slate 400
            (226, 232, 240), // Slate 200
            (248, 250, 252), // Slate 50
            (81, 43, 212),   // MAUI Purple #512BD4
            (59, 130, 246),  // Blue 500
            (16, 185, 129),  // Emerald 500
            (245, 158, 11),  // Amber 500
            (239, 68, 68),   // Red 500
            (99, 102, 241),  // Indigo 500
            (10, 21, 38),    // Cyber Dark Panel (#0A1526)
            (6, 182, 212),   // Cyan 500 (#06B6D4)
            (34, 211, 238)   // Cyan 400 (#22D3EE)
        ];

        for (int i = 0; i < uiDefaults.Length && idx < MaxPaletteColors; i++)
        {
            var c = uiDefaults[i];
            SetPaletteSlot(idx++, c.R, c.G, c.B);
        }

        // Precompute 64KB RGB565 -> palette index lookup table
        for (int r5 = 0; r5 < 32; r5++)
        {
            byte r = (byte)((r5 << 3) | (r5 >> 2));
            for (int g6 = 0; g6 < 64; g6++)
            {
                byte g = (byte)((g6 << 2) | (g6 >> 4));
                for (int b5 = 0; b5 < 32; b5++)
                {
                    byte b = (byte)((b5 << 3) | (b5 >> 2));
                    int rgb565 = (r5 << 11) | (g6 << 5) | b5;
                    _rgb565Lut[rgb565] = ComputePaletteIndexSlow(r, g, b);
                }
            }
        }

        // Ensure UI theme colors in 240..255 map directly in the RGB565 LUT
        for (int i = DynamicBaseIndex; i < MaxPaletteColors; i++)
        {
            uint rgb = _paletteRgb[i];
            byte r = (byte)((rgb >> 16) & 0xFF);
            byte g = (byte)((rgb >> 8) & 0xFF);
            byte b = (byte)(rgb & 0xFF);
            int rgb565 = ((r >> 3) << 11) | ((g >> 2) << 5) | (b >> 3);
            _rgb565Lut[rgb565] = (byte)i;
        }
    }

    private void SetPaletteSlot(int index, byte r, byte g, byte b)
    {
        _paletteRgb[index] = PackRgb(r, g, b);
        int r100 = (r * 100) / 255;
        int g100 = (g * 100) / 255;
        int b100 = (b * 100) / 255;
        _colorSelectStrings[index] = $"#{index}";
        _paletteDefStrings[index] = $"#{index};2;{r100};{g100};{b100}";
    }

    private byte ComputePaletteIndexSlow(byte r, byte g, byte b)
    {
        uint packed = PackRgb(r, g, b);
        for (int i = DynamicBaseIndex; i < MaxPaletteColors; i++)
        {
            if (_paletteRgb[i] == packed)
                return (byte)i;
        }

        int maxDiff = Math.Max(Math.Abs(r - g), Math.Max(Math.Abs(g - b), Math.Abs(r - b)));
        if (maxDiff <= 6 && r >= 8 && r <= 238)
        {
            int grayIdx = (r - 8 + 5) / 10;
            if ((uint)grayIdx < GraySteps)
                return (byte)(216 + grayIdx);
        }

        int ri = (r * 5 + 127) / 255;
        int gi = (g * 5 + 127) / 255;
        int bi = (b * 5 + 127) / 255;
        return (byte)(ri * 36 + gi * 6 + bi);
    }

    public void ResetState()
    {
        _previousBandHash1 = [];
        _previousBandHash2 = [];
        _cachedBandPayloads = [];
        _cachedBandColorBits = [];
        _previousWidth = 0;
        _previousHeight = 0;
    }

    public string EncodeToString(
        SKBitmap bitmap,
        int startCellX = 1,
        int startCellY = 1,
        bool forceFullFrame = false)
    {
        using var ms = new MemoryStream(Math.Max(4096, bitmap.Width * bitmap.Height / 2));
        EncodeFrame(bitmap, ms, startCellX, startCellY, forceFullFrame);
        return Encoding.ASCII.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    public unsafe void EncodeFrame(
        SKBitmap bitmap,
        Stream outputStream,
        int startCellX = 1,
        int startCellY = 1,
        bool forceFullFrame = false)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        ArgumentNullException.ThrowIfNull(outputStream);

        int width = bitmap.Width;
        int height = bitmap.Height;
        if (width <= 0 || height <= 0)
            return;

        int bandCount = (height + 5) / 6;
        bool canReuseBands = _previousWidth == width
                             && _previousHeight == height
                             && _previousBandHash1.Length == bandCount
                             && _cachedBandPayloads.Length == bandCount;

        if (!canReuseBands)
        {
            _previousBandHash1 = new ulong[bandCount];
            _previousBandHash2 = new ulong[bandCount];
            _cachedBandPayloads = new string[bandCount];
            _cachedBandColorBits = new ulong[bandCount * 4];
            _previousWidth = width;
            _previousHeight = height;
            forceFullFrame = true;
        }

        IntPtr pixelsPtr = bitmap.GetPixels();
        SKColorType colorType = bitmap.ColorType;
        int rowBytes = bitmap.RowBytes;
        bool fastPointerPath = pixelsPtr != IntPtr.Zero
                               && (colorType == SKColorType.Bgra8888 || colorType == SKColorType.Rgba8888);
        bool isBgra = colorType == SKColorType.Bgra8888;
        byte* basePtr = fastPointerPath ? (byte*)pixelsPtr : null;

        Span<bool> bandNeedsEncode = bandCount <= 512 ? stackalloc bool[bandCount] : new bool[bandCount];
        bool anyBandChanged = false;

        if (fastPointerPath)
        {
            for (int band = 0; band < bandCount; band++)
            {
                int yStart = band * 6;
                int rowsInBand = Math.Min(6, height - yStart);
                ComputeBandRawHash(basePtr, rowBytes, yStart, rowsInBand, width, out ulong h1, out ulong h2);

                if (!canReuseBands
                    || _previousBandHash1[band] != h1
                    || _previousBandHash2[band] != h2
                    || string.IsNullOrEmpty(_cachedBandPayloads[band]))
                {
                    bandNeedsEncode[band] = true;
                    anyBandChanged = true;
                    _previousBandHash1[band] = h1;
                    _previousBandHash2[band] = h2;
                }
            }
        }
        else
        {
            bandNeedsEncode.Fill(true);
            anyBandChanged = true;
        }

        if (!forceFullFrame && EnableBandDiffing && canReuseBands && !anyBandChanged)
        {
            return;
        }

        if (anyBandChanged)
        {
            byte[] indexedBand = ArrayPool<byte>.Shared.Rent(6 * width);
            byte[] allBandMasks = ArrayPool<byte>.Shared.Rent(MaxPaletteColors * width);

            Span<byte> activeBandColors = stackalloc byte[MaxPaletteColors];
            Span<bool> bandColorSeen = stackalloc bool[MaxPaletteColors];
            Span<int> colorMinX = stackalloc int[MaxPaletteColors];
            Span<int> colorMaxX = stackalloc int[MaxPaletteColors];

            try
            {
                for (int band = 0; band < bandCount; band++)
                {
                    if (!bandNeedsEncode[band])
                        continue;

                    int yStart = band * 6;
                    int rowsInBand = Math.Min(6, height - yStart);

                    QuantizeBand(bitmap, basePtr, isBgra, rowBytes, yStart, rowsInBand, width, indexedBand);

                    bandColorSeen.Clear();
                    int activeCount = 0;
                    ulong usedBits0 = 0, usedBits1 = 0, usedBits2 = 0, usedBits3 = 0;

                    // Single pass over the 6 * width pixels of this band to build all active color masks
                    for (int r = 0; r < rowsInBand; r++)
                    {
                        byte bit = (byte)(1 << r);
                        int rowOffset = r * width;
                        for (int x = 0; x < width; x++)
                        {
                            byte c = indexedBand[rowOffset + x];
                            int maskBase = c * width;
                            if (!bandColorSeen[c])
                            {
                                bandColorSeen[c] = true;
                                activeBandColors[activeCount++] = c;
                                colorMinX[c] = x;
                                colorMaxX[c] = x;
                                allBandMasks.AsSpan(maskBase, width).Clear();

                                int bucket = c >> 6;
                                ulong cBit = 1UL << (c & 63);
                                if (bucket == 0) usedBits0 |= cBit;
                                else if (bucket == 1) usedBits1 |= cBit;
                                else if (bucket == 2) usedBits2 |= cBit;
                                else usedBits3 |= cBit;
                            }
                            else
                            {
                                if (x < colorMinX[c]) colorMinX[c] = x;
                                if (x > colorMaxX[c]) colorMaxX[c] = x;
                            }

                            allBandMasks[maskBase + x] |= bit;
                        }
                    }

                    int bitsOffset = band * 4;
                    _cachedBandColorBits[bitsOffset] = usedBits0;
                    _cachedBandColorBits[bitsOffset + 1] = usedBits1;
                    _cachedBandColorBits[bitsOffset + 2] = usedBits2;
                    _cachedBandColorBits[bitsOffset + 3] = usedBits3;

                    _bandSb.Clear();
                    for (int ci = 0; ci < activeCount; ci++)
                    {
                        byte colorIdx = activeBandColors[ci];
                        int minX = colorMinX[colorIdx];
                        int maxX = colorMaxX[colorIdx];

                        if (ci > 0)
                            _bandSb.Append('$');

                        _bandSb.Append(_colorSelectStrings[colorIdx]);
                        EncodeBandRle(_bandSb, allBandMasks.AsSpan(colorIdx * width, maxX + 1), minX, maxX);
                    }

                    _cachedBandPayloads[band] = _bandSb.ToString();
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(indexedBand);
                ArrayPool<byte>.Shared.Return(allBandMasks);
            }
        }

        // Union used palette colors across all bands in the frame
        ulong frameBits0 = 0, frameBits1 = 0, frameBits2 = 0, frameBits3 = 0;
        for (int band = 0; band < bandCount; band++)
        {
            int bitsOffset = band * 4;
            frameBits0 |= _cachedBandColorBits[bitsOffset];
            frameBits1 |= _cachedBandColorBits[bitsOffset + 1];
            frameBits2 |= _cachedBandColorBits[bitsOffset + 2];
            frameBits3 |= _cachedBandColorBits[bitsOffset + 3];
        }

        var sb = _frameSb;
        sb.Clear();

        if (UseSynchronizedOutput)
            sb.Append("\x1b[?2026h");

        // Position cursor at top-left cell
        sb.Append("\x1b[");
        sb.Append(Math.Max(1, startCellY));
        sb.Append(';');
        sb.Append(Math.Max(1, startCellX));
        sb.Append('H');

        // Enter Sixel DCS mode: P1=0 (aspect), P2=0 (opaque background), P3=0
        // Raster attributes: "1;1;<width>;<height>
        sb.Append("\x1bP0;0;0q\"1;1;");
        sb.Append(width);
        sb.Append(';');
        sb.Append(height);

        EmitPaletteDefinitions(sb, frameBits0, 0);
        EmitPaletteDefinitions(sb, frameBits1, 64);
        EmitPaletteDefinitions(sb, frameBits2, 128);
        EmitPaletteDefinitions(sb, frameBits3, 192);

        for (int band = 0; band < bandCount; band++)
        {
            sb.Append(_cachedBandPayloads[band]);
            if (band < bandCount - 1)
                sb.Append('-');
        }

        // String Terminator (ST)
        sb.Append("\x1b\\");

        if (UseSynchronizedOutput)
            sb.Append("\x1b[?2026l");

        if (_asciiBuffer.Length < sb.Length)
        {
            _asciiBuffer = new byte[Math.Max(sb.Length, _asciiBuffer.Length * 2)];
        }

        int byteCount = Encoding.ASCII.GetBytes(sb.ToString(), 0, sb.Length, _asciiBuffer, 0);
        outputStream.Write(_asciiBuffer, 0, byteCount);
        outputStream.Flush();
    }

    private void EmitPaletteDefinitions(StringBuilder sb, ulong bits, int baseIndex)
    {
        while (bits != 0)
        {
            int bitPos = BitOperations.TrailingZeroCount(bits);
            sb.Append(_paletteDefStrings[baseIndex + bitPos]);
            bits &= bits - 1;
        }
    }

    private static unsafe void ComputeBandRawHash(
        byte* basePtr,
        int rowBytes,
        int yStart,
        int rowsInBand,
        int width,
        out ulong hash1,
        out ulong hash2)
    {
        ulong h1 = 14695981039346656037UL;
        ulong h2 = 0x9E3779B97F4A7C15UL;
        int byteWidth = width * 4;
        int u64Count = byteWidth >> 3;

        for (int r = 0; r < rowsInBand; r++)
        {
            byte* rowPtr = basePtr + (yStart + r) * rowBytes;
            ulong* u64Ptr = (ulong*)rowPtr;
            for (int i = 0; i < u64Count; i++)
            {
                ulong v = u64Ptr[i];
                h1 = (h1 ^ v) * 1099511628211UL;
                h2 = (h2 + v) * 0xBF58476D1CE4E5B9UL;
            }

            for (int b = u64Count << 3; b < byteWidth; b++)
            {
                h1 = (h1 ^ rowPtr[b]) * 1099511628211UL;
            }
        }

        hash1 = h1;
        hash2 = h2;
    }

    private static void EncodeBandRle(StringBuilder sb, ReadOnlySpan<byte> masks, int minX, int maxX)
    {
        if (minX > maxX)
            return;

        int i = minX;
        int leadingZeros = minX;
        while (i <= maxX && masks[i] == 0)
        {
            leadingZeros++;
            i++;
        }

        if (leadingZeros > 0)
        {
            AppendRun(sb, '?', leadingZeros);
        }

        while (i <= maxX)
        {
            byte current = masks[i];
            int run = 1;
            while (i + run <= maxX && masks[i + run] == current)
            {
                run++;
            }

            AppendRun(sb, (char)(63 + current), run);
            i += run;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AppendRun(StringBuilder sb, char sixelChar, int run)
    {
        if (run >= 4)
        {
            sb.Append('!');
            sb.Append(run);
            sb.Append(sixelChar);
        }
        else
        {
            for (int k = 0; k < run; k++)
                sb.Append(sixelChar);
        }
    }

    private unsafe void QuantizeBand(
        SKBitmap bitmap,
        byte* basePtr,
        bool isBgra,
        int rowBytes,
        int yStart,
        int rowsInBand,
        int width,
        byte[] destBandIndices)
    {
        if (basePtr != null)
        {
            fixed (byte* destBase = destBandIndices)
            fixed (byte* lutPtr = _rgb565Lut)
            {
                uint prevPixel = 0x01020304u;
                byte prevIdx = 0;

                for (int r = 0; r < rowsInBand; r++)
                {
                    uint* srcRow = (uint*)(basePtr + (yStart + r) * rowBytes);
                    byte* dstRow = destBase + r * width;

                    for (int x = 0; x < width; x++)
                    {
                        uint pixel = srcRow[x];
                        if (pixel == prevPixel)
                        {
                            dstRow[x] = prevIdx;
                            continue;
                        }

                        prevPixel = pixel;
                        byte a = (byte)(pixel >> 24);
                        byte red, green, blue;
                        if (isBgra)
                        {
                            blue = (byte)pixel;
                            green = (byte)(pixel >> 8);
                            red = (byte)(pixel >> 16);
                        }
                        else
                        {
                            red = (byte)pixel;
                            green = (byte)(pixel >> 8);
                            blue = (byte)(pixel >> 16);
                        }

                        if (a < 255)
                        {
                            if (a < 16)
                            {
                                prevIdx = DynamicBaseIndex; // Slate 900 (#0F172A)
                                dstRow[x] = prevIdx;
                                continue;
                            }

                            // Composite over dark slate background (#0F172A)
                            red = (byte)((red * a + 15 * (255 - a)) / 255);
                            green = (byte)((green * a + 23 * (255 - a)) / 255);
                            blue = (byte)((blue * a + 42 * (255 - a)) / 255);
                        }

                        prevIdx = lutPtr[((red >> 3) << 11) | ((green >> 2) << 5) | (blue >> 3)];
                        dstRow[x] = prevIdx;
                    }
                }
            }
        }
        else
        {
            for (int r = 0; r < rowsInBand; r++)
            {
                int y = yStart + r;
                int destRow = r * width;
                for (int x = 0; x < width; x++)
                {
                    SKColor c = bitmap.GetPixel(x, y);
                    destBandIndices[destRow + x] = MapRgbToPaletteIndex(c.Red, c.Green, c.Blue);
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private byte MapRgbToPaletteIndex(byte r, byte g, byte b) =>
        _rgb565Lut[((r >> 3) << 11) | ((g >> 2) << 5) | (b >> 3)];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint PackRgb(byte r, byte g, byte b) =>
        ((uint)r << 16) | ((uint)g << 8) | b;
}
