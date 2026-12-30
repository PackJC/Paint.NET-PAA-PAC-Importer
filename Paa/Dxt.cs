using System.Buffers.Binary;

namespace OpenPAA.Paa;

/// <summary>
/// DXT block compression.
///
/// The encoder first looks for endpoints that reproduce a block exactly. Any block that came out of a DXT
/// texture has such endpoints, so the parts of a texture that were not edited are saved without further loss.
/// </summary>
public static class Dxt
{
    // Where each palette entry lies between the two endpoints, in order from the first to the second.
    private static ReadOnlySpan<byte> FourColorOrder => [0, 2, 3, 1];

    private static ReadOnlySpan<byte> ThreeColorOrder => [0, 2, 1];

    private static readonly SolverTable Table5 = new(5);
    private static readonly SolverTable Table6 = new(6);

    public static Image32 Decode(ReadOnlyMemory<byte> data, int width, int height, PaaFormat format)
    {
        Image32 image = new(width, height);
        int columns = (width + 3) / 4;
        int rows = (height + 3) / 4;
        int blockSize = format == PaaFormat.Dxt1 ? 8 : 16;

        Parallel.For(0, rows, row =>
        {
            ReadOnlySpan<byte> source = data.Span.Slice(row * columns * blockSize, columns * blockSize);
            Span<uint> block = stackalloc uint[16];
            Span<byte> alpha = stackalloc byte[8];
            for (int column = 0; column < columns; column++)
            {
                ReadOnlySpan<byte> bytes = source.Slice(column * blockSize, blockSize);
                DecodeColors(bytes[^8..], format == PaaFormat.Dxt1, block);
                if (format is PaaFormat.Dxt4 or PaaFormat.Dxt5)
                {
                    AlphaPalette(bytes[0], bytes[1], alpha);
                    ulong indices = BinaryPrimitives.ReadUInt64LittleEndian(bytes) >> 16;
                    for (int i = 0; i < 16; i++, indices >>= 3)
                    {
                        block[i] = (block[i] & 0xFFFFFF) | ((uint)alpha[(int)(indices & 7)] << 24);
                    }
                }
                else if (format is PaaFormat.Dxt2 or PaaFormat.Dxt3)
                {
                    ulong values = BinaryPrimitives.ReadUInt64LittleEndian(bytes);
                    for (int i = 0; i < 16; i++, values >>= 4)
                    {
                        block[i] = (block[i] & 0xFFFFFF) | ((uint)(values & 15) * 17 << 24);
                    }
                }

                for (int i = 0; i < 16; i++)
                {
                    int x = column * 4 + (i & 3);
                    int y = row * 4 + (i >> 2);
                    if (x < width && y < height)
                    {
                        BinaryPrimitives.WriteUInt32LittleEndian(image.Pixels.AsSpan((y * width + x) * 4, 4), block[i]);
                    }
                }
            }
        });

        return image;
    }

    /// <summary>Encodes to DXT1 or DXT5. In DXT1, pixels below half alpha become fully transparent.</summary>
    public static byte[] Encode(Image32 image, PaaFormat format, CancellationToken cancellation = default)
    {
        if (format is not (PaaFormat.Dxt1 or PaaFormat.Dxt5))
        {
            throw new ArgumentException("Only DXT1 and DXT5 can be written.", nameof(format));
        }

        int width = image.Width;
        int height = image.Height;
        int columns = (width + 3) / 4;
        int rows = (height + 3) / 4;
        int blockSize = format == PaaFormat.Dxt1 ? 8 : 16;
        byte[] output = new byte[format.GetDataSize(width, height)];

        Parallel.For(0, rows, new ParallelOptions { CancellationToken = cancellation }, row =>
        {
            Span<uint> block = stackalloc uint[16];
            for (int column = 0; column < columns; column++)
            {
                for (int i = 0; i < 16; i++)
                {
                    int x = Math.Min(column * 4 + (i & 3), width - 1);
                    int y = Math.Min(row * 4 + (i >> 2), height - 1);
                    block[i] = BinaryPrimitives.ReadUInt32LittleEndian(image.Pixels.AsSpan((y * width + x) * 4, 4));
                }

                Span<byte> target = output.AsSpan((row * columns + column) * blockSize, blockSize);
                if (format == PaaFormat.Dxt5)
                {
                    BinaryPrimitives.WriteUInt64LittleEndian(target, EncodeAlpha(block));
                }

                BinaryPrimitives.WriteUInt64LittleEndian(target[^8..], EncodeColors(block, format == PaaFormat.Dxt1));
            }
        });

        return output;
    }

    private static int Expand5(int value) => (value << 3) | (value >> 2);

    private static int Expand6(int value) => (value << 2) | (value >> 4);

    /// <summary>The value at a position between two endpoints: thirds, or halves for the three-colour blocks of DXT1.</summary>
    private static int Between(int a, int b, int position, int last) => last == 3
        ? position switch { 0 => a, 1 => (2 * a + b + 1) / 3, 2 => (a + 2 * b + 1) / 3, _ => b }
        : position switch { 0 => a, 1 => (a + b) / 2, _ => b };

    private static uint Unpack(int color) => (uint)(
        Expand5(color & 31) | (Expand6((color >> 5) & 63) << 8) | (Expand5(color >> 11) << 16)) | 0xFF000000;

    private static int Channel(uint color, int channel) => (int)(color >> (channel * 8)) & 255;

    /// <summary>Fills the palette for two endpoints and returns how many opaque colours it has.</summary>
    private static int Palette(int first, int second, bool dxt1, Span<uint> palette)
    {
        uint a = Unpack(first);
        uint b = Unpack(second);
        int last = dxt1 && first <= second ? 2 : 3;
        ReadOnlySpan<byte> order = last == 3 ? FourColorOrder : ThreeColorOrder;
        for (int position = 0; position <= last; position++)
        {
            uint color = 0xFF000000;
            for (int channel = 0; channel < 3; channel++)
            {
                color |= (uint)Between(Channel(a, channel), Channel(b, channel), position, last) << (channel * 8);
            }

            palette[order[position]] = color;
        }

        if (last == 2)
        {
            palette[3] = 0;
        }

        return last + 1;
    }

    private static void DecodeColors(ReadOnlySpan<byte> bytes, bool dxt1, Span<uint> block)
    {
        Span<uint> palette = stackalloc uint[4];
        Palette(BinaryPrimitives.ReadUInt16LittleEndian(bytes), BinaryPrimitives.ReadUInt16LittleEndian(bytes[2..]), dxt1, palette);
        uint indices = BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]);
        for (int i = 0; i < 16; i++, indices >>= 2)
        {
            block[i] = palette[(int)(indices & 3)];
        }
    }

    private static ulong EncodeColors(ReadOnlySpan<uint> block, bool dxt1)
    {
        // Pixels that need a colour. The others become transparent.
        int used = 0xFFFF;
        if (dxt1)
        {
            used = 0;
            for (int i = 0; i < 16; i++)
            {
                if (block[i] >> 24 >= 128)
                {
                    used |= 1 << i;
                }
            }

            if (used == 0)
            {
                return 0xFFFFFFFF_00000000;
            }
        }

        bool transparent = used != 0xFFFF;
        Span<uint> distinct = stackalloc uint[4];
        int count = 0;
        for (int i = 0; i < 16 && count <= 4; i++)
        {
            uint color = block[i] & 0xFFFFFF;
            if ((used >> i & 1) == 0 || distinct[..count].Contains(color))
            {
                continue;
            }

            if (count < 4)
            {
                distinct[count] = color;
            }

            count++;
        }

        int first = -1;
        int second = -1;
        if (count <= 4)
        {
            SortAlongLine(distinct[..count]);
            SolveBlock(distinct[..count], dxt1, transparent, true, out first, out second);
            if (first < 0 && count == 1)
            {
                SolveBlock(distinct[..count], dxt1, transparent, false, out first, out second);
            }
        }

        if (first < 0)
        {
            Fit(block, used, dxt1, transparent, out first, out second);
        }

        // DXT5 has four colours in either order, but Bohemia's converter reads it by the rules of DXT1.
        if (!dxt1 && first < second)
        {
            (first, second) = (second, first);
        }

        Span<uint> palette = stackalloc uint[4];
        int colors = Palette(first, second, dxt1, palette);
        uint indices = 0;
        for (int i = 0; i < 16; i++)
        {
            int index = 3;
            if ((used >> i & 1) != 0)
            {
                index = Nearest(block[i], palette[..colors], out _);
            }

            indices |= (uint)index << (i * 2);
        }

        return (uint)first | ((uint)second << 16) | ((ulong)indices << 32);
    }

    private static int Nearest(uint color, ReadOnlySpan<uint> palette, out int error)
    {
        int best = 0;
        error = int.MaxValue;
        int b = (int)(color & 255);
        int g = (int)(color >> 8 & 255);
        int r = (int)(color >> 16 & 255);
        for (int i = 0; i < palette.Length; i++)
        {
            uint entry = palette[i];
            int db = b - (int)(entry & 255);
            int dg = g - (int)(entry >> 8 & 255);
            int dr = r - (int)(entry >> 16 & 255);
            int distance = db * db + dg * dg + dr * dr;
            if (distance < error)
            {
                error = distance;
                best = i;
            }
        }

        return best;
    }

    private static void SortAlongLine(Span<uint> colors)
    {
        int widest = 0;
        int range = -1;
        for (int channel = 0; channel < 3; channel++)
        {
            int low = 255;
            int high = 0;
            foreach (uint color in colors)
            {
                low = Math.Min(low, Channel(color, channel));
                high = Math.Max(high, Channel(color, channel));
            }

            if (high - low > range)
            {
                range = high - low;
                widest = channel;
            }
        }

        colors.Sort((x, y) => Channel(x, widest).CompareTo(Channel(y, widest)));
    }

    private static void SolveBlock(ReadOnlySpan<uint> colors, bool dxt1, bool transparent, bool exact, out int first, out int second)
    {
        first = second = -1;
        if (!transparent)
        {
            Solve(colors, 3, exact, out first, out second);
            if (dxt1 && first < second)
            {
                (first, second) = (second, first);
            }
        }

        if (first < 0 && dxt1 && colors.Length <= 3)
        {
            Solve(colors, 2, exact, out first, out second);
            if (first > second)
            {
                (first, second) = (second, first);
            }
        }
    }

    /// <summary>
    /// Finds endpoints whose palette contains every given colour, or returns -1. Without <paramref name="exact"/>, a
    /// single colour gets the closest match there is.
    /// </summary>
    private static void Solve(ReadOnlySpan<uint> colors, int last, bool exact, out int first, out int second)
    {
        Span<int> values = stackalloc int[4];
        Span<int> positions = stackalloc int[4];
        for (int subset = 1; subset < 1 << (last + 1); subset++)
        {
            if (System.Numerics.BitOperations.PopCount((uint)subset) != colors.Length)
            {
                continue;
            }

            int count = 0;
            for (int position = 0; position <= last; position++)
            {
                if ((subset >> position & 1) != 0)
                {
                    positions[count++] = position;
                }
            }

            first = 0;
            second = 0;
            int channel = 0;
            for (; channel < 3; channel++)
            {
                for (int i = 0; i < count; i++)
                {
                    values[i] = Channel(colors[i], channel);
                }

                SolverTable table = channel == 1 ? Table6 : Table5;
                if (!table.TrySolve(positions[..count], values[..count], last, exact, out int a, out int b))
                {
                    break;
                }

                int shift = channel switch { 0 => 0, 1 => 5, _ => 11 };
                first |= a << shift;
                second |= b << shift;
            }

            // A three-colour palette only works when the first endpoint is not the larger, and the caller can swap them.
            // With equal endpoints every entry is the same, so only a single colour can use them.
            if (channel == 3 && (first != second || colors.Length == 1))
            {
                return;
            }
        }

        first = -1;
        second = -1;
    }

    /// <summary>Finds good endpoints for a block that has no exact answer.</summary>
    private static void Fit(ReadOnlySpan<uint> block, int used, bool dxt1, bool transparent, out int first, out int second)
    {
        // In DXT5, colour matters less where the pixel is nearly invisible.
        Span<float> weight = stackalloc float[16];
        float total = 0;
        float meanB = 0;
        float meanG = 0;
        float meanR = 0;
        for (int i = 0; i < 16; i++)
        {
            weight[i] = (used >> i & 1) == 0 ? 0 : dxt1 ? 1 : ((block[i] >> 24) + 8) / 263f;
            total += weight[i];
            meanB += weight[i] * Channel(block[i], 0);
            meanG += weight[i] * Channel(block[i], 1);
            meanR += weight[i] * Channel(block[i], 2);
        }

        meanB /= total;
        meanG /= total;
        meanR /= total;

        float bb = 0, bg = 0, br = 0, gg = 0, gr = 0, rr = 0;
        for (int i = 0; i < 16; i++)
        {
            float b = Channel(block[i], 0) - meanB;
            float g = Channel(block[i], 1) - meanG;
            float r = Channel(block[i], 2) - meanR;
            bb += weight[i] * b * b;
            bg += weight[i] * b * g;
            br += weight[i] * b * r;
            gg += weight[i] * g * g;
            gr += weight[i] * g * r;
            rr += weight[i] * r * r;
        }

        // Main axis of the colours, by power iteration.
        float axisB;
        float axisG;
        float axisR;
        if (bb >= gg && bb >= rr)
        {
            (axisB, axisG, axisR) = (bb, bg, br);
        }
        else if (gg >= rr)
        {
            (axisB, axisG, axisR) = (bg, gg, gr);
        }
        else
        {
            (axisB, axisG, axisR) = (br, gr, rr);
        }

        for (int i = 0; i < 6; i++)
        {
            float b = bb * axisB + bg * axisG + br * axisR;
            float g = bg * axisB + gg * axisG + gr * axisR;
            float r = br * axisB + gr * axisG + rr * axisR;
            float size = MathF.Max(MathF.Abs(b), MathF.Max(MathF.Abs(g), MathF.Abs(r)));
            if (size < 1e-6f)
            {
                break;
            }

            (axisB, axisG, axisR) = (b / size, g / size, r / size);
        }

        float length = axisB * axisB + axisG * axisG + axisR * axisR;
        float low = float.MaxValue;
        float high = float.MinValue;
        for (int i = 0; i < 16; i++)
        {
            if (weight[i] > 0)
            {
                float t = length <= 0 ? 0 : ((Channel(block[i], 0) - meanB) * axisB
                    + (Channel(block[i], 1) - meanG) * axisG + (Channel(block[i], 2) - meanR) * axisR) / length;
                low = MathF.Min(low, t);
                high = MathF.Max(high, t);
            }
        }

        first = Pack(meanB + axisB * high, meanG + axisG * high, meanR + axisR * high);
        second = Pack(meanB + axisB * low, meanG + axisG * low, meanR + axisR * low);

        Span<int> choice = stackalloc int[16];
        float best = Measure(block, weight, dxt1, transparent, ref first, ref second, choice);
        for (int i = 0; i < 4 && best > 0; i++)
        {
            if (!Refine(block, weight, choice, transparent ? 2 : 3, out int a, out int b))
            {
                break;
            }

            float error = Measure(block, weight, dxt1, transparent, ref a, ref b, choice);
            if (error >= best)
            {
                break;
            }

            (best, first, second) = (error, a, b);
        }

        // Rounding to 5 or 6 bits can move an endpoint to the wrong side, so try the neighbours.
        ReadOnlySpan<int> shifts = [0, 5, 11];
        for (int round = 0; round < 3 && best > 0; round++)
        {
            bool improved = false;
            for (int step = 0; step < 12; step++)
            {
                int shift = shifts[step / 4];
                int most = shift == 5 ? 63 : 31;
                int a = first;
                int b = second;
                ref int target = ref (step & 1) == 0 ? ref a : ref b;
                int value = (target >> shift & most) + ((step & 2) == 0 ? 1 : -1);
                if (value < 0 || value > most)
                {
                    continue;
                }

                target = (target & ~(most << shift)) | (value << shift);
                float error = Measure(block, weight, dxt1, transparent, ref a, ref b, choice);
                if (error < best)
                {
                    (best, first, second) = (error, a, b);
                    improved = true;
                }
            }

            if (!improved)
            {
                break;
            }
        }
    }

    private static int Pack(float b, float g, float r)
    {
        static int Quantize(float value, int most) => (int)Math.Clamp(value * most / 255f + 0.5f, 0, most);
        return Quantize(b, 31) | (Quantize(g, 63) << 5) | (Quantize(r, 31) << 11);
    }

    /// <summary>Puts the endpoints in the order the block type needs, then returns the error and each pixel's position.</summary>
    private static float Measure(
        ReadOnlySpan<uint> block, ReadOnlySpan<float> weight, bool dxt1, bool transparent, ref int first, ref int second, Span<int> choice)
    {
        if (dxt1 && (transparent ? first > second : first < second))
        {
            (first, second) = (second, first);
        }

        Span<uint> palette = stackalloc uint[4];
        int colors = Palette(first, second, dxt1, palette);
        float error = 0;
        for (int i = 0; i < 16; i++)
        {
            if (weight[i] > 0)
            {
                choice[i] = Nearest(block[i], palette[..colors], out int distance);
                error += distance * weight[i];
            }
        }

        return error;
    }

    /// <summary>Least squares: the best endpoints if every pixel keeps its current palette entry.</summary>
    private static bool Refine(ReadOnlySpan<uint> block, ReadOnlySpan<float> weight, ReadOnlySpan<int> choice, int last, out int first, out int second)
    {
        float aa = 0, ab = 0, bb = 0;
        Span<float> sums = stackalloc float[6];
        sums.Clear();
        for (int i = 0; i < 16; i++)
        {
            float toSecond = choice[i] switch { 0 => 0f, 1 => 1f, 2 => last == 3 ? 1f / 3 : 0.5f, _ => 2f / 3 };
            float toFirst = 1 - toSecond;
            float w = weight[i];
            aa += w * toFirst * toFirst;
            ab += w * toFirst * toSecond;
            bb += w * toSecond * toSecond;
            for (int channel = 0; channel < 3; channel++)
            {
                int value = Channel(block[i], channel);
                sums[channel] += w * toFirst * value;
                sums[channel + 3] += w * toSecond * value;
            }
        }

        float determinant = aa * bb - ab * ab;
        first = second = 0;
        if (MathF.Abs(determinant) < 1e-4f)
        {
            return false;
        }

        Span<float> ends = stackalloc float[6];
        for (int channel = 0; channel < 3; channel++)
        {
            ends[channel] = (sums[channel] * bb - sums[channel + 3] * ab) / determinant;
            ends[channel + 3] = (sums[channel + 3] * aa - sums[channel] * ab) / determinant;
        }

        first = Pack(ends[0], ends[1], ends[2]);
        second = Pack(ends[3], ends[4], ends[5]);
        return true;
    }

    private static void AlphaPalette(int first, int second, Span<byte> palette)
    {
        palette[0] = (byte)first;
        palette[1] = (byte)second;
        int steps = first > second ? 7 : 5;
        for (int i = 1; i < steps; i++)
        {
            palette[i + 1] = (byte)AlphaBetween(first, second, i, steps);
        }

        if (steps == 5)
        {
            palette[6] = 0;
            palette[7] = 255;
        }
    }

    private static int AlphaBetween(int first, int second, int step, int steps)
        => ((steps - step) * first + step * second + steps / 2) / steps;

    private static ulong EncodeAlpha(ReadOnlySpan<uint> block)
    {
        // Bit sets of the values present, with and without 0 and 255, which six-step blocks have for free.
        Span<int> values = stackalloc int[16];
        int count = 0;
        for (int i = 0; i < 16; i++)
        {
            int alpha = (int)(block[i] >> 24);
            if (!values[..count].Contains(alpha))
            {
                values[count++] = alpha;
            }
        }

        values = values[..count];
        values.Sort();
        if (count == 1)
        {
            return (uint)values[0] * 0x0101UL;
        }

        Span<int> inner = stackalloc int[16];
        int innerCount = 0;
        foreach (int value in values)
        {
            if (value is not (0 or 255))
            {
                inner[innerCount++] = value;
            }
        }

        inner = inner[..innerCount];
        int first;
        int second;
        if (count <= 8 && SolveAlpha(values, 7, out int low, out int high))
        {
            (first, second) = (high, low);
        }
        else if (innerCount <= 6 && SolveAlpha(inner, 5, out low, out high))
        {
            (first, second) = (low, high);
        }
        else
        {
            (first, second) = (values[^1], values[0]);
            int best = FitAlpha(block, ref first, ref second, true);
            if (innerCount > 0 && innerCount < count)
            {
                int a = inner[0];
                int b = inner[^1];
                if (FitAlpha(block, ref a, ref b, false) < best)
                {
                    (first, second) = (a, b);
                }
            }
        }

        Span<byte> palette = stackalloc byte[8];
        AlphaPalette(first, second, palette);
        ulong result = (uint)first | ((ulong)(uint)second << 8);
        for (int i = 0; i < 16; i++)
        {
            result |= (ulong)NearestAlpha((int)(block[i] >> 24), palette, out _) << (16 + i * 3);
        }

        return result;
    }

    private static int NearestAlpha(int value, ReadOnlySpan<byte> palette, out int error)
    {
        int best = 0;
        error = int.MaxValue;
        for (int i = 0; i < 8; i++)
        {
            int distance = Math.Abs(value - palette[i]);
            if (distance < error)
            {
                error = distance;
                best = i;
            }
        }

        return best;
    }

    /// <summary>Finds two endpoints whose steps contain every given value exactly.</summary>
    private static bool SolveAlpha(ReadOnlySpan<int> sorted, int steps, out int low, out int high)
    {
        low = high = 0;
        if (sorted.Length == 0)
        {
            return true;
        }

        if (sorted.Length == 1)
        {
            low = high = sorted[0];
            return steps == 5;
        }

        // Neighbouring steps are at least a whole step apart, which limits how far the endpoints can be.
        int gap = 255;
        for (int i = 1; i < sorted.Length; i++)
        {
            gap = Math.Min(gap, sorted[i] - sorted[i - 1]);
        }

        int widest = Math.Min(255, steps * (gap + 1));
        int narrowest = sorted[^1] - sorted[0];
        for (int range = narrowest; range <= widest; range++)
        {
            for (low = Math.Max(0, sorted[^1] - range); low <= sorted[0] && low + range <= 255; low++)
            {
                high = low + range;

                // Eight-step blocks store the larger endpoint first, six-step blocks the smaller.
                int first = steps == 7 ? high : low;
                int second = steps == 7 ? low : high;
                int found = 0;
                for (int step = 0; step <= steps && found < sorted.Length; step++)
                {
                    int position = steps == 7 ? steps - step : step;
                    if (AlphaBetween(first, second, position, steps) == sorted[found])
                    {
                        found++;
                    }
                }

                if (found == sorted.Length)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static int FitAlpha(ReadOnlySpan<uint> block, ref int first, ref int second, bool eightSteps)
    {
        Span<byte> palette = stackalloc byte[8];
        int best = MeasureAlpha(block, first, second, palette);
        for (int stride = 4; stride > 0 && best > 0;)
        {
            int startA = first;
            int startB = second;
            for (int move = 0; move < 8; move++)
            {
                int a = startA + (move switch { 0 or 4 or 6 => stride, 1 or 5 or 7 => -stride, _ => 0 });
                int b = startB + (move switch { 2 or 4 or 7 => stride, 3 or 5 or 6 => -stride, _ => 0 });
                if (a is < 0 or > 255 || b is < 0 or > 255 || (eightSteps ? a <= b : a > b))
                {
                    continue;
                }

                int error = MeasureAlpha(block, a, b, palette);
                if (error < best)
                {
                    (best, first, second) = (error, a, b);
                }
            }

            if (first == startA && second == startB)
            {
                stride /= 2;
            }
        }

        return best;
    }

    private static int MeasureAlpha(ReadOnlySpan<uint> block, int first, int second, Span<byte> palette)
    {
        AlphaPalette(first, second, palette);
        int total = 0;
        for (int i = 0; i < 16; i++)
        {
            NearestAlpha((int)(block[i] >> 24), palette, out int error);
            total += error * error;
        }

        return total;
    }

    /// <summary>Answers "which two endpoints give these values at these positions?" for one 5 or 6 bit channel.</summary>
    private sealed class SolverTable
    {
        private readonly int[] expanded;

        // Best endpoints for one value a third, or half, of the way along. Packed as first | second << 8.
        private readonly ushort[] third = new ushort[256];
        private readonly ushort[] half = new ushort[256];

        // Endpoints for a pair of values at the two middle positions, or 0xFFFF.
        private readonly ushort[] middle = new ushort[256 * 256];

        public SolverTable(int bits)
        {
            int count = 1 << bits;
            expanded = new int[count];
            for (int i = 0; i < count; i++)
            {
                expanded[i] = bits == 5 ? Expand5(i) : Expand6(i);
            }

            int[] thirdError = new int[256];
            int[] halfError = new int[256];
            Array.Fill(thirdError, int.MaxValue);
            Array.Fill(halfError, int.MaxValue);
            Array.Fill(middle, ushort.MaxValue);
            for (int a = 0; a < count; a++)
            {
                for (int b = 0; b < count; b++)
                {
                    ushort packed = (ushort)(a | (b << 8));
                    int one = Between(expanded[a], expanded[b], 1, 3);
                    int two = Between(expanded[a], expanded[b], 2, 3);
                    middle[one << 8 | two] = packed;

                    // Among equal answers, close endpoints survive different rounding in a graphics card best.
                    Offer(third, thirdError, one, packed, Math.Abs(a - b));
                    Offer(half, halfError, Between(expanded[a], expanded[b], 1, 2), packed, Math.Abs(a - b));
                }
            }

            static void Offer(ushort[] table, int[] errors, int reached, ushort packed, int spread)
            {
                for (int value = Math.Max(0, reached - 8); value <= Math.Min(255, reached + 8); value++)
                {
                    int error = Math.Abs(value - reached) * 256 + spread;
                    if (error < errors[value])
                    {
                        errors[value] = error;
                        table[value] = packed;
                    }
                }
            }
        }

        public bool TrySolve(ReadOnlySpan<int> positions, ReadOnlySpan<int> values, int last, bool exact, out int a, out int b)
        {
            a = b = -1;
            if (positions.Length == 1)
            {
                if (positions[0] == 0)
                {
                    a = b = Find(values[0]);
                    return a >= 0;
                }

                if (positions[0] != 1)
                {
                    return false;
                }

                ushort packed = (last == 3 ? third : half)[values[0]];
                (a, b) = (packed & 255, packed >> 8);
                return !exact || Matches(a, b, positions, values, last);
            }

            if (positions[0] == 0 && (a = Find(values[0])) < 0)
            {
                return false;
            }

            if (positions[^1] == last && (b = Find(values[^1])) < 0)
            {
                return false;
            }

            if (a >= 0 && b >= 0)
            {
                return Matches(a, b, positions, values, last);
            }

            if (a < 0 && b < 0)
            {
                ushort packed = middle[values[0] << 8 | values[1]];
                (a, b) = (packed & 255, packed >> 8);
                return packed != ushort.MaxValue;
            }

            bool findFirst = a < 0;
            for (int i = 0; i < expanded.Length; i++)
            {
                if (findFirst)
                {
                    a = i;
                }
                else
                {
                    b = i;
                }

                if (Matches(a, b, positions, values, last))
                {
                    return true;
                }
            }

            return false;
        }

        private int Find(int value) => Array.BinarySearch(expanded, value) is >= 0 and int index ? index : -1;

        private bool Matches(int a, int b, ReadOnlySpan<int> positions, ReadOnlySpan<int> values, int last)
        {
            for (int i = 0; i < positions.Length; i++)
            {
                if (Between(expanded[a], expanded[b], positions[i], last) != values[i])
                {
                    return false;
                }
            }

            return true;
        }
    }
}
