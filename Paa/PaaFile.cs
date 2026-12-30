using System.Buffers.Binary;
using System.Text;

namespace OpenPAA.Paa;

/// <summary>One mipmap, decompressed but still in the pixel format of the file.</summary>
public sealed record PaaMipmap(int Width, int Height, byte[] Data);

/// <summary>What the flags tag says about transparency.</summary>
public enum PaaAlpha
{
    None = 0,
    Smooth = 1,
    OnOrOff = 2,
}

/// <summary>The contents of a .paa or .pac file.</summary>
public sealed class PaaFile
{
    /// <summary>Mipmaps at least this wide are LZO compressed, if that makes them smaller. Only DXT does this.</summary>
    private const int LzoMinimumWidth = 256;

    private const int OffsetCount = 16;
    private const int LargestSide = 0x7FFF;

    public required PaaFormat Format { get; init; }

    /// <summary>Average colour of the picture, as 0xAARRGGBB.</summary>
    public uint? AverageColor { get; init; }

    /// <summary>The colour that a stored value of 255 stands for, as 0xAARRGGBB. In practice it is always white.</summary>
    public uint? MaxColor { get; init; }

    public PaaAlpha Alpha { get; init; }

    public Swizzle Swizzle { get; init; } = Swizzle.None;

    /// <summary>Colours of an <see cref="PaaFormat.Index8"/> file, as 0xAARRGGBB.</summary>
    public uint[] Palette { get; init; } = [];

    public required IReadOnlyList<PaaMipmap> Mipmaps { get; init; }

    public int Width => Mipmaps[0].Width;

    public int Height => Mipmaps[0].Height;

    /// <param name="mipmapLimit">Stop after this many mipmaps.</param>
    public static PaaFile Read(ReadOnlySpan<byte> file, bool isPac = false, int mipmapLimit = int.MaxValue)
    {
        try
        {
            return ReadCore(file, isPac, mipmapLimit);
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            throw new PaaException("This is not a .paa or .pac texture, or the file is damaged.", e);
        }
    }

    private static PaaFile ReadCore(ReadOnlySpan<byte> file, bool isPac, int mipmapLimit)
    {
        int position = 0;
        PaaFormat format = (PaaFormat)BinaryPrimitives.ReadUInt16LittleEndian(file);
        if (format != PaaFormat.Index8 && Enum.IsDefined(format))
        {
            position = 2;
        }
        else
        {
            // No marker: a palette texture, or a .paa from before markers. The palette size below settles it.
            format = PaaFormat.Index8;
        }

        uint? average = null;
        uint? maximum = null;
        uint flags = 0;
        Swizzle swizzle = Swizzle.None;
        while (file.Slice(position, 4).SequenceEqual("GGAT"u8))
        {
            string name = Encoding.ASCII.GetString(file.Slice(position + 4, 4));
            int length = BinaryPrimitives.ReadInt32LittleEndian(file.Slice(position + 8, 4));
            ReadOnlySpan<byte> data = file.Slice(position + 12, length);
            position += 12 + length;
            switch (name)
            {
                case "CGVA":
                    average = BinaryPrimitives.ReadUInt32LittleEndian(data);
                    break;
                case "CXAM":
                    maximum = BinaryPrimitives.ReadUInt32LittleEndian(data);
                    break;
                case "GALF":
                    flags = BinaryPrimitives.ReadUInt32LittleEndian(data);
                    break;
                case "ZIWS":
                    swizzle = Swizzle.FromBytes(data);
                    break;
            }
        }

        uint[] palette = new uint[BinaryPrimitives.ReadUInt16LittleEndian(file.Slice(position, 2))];
        position += 2;
        if (format == PaaFormat.Index8 && palette.Length == 0 && !isPac)
        {
            format = PaaFormat.Argb4444;
        }

        for (int i = 0; i < palette.Length; i++, position += 3)
        {
            palette[i] = 0xFF000000 | file[position] | ((uint)file[position + 1] << 8) | ((uint)file[position + 2] << 16);
        }

        List<PaaMipmap> mipmaps = [];
        while (mipmaps.Count < mipmapLimit && position + 4 <= file.Length)
        {
            int width = BinaryPrimitives.ReadUInt16LittleEndian(file.Slice(position, 2));
            int height = BinaryPrimitives.ReadUInt16LittleEndian(file.Slice(position + 2, 2));
            position += 4;
            if (width == 0 || height == 0)
            {
                break;
            }

            // An impossible size that marks a palette mipmap as LZSS. The real size follows.
            bool paletteLzss = width == 1234 && height == 8765;
            if (paletteLzss)
            {
                width = BinaryPrimitives.ReadUInt16LittleEndian(file.Slice(position, 2));
                height = BinaryPrimitives.ReadUInt16LittleEndian(file.Slice(position + 2, 2));
                position += 4;
            }

            bool lzo = format.IsDxt() && (width & 0x8000) != 0;
            width &= LargestSide;
            int length = file[position] | (file[position + 1] << 8) | (file[position + 2] << 16);
            ReadOnlySpan<byte> stored = file.Slice(position + 3, length);
            position += 3 + length;

            int size = format.GetDataSize(width, height);
            byte[] data;
            if (lzo)
            {
                data = Lzo.Decompress(stored, size);
            }
            else if (format.IsDxt())
            {
                data = stored[..size].ToArray();
            }
            else if (format == PaaFormat.Index8 && !paletteLzss)
            {
                data = DecompressRuns(stored, size);
            }
            else
            {
                data = Lzss.Decompress(stored, size);
            }

            mipmaps.Add(new PaaMipmap(width, height, data));
        }

        if (mipmaps.Count == 0)
        {
            throw new PaaException("This texture has no image in it.");
        }

        return new PaaFile
        {
            Format = format,
            AverageColor = average,
            MaxColor = maximum,
            Alpha = (flags & 1) != 0 ? PaaAlpha.Smooth : (flags & 2) != 0 ? PaaAlpha.OnOrOff : PaaAlpha.None,
            Swizzle = swizzle,
            Palette = palette,
            Mipmaps = mipmaps,
        };
    }

    private static byte[] DecompressRuns(ReadOnlySpan<byte> source, int size)
    {
        byte[] output = new byte[size];
        int ip = 0;
        int op = 0;
        while (op < size)
        {
            int code = source[ip++];
            if ((code & 0x80) != 0)
            {
                output.AsSpan(op, code - 0x7F).Fill(source[ip++]);
                op += code - 0x7F;
            }
            else
            {
                source.Slice(ip, code + 1).CopyTo(output.AsSpan(op));
                ip += code + 1;
                op += code + 1;
            }
        }

        return output;
    }

    /// <summary>Decodes a mipmap to the channels as they are stored, before the swizzle is undone.</summary>
    public Image32 DecodeStored(int index = 0)
    {
        PaaMipmap mipmap = Mipmaps[index];
        Image32 image = Format.IsDxt()
            ? Dxt.Decode(mipmap.Data, mipmap.Width, mipmap.Height, Format)
            : DecodePixels(mipmap);

        if (MaxColor is { } maximum && maximum != 0xFFFFFFFF)
        {
            byte[] pixels = image.Pixels;
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i] = (byte)((pixels[i] * (maximum >> ((i & 3) * 8) & 255) + 127) / 255);
            }
        }

        return image;
    }

    /// <summary>Decodes a mipmap to the picture an artist expects to see.</summary>
    public Image32 DecodePicture(int index = 0)
    {
        Image32 image = DecodeStored(index);
        Swizzle.ToPicture(image);
        return image;
    }

    private Image32 DecodePixels(PaaMipmap mipmap)
    {
        Image32 image = new(mipmap.Width, mipmap.Height);
        Span<byte> pixels = image.Pixels;
        ReadOnlySpan<byte> data = mipmap.Data;
        for (int i = 0; i < pixels.Length / 4; i++)
        {
            uint color;
            if (Format == PaaFormat.Index8)
            {
                color = Palette[data[i]];
            }
            else if (Format == PaaFormat.Argb8888)
            {
                color = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(i * 4, 4));
            }
            else
            {
                uint value = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(i * 2, 2));
                color = Format switch
                {
                    PaaFormat.Argb4444 => ((value >> 12) * 17 << 24) | ((value >> 8 & 15) * 17 << 16) | ((value >> 4 & 15) * 17 << 8) | ((value & 15) * 17),
                    PaaFormat.Argb1555 => ((value >> 15) * 255 << 24) | (Expand5(value >> 10 & 31) << 16) | (Expand5(value >> 5 & 31) << 8) | Expand5(value & 31),
                    _ => (value >> 8 << 24) | ((value & 255) * 0x010101),
                };
            }

            BinaryPrimitives.WriteUInt32LittleEndian(pixels.Slice(i * 4, 4), color);
        }

        return image;
    }

    private static uint Expand5(uint value) => (value << 3) | (value >> 2);

    /// <summary>Encodes one mipmap from its stored channels.</summary>
    public static PaaMipmap EncodeStored(Image32 image, PaaFormat format, CancellationToken cancellation = default)
    {
        if (format.IsDxt())
        {
            return new PaaMipmap(image.Width, image.Height, Dxt.Encode(image, format, cancellation));
        }

        byte[] data = new byte[format.GetDataSize(image.Width, image.Height)];
        ReadOnlySpan<byte> pixels = image.Pixels;
        for (int i = 0; i < pixels.Length / 4; i++)
        {
            int b = pixels[i * 4];
            int g = pixels[i * 4 + 1];
            int r = pixels[i * 4 + 2];
            int a = pixels[i * 4 + 3];
            int value = format switch
            {
                PaaFormat.Argb4444 => (Reduce(a, 15) << 12) | (Reduce(r, 15) << 8) | (Reduce(g, 15) << 4) | Reduce(b, 15),
                PaaFormat.Argb1555 => (a >= 128 ? 0x8000 : 0) | (Reduce(r, 31) << 10) | (Reduce(g, 31) << 5) | Reduce(b, 31),
                PaaFormat.Ai88 => (a << 8) | Gray(r, g, b),
                _ => throw new ArgumentException("This format cannot be written.", nameof(format)),
            };
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 2, 2), (ushort)value);
        }

        return new PaaMipmap(image.Width, image.Height, data);

        static int Reduce(int value, int most) => (value * most + 127) / 255;
    }

    internal static int Gray(int r, int g, int b) => r == g && g == b ? r : (r * 299 + g * 587 + b * 114 + 500) / 1000;

    public byte[] ToArray()
    {
        if (Format == PaaFormat.Index8 || Format == PaaFormat.Argb8888)
        {
            throw new InvalidOperationException("This format cannot be written.");
        }

        // Compressing the large mipmaps takes most of the time, so do them side by side.
        byte[][] stored = new byte[Mipmaps.Count][];
        bool[] lzo = new bool[Mipmaps.Count];
        Parallel.For(0, Mipmaps.Count, i =>
        {
            PaaMipmap mipmap = Mipmaps[i];
            stored[i] = mipmap.Data;
            if (!Format.IsDxt())
            {
                stored[i] = Lzss.Compress(mipmap.Data);
            }
            else if (mipmap.Width >= LzoMinimumWidth)
            {
                byte[] compressed = Lzo.Compress(mipmap.Data);
                if (compressed.Length < mipmap.Data.Length)
                {
                    stored[i] = compressed;
                    lzo[i] = true;
                }
            }

            if (stored[i].Length > 0xFFFFFF)
            {
                throw new PaaException($"The {mipmap.Width} x {mipmap.Height} image does not fit in a .paa file in this format.");
            }
        });

        using MemoryStream output = new(stored.Sum(s => s.Length) + 256);
        using BinaryWriter writer = new(output);
        writer.Write((ushort)Format);
        WriteTag("CGVA", AverageColor ?? 0xFFFFFFFF);
        WriteTag("CXAM", MaxColor ?? 0xFFFFFFFF);
        if (Alpha != PaaAlpha.None)
        {
            WriteTag("GALF", (uint)Alpha);
        }

        if (!Swizzle.IsNone)
        {
            WriteTag("ZIWS", BinaryPrimitives.ReadUInt32LittleEndian(Swizzle.ToBytes()));
        }

        writer.Write("GGATSFFO"u8);
        writer.Write(OffsetCount * 4);
        int offset = (int)output.Position + OffsetCount * 4 + 2;
        for (int i = 0; i < OffsetCount; i++)
        {
            writer.Write(i < stored.Length ? offset : 0);
            offset += i < stored.Length ? stored[i].Length + 7 : 0;
        }

        // No palette.
        writer.Write((ushort)0);
        for (int i = 0; i < stored.Length; i++)
        {
            writer.Write((ushort)(Mipmaps[i].Width | (lzo[i] ? 0x8000 : 0)));
            writer.Write((ushort)Mipmaps[i].Height);
            writer.Write((byte)stored[i].Length);
            writer.Write((ushort)(stored[i].Length >> 8));
            writer.Write(stored[i]);
        }

        writer.Write(new byte[6]);
        writer.Flush();
        return output.ToArray();

        void WriteTag(string name, uint value)
        {
            writer.Write("GGAT"u8);
            writer.Write(Encoding.ASCII.GetBytes(name));
            writer.Write(4);
            writer.Write(value);
        }
    }
}
