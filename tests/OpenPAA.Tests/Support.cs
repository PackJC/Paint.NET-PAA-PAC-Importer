using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using OpenPAA.Paa;
using Xunit;

namespace OpenPAA.Tests;

internal static class Fixture
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Fixtures");

    public static string[] Names(string pattern) => Directory.GetFiles(Folder, pattern).Select(f => Path.GetFileNameWithoutExtension(f)).ToArray();

    public static byte[] Bytes(string name) => File.ReadAllBytes(Path.Combine(Folder, name));

    public static PaaFile Paa(string name) => PaaFile.Read(Bytes(name), name.EndsWith(".pac"));

    public static Image32 Png(string name) => ReadPng(Path.Combine(Folder, name));

    public static Image32 ReadPng(string path)
    {
        using Bitmap bitmap = new(path);
        Image32 image = new(bitmap.Width, bitmap.Height);
        BitmapData data = bitmap.LockBits(new(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        for (int y = 0; y < image.Height; y++)
        {
            Marshal.Copy(data.Scan0 + y * data.Stride, image.Pixels, y * image.Width * 4, image.Width * 4);
        }

        bitmap.UnlockBits(data);
        return image;
    }

    /// <summary>A picture with gradients, edges and noise. Any size, always the same for the same seed.</summary>
    public static Image32 Draw(int width, int height, bool translucent = false, int seed = 1)
    {
        Random random = new(seed);
        Image32 image = new(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                Span<byte> pixel = image.Pixels.AsSpan((y * width + x) * 4, 4);
                bool square = (x / 8 + y / 8) % 2 == 0;
                pixel[0] = (byte)(x * 200 / width + random.Next(20));
                pixel[1] = (byte)(square ? 180 - random.Next(30) : 60 + random.Next(10));
                pixel[2] = (byte)(y * 200 / height + 30);
                pixel[3] = translucent ? (byte)Math.Clamp(300 * x / width - 20, 0, 255) : (byte)255;
            }
        }

        return image;
    }
}

internal static class Compare
{
    /// <summary>The largest difference in any channel. The colour of pixels that are hidden in both images does not count.</summary>
    public static int Largest(Image32 a, Image32 b, bool alpha = true)
    {
        Assert.Equal((a.Width, a.Height), (b.Width, b.Height));
        int largest = 0;
        for (int i = 0; i < a.Pixels.Length; i += 4)
        {
            if (alpha && a.Pixels[i + 3] == 0 && b.Pixels[i + 3] == 0)
            {
                continue;
            }

            for (int channel = 0; channel < (alpha ? 4 : 3); channel++)
            {
                largest = Math.Max(largest, Math.Abs(a.Pixels[i + channel] - b.Pixels[i + channel]));
            }
        }

        return largest;
    }

    /// <summary>The mean difference over all channels of the pixels that show in the first image.</summary>
    public static double Mean(Image32 a, Image32 b)
    {
        Assert.Equal((a.Width, a.Height), (b.Width, b.Height));
        long total = 0;
        int count = 0;
        for (int i = 0; i < a.Pixels.Length; i += 4)
        {
            if (a.Pixels[i + 3] >= 8)
            {
                count += 4;
                for (int channel = 0; channel < 4; channel++)
                {
                    total += Math.Abs(a.Pixels[i + channel] - b.Pixels[i + channel]);
                }
            }
        }

        return count == 0 ? 0 : (double)total / count;
    }

    /// <summary>
    /// Like <see cref="Mean"/>, but for the averages of 4 x 4 pixels. Two encoders rarely choose the same colours for a
    /// block, so single pixels differ by a few levels even if both are right.
    /// </summary>
    public static double Areas(Image32 a, Image32 b)
    {
        Assert.Equal((a.Width, a.Height), (b.Width, b.Height));
        const int Cell = 4;
        double total = 0;
        int count = 0;
        for (int y = 0; y + Cell <= a.Height; y += Cell)
        {
            for (int x = 0; x + Cell <= a.Width; x += Cell)
            {
                for (int channel = 0; channel < 4; channel++)
                {
                    int sum = 0;
                    for (int i = 0; i < Cell * Cell; i++)
                    {
                        int at = ((y + i / Cell) * a.Width + x + i % Cell) * 4;
                        if (channel == 3 || (a.Pixels[at + 3] >= 8 && b.Pixels[at + 3] >= 8))
                        {
                            sum += a.Pixels[at + channel] - b.Pixels[at + channel];
                        }
                    }

                    total += Math.Abs(sum) / (double)(Cell * Cell);
                    count++;
                }
            }
        }

        return count == 0 ? 0 : total / count;
    }

    public static int Colors(uint a, uint b) => Enumerable.Range(0, 4).Max(i => Math.Abs((int)(a >> i * 8 & 255) - (int)(b >> i * 8 & 255)));
}

/// <summary>A test that needs something from this computer, named by an environment variable. Skipped without it.</summary>
internal sealed class NeedsAttribute : FactAttribute
{
    public NeedsAttribute(string variable)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(variable)))
        {
            Skip = $"Set {variable} to run this. See the README.";
        }
    }
}
