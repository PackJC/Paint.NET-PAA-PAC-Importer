using System.Buffers.Binary;

namespace OpenPAA.Paa;

/// <summary>The LZSS variant used for every mipmap that is not DXT. A signed byte sum follows the data.</summary>
public static class Lzss
{
    private const int MaxDistance = 4095;
    private const int MinMatch = 3;
    private const int MaxMatch = 18;

    public static byte[] Decompress(ReadOnlySpan<byte> source, int size)
    {
        byte[] output = new byte[size];
        int ip = 0;
        int op = 0;
        int sum = 0;

        try
        {
            while (op < size)
            {
                int flags = source[ip++];
                for (int bit = 0; bit < 8 && op < size; bit++, flags >>= 1)
                {
                    if ((flags & 1) != 0)
                    {
                        byte value = source[ip++];
                        output[op++] = value;
                        sum += (sbyte)value;
                        continue;
                    }

                    int low = source[ip++];
                    int high = source[ip++];
                    int from = op - (low | ((high & 0xF0) << 4));
                    int length = (high & 0x0F) + MinMatch;
                    for (int i = 0; i < length && op < size; i++, from++)
                    {
                        // The window starts out filled with spaces, so a match may begin before the data.
                        byte value = from < 0 ? (byte)' ' : output[from];
                        output[op++] = value;
                        sum += (sbyte)value;
                    }
                }
            }

            if (BinaryPrimitives.ReadInt32LittleEndian(source.Slice(ip, 4)) != sum)
            {
                throw new PaaException("The texture data is damaged: a mipmap has the wrong checksum.");
            }
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException)
        {
            throw new PaaException("The texture data is damaged: a mipmap could not be decompressed.", e);
        }

        return output;
    }

    public static byte[] Compress(ReadOnlySpan<byte> source)
    {
        List<byte> output = new(source.Length + source.Length / 8 + 16);
        int[] head = new int[1 << 16];
        Array.Fill(head, -1);
        int[] previous = new int[source.Length];
        int sum = 0;
        foreach (byte value in source)
        {
            sum += (sbyte)value;
        }

        int position = 0;
        while (position < source.Length)
        {
            int flagsAt = output.Count;
            int flags = 0;
            output.Add(0);

            for (int bit = 0; bit < 8 && position < source.Length; bit++)
            {
                int best = 0;
                int distance = 0;
                int most = Math.Min(MaxMatch, source.Length - position);
                if (most >= MinMatch)
                {
                    int candidate = head[Hash(source, position)];
                    for (int chain = 0; candidate >= 0 && chain < 64 && position - candidate <= MaxDistance; chain++)
                    {
                        int length = source.Slice(position, most).CommonPrefixLength(source[candidate..]);
                        if (length > best)
                        {
                            best = length;
                            distance = position - candidate;
                            if (best == most)
                            {
                                break;
                            }
                        }

                        candidate = previous[candidate];
                    }
                }

                int step = 1;
                if (best >= MinMatch)
                {
                    output.Add((byte)distance);
                    output.Add((byte)(((distance >> 4) & 0xF0) | (best - MinMatch)));
                    step = best;
                }
                else
                {
                    flags |= 1 << bit;
                    output.Add(source[position]);
                }

                for (int end = position + step; position < end; position++)
                {
                    if (position + MinMatch <= source.Length)
                    {
                        int hash = Hash(source, position);
                        previous[position] = head[hash];
                        head[hash] = position;
                    }
                }
            }

            output[flagsAt] = (byte)flags;
        }

        byte[] checksum = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(checksum, sum);
        output.AddRange(checksum);
        return output.ToArray();
    }

    private static int Hash(ReadOnlySpan<byte> source, int position)
        => ((source[position] << 8) ^ (source[position + 1] << 4) ^ source[position + 2]) & 0xFFFF;
}
