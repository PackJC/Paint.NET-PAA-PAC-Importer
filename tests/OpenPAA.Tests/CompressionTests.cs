using OpenPAA.Paa;
using Xunit;

namespace OpenPAA.Tests;

public class CompressionTests
{
    public static IEnumerable<object[]> Seeds => Enumerable.Range(0, 8).Select(i => new object[] { i });

    [Theory]
    [MemberData(nameof(Seeds))]
    public void LzoGivesBackWhatWentIn(int seed)
    {
        foreach (byte[] data in Awkward(seed, 150))
        {
            Assert.Equal(data, Lzo.Decompress(Lzo.Compress(data), data.Length));
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void LzssGivesBackWhatWentIn(int seed)
    {
        foreach (byte[] data in Awkward(seed, 60))
        {
            Assert.Equal(data, Lzss.Decompress(Lzss.Compress(data), data.Length));
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void DamagedDataIsRefused(int seed)
    {
        Random random = new(seed);
        foreach (byte[] data in Awkward(seed, 60))
        {
            foreach (Func<byte[], byte[]> read in new Func<byte[], byte[]>[]
            {
                damaged => Lzo.Decompress(damaged, data.Length),
                damaged => Lzss.Decompress(damaged, data.Length),
            })
            {
                byte[] damaged = Lzo.Compress(data);
                damaged[random.Next(damaged.Length)] ^= (byte)random.Next(1, 256);
                try
                {
                    // Damage that still makes sense gives other bytes, which is fine. It must never read or write outside.
                    Assert.Equal(data.Length, read(damaged[..random.Next(damaged.Length + 1)]).Length);
                }
                catch (PaaException)
                {
                }
            }
        }
    }

    /// <summary>Runs, repeats at all distances and noise in random lengths, which reach every kind of LZO instruction.</summary>
    private static IEnumerable<byte[]> Awkward(int seed, int count)
    {
        Random random = new(seed);
        for (int i = 0; i < count; i++)
        {
            List<byte> data = [];
            int target = 1 + (int)Math.Pow(random.NextDouble() * 60, 2.7);
            while (data.Count < target)
            {
                int length = 1 + (int)Math.Pow(random.NextDouble() * 22, 2.2);
                switch (random.Next(3))
                {
                    case 0:
                        data.AddRange(Enumerable.Repeat((byte)random.Next(256), length));
                        break;
                    case 1:
                        byte[] noise = new byte[length];
                        random.NextBytes(noise);
                        data.AddRange(noise);
                        break;
                    default:
                        int distance = 1 + (int)(Math.Pow(random.NextDouble(), 3) * (data.Count - 1));
                        for (int k = 0; k < length && data.Count > 0; k++)
                        {
                            data.Add(data[^Math.Min(distance, data.Count)]);
                        }

                        break;
                }
            }

            yield return data.ToArray();
        }
    }
}
