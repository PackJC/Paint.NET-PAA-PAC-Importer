namespace OpenPAA.Paa;

/// <summary>A plain 8-bit image. Pixels are B, G, R, A, top row first, with no padding.</summary>
public sealed class Image32
{
    public Image32(int width, int height)
        : this(width, height, new byte[checked(width * height * 4)])
    {
    }

    public Image32(int width, int height, byte[] pixels)
    {
        if (width <= 0 || height <= 0 || pixels.Length != (long)width * height * 4)
        {
            throw new ArgumentException("The pixel buffer does not match the image size.");
        }

        Width = width;
        Height = height;
        Pixels = pixels;
    }

    public int Width { get; }

    public int Height { get; }

    public byte[] Pixels { get; }
}
