namespace OpenPAA.Paa;

/// <summary>Turns a picture into a .paa file.</summary>
public static class PaaEncoder
{
    /// <summary>The largest side that Bohemia's converter keeps.</summary>
    public const int LargestSide = 4096;

    /// <summary>DXT works in blocks of 4 x 4 pixels, and the game's own textures stop there too.</summary>
    public const int SmallestSide = 4;

    /// <param name="picture">The picture as an artist sees it. It is not changed.</param>
    /// <param name="format">The format to use if the type allows a choice, or null to choose by transparency.</param>
    /// <param name="progress">Called with a value from 0 to 1.</param>
    public static byte[] Encode(
        Image32 picture, TextureType type, PaaFormat? format = null, Action<double>? progress = null, CancellationToken cancellation = default)
    {
        CheckSize(picture.Width, picture.Height);
        (bool translucent, bool opaque) = InspectAlpha(picture);

        Image32 top = new(picture.Width, picture.Height, (byte[])picture.Pixels.Clone());
        if (type.Kind == TextureKind.Detail)
        {
            // Bohemia's sources keep the detail in alpha. An opaque picture already looks the way it is stored.
            if (!opaque)
            {
                AlphaToGray(top);
            }
        }

        PaaFormat actual = type.Format ?? format ?? (opaque ? PaaFormat.Dxt1 : PaaFormat.Dxt5);
        PaaAlpha alpha = type.Kind == TextureKind.Detail ? PaaAlpha.OnOrOff
            : actual is PaaFormat.Dxt1 or PaaFormat.Argb1555 ? (translucent && type.Swizzle.StoresAlpha ? PaaAlpha.OnOrOff : PaaAlpha.None)
            : opaque || !type.Swizzle.StoresAlpha ? PaaAlpha.None : PaaAlpha.Smooth;

        (List<Image32> mipmaps, uint average) = MipmapChain.Create(top, type.Filter, actual.IsDxt() ? SmallestSide : 1);
        mipmaps.Insert(0, top);
        if (type.Kind == TextureKind.Detail)
        {
            average = opaque
                ? (average & 0xFFFFFF) | (average << 8 & 0xFF000000)
                : MipmapChain.Average(picture, MipmapFilter.Data);
        }
        else if (type.Filter != MipmapFilter.Normal)
        {
            average = FillMissing(average, type.Swizzle);
        }

        long total = mipmaps.Sum(m => (long)m.Width * m.Height);
        long done = 0;
        List<PaaMipmap> encoded = [];
        foreach (Image32 mipmap in mipmaps)
        {
            cancellation.ThrowIfCancellationRequested();
            if (type.Kind != TextureKind.Detail)
            {
                type.Swizzle.ToStored(mipmap);
            }

            encoded.Add(PaaFile.EncodeStored(mipmap, actual, cancellation));
            done += (long)mipmap.Width * mipmap.Height;
            progress?.Invoke(0.7 * done / total);
        }

        byte[] file = new PaaFile
        {
            Format = actual,
            AverageColor = average,
            MaxColor = 0xFFFFFFFF,
            Alpha = alpha,
            Swizzle = type.Swizzle,
            Mipmaps = encoded,
        }.ToArray();
        progress?.Invoke(1);
        return file;
    }

    /// <summary>Throws a <see cref="PaaException"/> that explains what to change if a picture of this size cannot be saved.</summary>
    public static void CheckSize(int width, int height)
    {
        if (IsValid(width) && IsValid(height))
        {
            return;
        }

        throw new PaaException(
            $"This image is {width} x {height}. A .paa texture needs a width and height that are each a power of two "
            + $"from {SmallestSide} to {LargestSide}: 4, 8, 16, 32, 64, 128, 256, 512, 1024, 2048 or 4096. They can be different. "
            + $"Use Image > Resize or Canvas Size first. The nearest size that works is {Nearest(width)} x {Nearest(height)}.");

        static bool IsValid(int side) => side is >= SmallestSide and <= LargestSide && System.Numerics.BitOperations.IsPow2(side);

        static int Nearest(int side) => (int)Math.Clamp(Math.Pow(2, Math.Round(Math.Log2(side))), SmallestSide, LargestSide);
    }

    private static (bool Translucent, bool Opaque) InspectAlpha(Image32 image)
    {
        bool below = false;
        bool half = false;
        for (int i = 3; i < image.Pixels.Length; i += 4)
        {
            byte alpha = image.Pixels[i];
            below |= alpha != 255;
            half |= alpha < 128;
        }

        return (half, !below);
    }

    /// <summary>
    /// Channels that a type does not store are white in an opened file. The average colour in the game's own files comes
    /// from the grey picture they were made from, so take green instead, which every type stores.
    /// </summary>
    private static uint FillMissing(uint average, Swizzle swizzle)
    {
        uint green = average >> 8 & 255;
        byte[] sources = swizzle.ToBytes();
        if ((average >> 16 & 255) == 255 && !Array.Exists(sources, s => s is 1 or 5))
        {
            average = (average & 0xFF00FFFF) | (green << 16);
        }

        if ((average & 255) == 255 && !Array.Exists(sources, s => s is 3 or 7))
        {
            average = (average & 0xFFFFFF00) | green;
        }

        return average;
    }

    private static void AlphaToGray(Image32 image)
    {
        Span<byte> pixels = image.Pixels;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels.Slice(i, 3).Fill(pixels[i + 3]);
            pixels[i + 3] = 255;
        }
    }
}
