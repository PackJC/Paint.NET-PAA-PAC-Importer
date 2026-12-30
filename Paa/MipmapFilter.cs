namespace OpenPAA.Paa;

/// <summary>How a texture is shrunk for its smaller mipmaps.</summary>
public enum MipmapFilter
{
    /// <summary>For pictures: averages light and not sRGB values, and ignores the colour of transparent pixels.</summary>
    Color,

    /// <summary>For masks and other data: a plain average of every channel. As in the game's own files, hidden pixels count too.</summary>
    Data,

    /// <summary>For normal maps: a plain average, with every normal set back to full length.</summary>
    Normal,

    /// <summary>For detail maps: fades to mid grey, so the detail disappears with distance.</summary>
    Fade,
}

public static class MipmapChain
{
    private static readonly float[] ToLinear = CreateToLinear();
    private static readonly byte[] FromLinear = CreateFromLinear();

    /// <summary>
    /// Creates the mipmaps below <paramref name="top"/>, down to the given smallest side, and the average colour of
    /// the picture as 0xAARRGGBB.
    /// </summary>
    public static (List<Image32> Mipmaps, uint Average) Create(Image32 top, MipmapFilter filter, int smallest, int limit = int.MaxValue)
    {
        List<Image32> mipmaps = [];
        bool color = filter == MipmapFilter.Color;
        int levels = 0;
        while (Math.Min(top.Width, top.Height) >> (levels + 1) >= smallest)
        {
            levels++;
        }

        Level level = Level.FromImage(top, color);
        for (int i = 1; i <= levels && i <= limit; i++)
        {
            level = level.Half();
            float contrast = filter == MipmapFilter.Fade
                ? Contrast(Math.Max(top.Width, top.Height) >> i) / Contrast(Math.Max(top.Width, top.Height))
                : 1;
            mipmaps.Add(level.ToImage(filter, contrast));
        }

        return (mipmaps, limit == int.MaxValue ? Average(top, filter) : 0);
    }

    /// <summary>
    /// The contrast that detail maps keep at a given size of the longer side. Measured from the output of Bohemia's converter, which only
    /// fades mipmaps smaller than 128 pixels.
    /// </summary>
    private static float Contrast(int side) => side switch
    {
        >= 128 => 1f,
        >= 64 => 0.79f,
        >= 32 => 0.745f,
        >= 16 => 0.68f,
        >= 8 => 0.51f,
        _ => 0.29f,
    };

    /// <summary>
    /// The average colour of a picture as 0xAARRGGBB, weighted by alpha. Bohemia's converter also darkens translucent
    /// pixels of <see cref="MipmapFilter.Color"/> by their alpha, so this does too.
    /// </summary>
    public static uint Average(Image32 image, MipmapFilter filter)
    {
        bool color = filter == MipmapFilter.Color;
        object sync = new();
        double[] total = new double[8];
        Parallel.For(0, image.Height, () => new double[8], (y, _, sum) =>
        {
            ReadOnlySpan<byte> row = image.Pixels.AsSpan(y * image.Width * 4, image.Width * 4);
            for (int x = 0; x < row.Length; x += 4)
            {
                double alpha = row[x + 3];
                double weight = color ? alpha * alpha / 255 : alpha;
                sum[3] += alpha;
                for (int channel = 0; channel < 3; channel++)
                {
                    double value = color ? ToLinear[row[x + channel]] : row[x + channel];
                    sum[channel] += value * weight;
                    sum[channel + 4] += value;
                }
            }

            return sum;
        }, sum =>
        {
            lock (sync)
            {
                for (int i = 0; i < 8; i++)
                {
                    total[i] += sum[i];
                }
            }
        });

        double pixels = (double)image.Width * image.Height;
        uint result = (uint)Math.Round(total[3] / pixels) << 24;
        for (int channel = 0; channel < 3; channel++)
        {
            double value = total[3] > 0 ? total[channel] / total[3] : total[channel + 4] / pixels;
            result |= (uint)(color ? ToSrgb((float)value) : (byte)Math.Round(value)) << (channel * 8);
        }

        return result;
    }

    private static byte ToSrgb(float linear) => FromLinear[(int)(Math.Clamp(linear, 0, 1) * (FromLinear.Length - 1) + 0.5f)];

    private static float[] CreateToLinear()
    {
        float[] table = new float[256];
        for (int i = 0; i < 256; i++)
        {
            double value = i / 255.0;
            table[i] = (float)(value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4));
        }

        return table;
    }

    private static byte[] CreateFromLinear()
    {
        byte[] table = new byte[65536];
        for (int i = 0; i < table.Length; i++)
        {
            double value = i / (table.Length - 1.0);
            table[i] = (byte)Math.Round(255 * (value <= 0.0031308 ? value * 12.92 : 1.055 * Math.Pow(value, 1 / 2.4) - 0.055));
        }

        return table;
    }

    /// <summary>A mipmap in floating point, so that rounding does not add up from one to the next.</summary>
    private sealed class Level
    {
        private readonly int width;
        private readonly int height;
        private readonly float[]? values;
        private readonly Image32? image;
        private readonly bool color;

        private Level(int width, int height, float[]? values, Image32? image, bool color)
        {
            this.width = width;
            this.height = height;
            this.values = values;
            this.image = image;
            this.color = color;
        }

        // The largest level stays in bytes. As floats it would need hundreds of megabytes.
        public static Level FromImage(Image32 image, bool color) => new(image.Width, image.Height, null, image, color);

        private void ReadRow(int y, Span<float> target)
        {
            if (values != null)
            {
                values.AsSpan(y * width * 4, width * 4).CopyTo(target);
                return;
            }

            ReadOnlySpan<byte> row = image!.Pixels.AsSpan(y * width * 4, width * 4);
            for (int x = 0; x < row.Length; x += 4)
            {
                target[x] = color ? ToLinear[row[x]] : row[x];
                target[x + 1] = color ? ToLinear[row[x + 1]] : row[x + 1];
                target[x + 2] = color ? ToLinear[row[x + 2]] : row[x + 2];
                target[x + 3] = row[x + 3];
            }
        }

        public Level Half()
        {
            int newWidth = Math.Max(1, width / 2);
            int newHeight = Math.Max(1, height / 2);
            float[] output = new float[newWidth * newHeight * 4];
            int stepX = width > 1 ? 4 : 0;
            Parallel.For(0, newHeight, () => new float[width * 8], (y, _, buffer) =>
            {
                Span<float> upper = buffer.AsSpan(0, width * 4);
                Span<float> lower = buffer.AsSpan(width * 4);
                ReadRow(y * 2, upper);
                ReadRow(Math.Min(y * 2 + 1, height - 1), lower);
                Span<float> row = output.AsSpan(y * newWidth * 4, newWidth * 4);
                for (int x = 0; x < newWidth; x++)
                {
                    int from = x * 8;
                    float a0 = upper[from + 3];
                    float a1 = upper[from + stepX + 3];
                    float a2 = lower[from + 3];
                    float a3 = lower[from + stepX + 3];
                    float alpha = a0 + a1 + a2 + a3;
                    if (!color || alpha <= 0)
                    {
                        a0 = a1 = a2 = a3 = 1;
                    }

                    float scale = 1 / (a0 + a1 + a2 + a3);
                    for (int channel = 0; channel < 3; channel++)
                    {
                        row[x * 4 + channel] = scale * (upper[from + channel] * a0 + upper[from + stepX + channel] * a1
                            + lower[from + channel] * a2 + lower[from + stepX + channel] * a3);
                    }

                    row[x * 4 + 3] = alpha / 4;
                }

                return buffer;
            }, _ => { });

            return new Level(newWidth, newHeight, output, null, color);
        }

        public Image32 ToImage(MipmapFilter filter, float contrast)
        {
            Image32 result = new(width, height);
            Parallel.For(0, height, y =>
            {
                ReadOnlySpan<float> source = values.AsSpan(y * width * 4, width * 4);
                Span<byte> target = result.Pixels.AsSpan(y * width * 4, width * 4);
                for (int x = 0; x < source.Length; x += 4)
                {
                    float b = source[x];
                    float g = source[x + 1];
                    float r = source[x + 2];
                    if (filter == MipmapFilter.Color)
                    {
                        target[x] = ToSrgb(b);
                        target[x + 1] = ToSrgb(g);
                        target[x + 2] = ToSrgb(r);
                    }
                    else
                    {
                        if (filter == MipmapFilter.Normal)
                        {
                            (b, g, r) = Normalize(b, g, r);
                        }
                        else if (filter == MipmapFilter.Fade)
                        {
                            b = 128 + (b - 128) * contrast;
                            g = 128 + (g - 128) * contrast;
                            r = 128 + (r - 128) * contrast;
                        }

                        target[x] = Round(b);
                        target[x + 1] = Round(g);
                        target[x + 2] = Round(r);
                    }

                    target[x + 3] = Round(source[x + 3]);
                }
            });
            return result;
        }

        private static byte Round(float value) => (byte)Math.Clamp(value + 0.5f, 0, 255);

        private static (float B, float G, float R) Normalize(float b, float g, float r)
        {
            b -= 127.5f;
            g -= 127.5f;
            r -= 127.5f;
            float length = MathF.Sqrt(b * b + g * g + r * r);
            if (length < 1)
            {
                return (255, 127.5f, 127.5f);
            }

            float scale = 127.5f / length;
            return (127.5f + b * scale, 127.5f + g * scale, 127.5f + r * scale);
        }
    }
}
