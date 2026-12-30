using System.Buffers.Binary;

namespace OpenPAA.Paa;

/// <summary>LZO1X, which .paa uses for DXT mipmaps that are 256 or more pixels wide.</summary>
public static class Lzo
{
    private const int M2MaxDistance = 0x0800;
    private const int M3MaxDistance = 0x4000;
    private const int M4MaxDistance = 0xBFFF;
    private const int HashBits = 15;
    private const int MaxChain = 48;
    private const int MinMatch = 3;

    public static byte[] Decompress(ReadOnlySpan<byte> source, int size)
    {
        byte[] output = new byte[size];
        int ip = 0;
        int op = 0;

        // How many literals the previous instruction copied: 0, 1 to 3, or 4 for a long run.
        // It decides what an instruction below 16 means.
        int state = 0;

        try
        {
            if (source[0] > 17)
            {
                int first = source[ip++] - 17;
                CopyLiterals(source, ref ip, output, ref op, first);
                state = Math.Min(first, 4);
            }

            while (true)
            {
                int code = source[ip++];
                int length;
                int distance;
                int trailing;

                if (code < 16)
                {
                    if (state == 0)
                    {
                        int run = code == 0 ? ReadLength(source, ref ip, 15) : code;
                        CopyLiterals(source, ref ip, output, ref op, run + 3);
                        state = 4;
                        continue;
                    }

                    trailing = code & 3;
                    distance = (source[ip++] << 2) + (code >> 2) + 1;
                    length = 2;
                    if (state == 4)
                    {
                        distance += M2MaxDistance;
                        length = 3;
                    }
                }
                else if (code >= 64)
                {
                    trailing = code & 3;
                    distance = (source[ip++] << 3) + ((code >> 2) & 7) + 1;
                    length = (code >> 5) + 1;
                }
                else
                {
                    int lengthMask = code >= 32 ? 31 : 7;
                    length = code & lengthMask;
                    if (length == 0)
                    {
                        length = ReadLength(source, ref ip, lengthMask);
                    }

                    length += 2;
                    int word = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(ip, 2));
                    ip += 2;
                    trailing = word & 3;
                    distance = word >> 2;
                    if (code >= 32)
                    {
                        distance += 1;
                    }
                    else
                    {
                        distance += (code & 8) << 11;
                        if (distance == 0)
                        {
                            // End marker.
                            if (op != size)
                            {
                                throw new PaaException("The texture data is damaged: a mipmap is shorter than it should be.");
                            }

                            return output;
                        }

                        distance += 0x4000;
                    }
                }

                int from = op - distance;
                if (from < 0 || op + length > size)
                {
                    throw new PaaException("The texture data is damaged: a mipmap could not be decompressed.");
                }

                for (int i = 0; i < length; i++)
                {
                    output[op++] = output[from++];
                }

                CopyLiterals(source, ref ip, output, ref op, trailing);
                state = trailing;
            }
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException or ArgumentException)
        {
            throw new PaaException("The texture data is damaged: a mipmap could not be decompressed.", e);
        }
    }

    private static int ReadLength(ReadOnlySpan<byte> source, ref int ip, int length)
    {
        while (source[ip] == 0)
        {
            length = checked(length + 255);
            ip++;
        }

        return length + source[ip++];
    }

    private static void CopyLiterals(ReadOnlySpan<byte> source, ref int ip, byte[] output, ref int op, int count)
    {
        source.Slice(ip, count).CopyTo(output.AsSpan(op, count));
        ip += count;
        op += count;
    }

    public static byte[] Compress(ReadOnlySpan<byte> source)
    {
        Writer writer = new(source.Length);
        int[] head = new int[1 << HashBits];
        Array.Fill(head, -1);
        int[] previous = new int[source.Length];

        int position = 0;
        int literalStart = 0;
        int matchLimit = source.Length - MinMatch;

        while (position <= matchLimit)
        {
            int length = FindMatch(source, position, head, previous, out int distance);
            if (length == 0)
            {
                Insert(source, position++, head, previous);
                continue;
            }

            // Look one byte ahead, as a longer match there is usually worth a literal here.
            if (position < matchLimit && length < 64)
            {
                Insert(source, position, head, previous);
                int nextLength = FindMatch(source, position + 1, head, previous, out int nextDistance);
                if (nextLength > length + 1)
                {
                    position++;
                    length = nextLength;
                    distance = nextDistance;
                    Insert(source, position, head, previous);
                }
            }
            else
            {
                Insert(source, position, head, previous);
            }

            writer.Literals(source[literalStart..position]);
            writer.Match(length, distance);

            int end = position + length;
            for (int i = position + 1; i < end && i <= matchLimit; i++)
            {
                Insert(source, i, head, previous);
            }

            position = end;
            literalStart = end;
        }

        writer.Literals(source[literalStart..]);
        return writer.Finish();
    }

    private static int Hash(ReadOnlySpan<byte> source, int position)
        => (int)(((source[position] | ((uint)source[position + 1] << 8) | ((uint)source[position + 2] << 16)) * 2654435761u) >> (32 - HashBits));

    private static void Insert(ReadOnlySpan<byte> source, int position, int[] head, int[] previous)
    {
        int hash = Hash(source, position);
        previous[position] = head[hash];
        head[hash] = position;
    }

    private static int FindMatch(ReadOnlySpan<byte> source, int position, int[] head, int[] previous, out int distance)
    {
        distance = 0;
        int best = 0;
        int bestGain = 0;
        ReadOnlySpan<byte> current = source[position..];

        int candidate = head[Hash(source, position)];
        for (int chain = 0; candidate >= 0 && chain < MaxChain; chain++, candidate = previous[candidate])
        {
            int offset = position - candidate;
            if (offset > M4MaxDistance)
            {
                break;
            }

            if (best > 0 && (best >= current.Length || source[candidate + best] != current[best]))
            {
                continue;
            }

            int length = current.CommonPrefixLength(source[candidate..]);

            // A nearer match has a shorter code, so compare the bytes saved and not just the length.
            int gain = length - (offset <= M2MaxDistance && length <= 8 ? 2 : 3);
            if (length >= MinMatch && gain > bestGain)
            {
                best = length;
                bestGain = gain;
                distance = offset;
            }
        }

        return best;
    }

    private sealed class Writer
    {
        private byte[] buffer;
        private int length;

        public Writer(int sourceLength) => buffer = new byte[sourceLength + sourceLength / 16 + 64];

        private void Put(int value)
        {
            if (length == buffer.Length)
            {
                Array.Resize(ref buffer, buffer.Length * 2);
            }

            buffer[length++] = (byte)value;
        }

        private void PutLength(int value)
        {
            for (; value > 255; value -= 255)
            {
                Put(0);
            }

            Put(value);
        }

        public void Literals(ReadOnlySpan<byte> bytes)
        {
            int count = bytes.Length;
            if (count == 0)
            {
                return;
            }

            if (length == 0 && count <= 238)
            {
                Put(17 + count);
            }
            else if (count <= 3)
            {
                // Up to three literals fit in the spare bits of the match before them.
                buffer[length - 2] |= (byte)count;
            }
            else if (count <= 18)
            {
                Put(count - 3);
            }
            else
            {
                Put(0);
                PutLength(count - 18);
            }

            foreach (byte value in bytes)
            {
                Put(value);
            }
        }

        public void Match(int count, int distance)
        {
            if (count <= 8 && distance <= M2MaxDistance)
            {
                distance--;
                Put(((count - 1) << 5) | ((distance & 7) << 2));
                Put(distance >> 3);
                return;
            }

            int marker;
            int longest;
            if (distance <= M3MaxDistance)
            {
                distance--;
                marker = 32;
                longest = 33;
            }
            else
            {
                distance -= 0x4000;
                marker = 16 | ((distance & 0x4000) >> 11);
                longest = 9;
            }

            if (count <= longest)
            {
                Put(marker | (count - 2));
            }
            else
            {
                Put(marker);
                PutLength(count - longest);
            }

            Put(distance << 2);
            Put(distance >> 6);
        }

        public byte[] Finish()
        {
            Put(17);
            Put(0);
            Put(0);
            return buffer.AsSpan(0, length).ToArray();
        }
    }
}
