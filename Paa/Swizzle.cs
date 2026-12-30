namespace OpenPAA.Paa;

/// <summary>
/// Some textures keep their channels in a different place from where an artist expects them. A normal map, for
/// example, has its red channel inverted in alpha, where DXT5 stores it more precisely. The swizzle tag records
/// this. Its four bytes say what the stored alpha, red, green and blue channels each contain.
/// </summary>
public readonly record struct Swizzle(byte Alpha, byte Red, byte Green, byte Blue)
{
    private const byte Inverted = 4;
    private const byte One = 8;
    private const byte Zero = 9;

    public static readonly Swizzle None = new(0, 1, 2, 3);

    /// <summary>Detail maps keep one value in all three colour channels.</summary>
    public static readonly Swizzle AlphaToGray = new(One, 0, 0, 0);

    public bool IsNone => this == None;

    /// <summary>Whether any stored channel holds the alpha of the picture.</summary>
    public bool StoresAlpha => Array.Exists(ToBytes(), s => s < One && (s & ~Inverted) == 0);

    public byte[] ToBytes() => [Alpha, Red, Green, Blue];

    public static Swizzle FromBytes(ReadOnlySpan<byte> bytes) => new(bytes[0], bytes[1], bytes[2], bytes[3]);

    // Channel numbers as the tag uses them (alpha, red, green, blue), as byte offsets in a BGRA pixel.
    private static ReadOnlySpan<int> PixelOffset => [3, 2, 1, 0];

    /// <summary>Turns stored channels into the picture to edit.</summary>
    public void ToPicture(Image32 image)
    {
        if (IsNone)
        {
            return;
        }

        byte[] pixels = image.Pixels;
        if (this == AlphaToGray)
        {
            // Already grey. Showing it as an opaque picture is easier to edit than a transparent one.
            return;
        }

        byte[] sources = ToBytes();
        bool hasAlpha = StoresAlpha;
        Parallel.For(0, image.Height, y =>
        {
            Span<byte> row = pixels.AsSpan(y * image.Width * 4, image.Width * 4);
            Span<byte> stored = stackalloc byte[4];
            for (int x = 0; x < row.Length; x += 4)
            {
                Span<byte> pixel = row.Slice(x, 4);
                pixel.CopyTo(stored);
                if (!hasAlpha)
                {
                    pixel[3] = 255;
                }

                for (int channel = 0; channel < 4; channel++)
                {
                    int source = sources[channel];
                    if (source < One)
                    {
                        byte value = stored[PixelOffset[channel]];
                        pixel[PixelOffset[source & 3]] = (source & Inverted) != 0 ? (byte)(255 - value) : value;
                    }
                }
            }
        });
    }

    /// <summary>Turns the edited picture back into stored channels.</summary>
    public void ToStored(Image32 image)
    {
        if (IsNone)
        {
            return;
        }

        byte[] pixels = image.Pixels;
        byte[] sources = ToBytes();
        Parallel.For(0, image.Height, y =>
        {
            Span<byte> row = pixels.AsSpan(y * image.Width * 4, image.Width * 4);
            Span<byte> picture = stackalloc byte[4];
            for (int x = 0; x < row.Length; x += 4)
            {
                Span<byte> pixel = row.Slice(x, 4);
                pixel.CopyTo(picture);
                for (int channel = 0; channel < 4; channel++)
                {
                    int source = sources[channel];
                    pixel[PixelOffset[channel]] = source switch
                    {
                        One => 255,
                        >= Zero => 0,
                        _ => (source & Inverted) != 0
                            ? (byte)(255 - picture[PixelOffset[source & 3]])
                            : picture[PixelOffset[source & 3]],
                    };
                }
            }
        });
    }
}
