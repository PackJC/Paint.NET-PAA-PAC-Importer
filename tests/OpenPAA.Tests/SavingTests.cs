using OpenPAA.Paa;
using Xunit;

namespace OpenPAA.Tests;

public class SavingTests
{
    public static IEnumerable<object[]> Kinds => Enum.GetValues<TextureKind>().Select(k => new object[] { k });

    /// <summary>The same picture through this encoder and through the one in Fixtures/make_fixtures.py, which shares no code with it.</summary>
    [Theory]
    [InlineData("color_co")]
    [InlineData("color_mask")]
    [InlineData("color_smdi")]
    [InlineData("color_dtsmdi")]
    [InlineData("color_as")]
    [InlineData("color_ads")]
    [InlineData("color_cdt")]
    [InlineData("alpha_ca")]
    [InlineData("alpha_mc")]
    [InlineData("alpha_4444", TextureKind.Data)]
    [InlineData("alpha_1555", TextureKind.Data)]
    [InlineData("alpha_dt")]
    [InlineData("height_nopx")]
    [InlineData("alpha_sky")]
    [InlineData("normal_nohq")]
    [InlineData("normal_novhq")]
    [InlineData("normal_no")]
    [InlineData("normal_ns")]
    public void MatchesAnotherEncoder(string name, TextureKind? kind = null) =>
        SavesLike(Fixture.Paa(name + ".paa"), name, kind is { } k ? TextureType.Get(k) : TextureType.FromFileName(name + ".paa")!);

    /// <summary>Saves the picture that a file was made from, and checks that the result is as good as the same.</summary>
    internal static void SavesLike(PaaFile theirs, string name, TextureType type)
    {
        PaaFile ours = PaaFile.Read(PaaEncoder.Encode(Fixture.Png(name.Split('_')[0] + ".png"), type, theirs.Format));

        Assert.Equal(theirs.Format, ours.Format);
        Assert.Equal(theirs.Swizzle, ours.Swizzle);
        Assert.Equal(theirs.Alpha, ours.Alpha);
        Assert.Equal(theirs.MaxColor, ours.MaxColor);
        int average = Compare.Colors(theirs.AverageColor!.Value, ours.AverageColor!.Value);
        Assert.True(average <= 8, $"The average colour is {ours.AverageColor:x8} and not {theirs.AverageColor:x8}.");
        Assert.Equal(theirs.Mipmaps.Select(m => (m.Width, m.Height)), ours.Mipmaps.Select(m => (m.Width, m.Height)));
        for (int i = 0; i < theirs.Mipmaps.Count; i++)
        {
            // With only a few blocks left, how each encoder rounds their colours matters more than the mipmap filter.
            if (theirs.Mipmaps[i].Width * theirs.Mipmaps[i].Height < 256)
            {
                break;
            }

            double difference = Compare.Areas(theirs.DecodePicture(i), ours.DecodePicture(i));
            Assert.True(difference < 3.5, $"Mipmap {i} differs by {difference:F1} on average.");
        }
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void SavingAnOpenedFileChangesNothing(TextureKind kind)
    {
        TextureType type = TextureType.Get(kind);
        foreach ((int width, int height) in new[] { (256, 256), (512, 64), (32, 128), (4, 4) })
        {
            foreach (bool translucent in new[] { false, true })
            {
                PaaFile first = PaaFile.Read(PaaEncoder.Encode(Fixture.Draw(width, height, translucent), type));
                Image32 opened = first.DecodePicture();
                PaaFile second = PaaFile.Read(PaaEncoder.Encode(opened, type, first.Format));
                Assert.Equal(0, Compare.Largest(opened, second.DecodePicture()));
                Assert.Equal((first.Format, first.Swizzle, first.Alpha), (second.Format, second.Swizzle, second.Alpha));
                Assert.Equal(first.Mipmaps.Count, second.Mipmaps.Count);
            }
        }
    }

    [Theory]
    [InlineData(PaaFormat.Dxt1, 6)]
    [InlineData(PaaFormat.Dxt5, 6)]
    [InlineData(PaaFormat.Argb4444, 5)]
    [InlineData(PaaFormat.Argb1555, 3)]
    public void KeepsThePictureCloseToTheOriginal(PaaFormat format, double most)
    {
        Image32 picture = Fixture.Png("color.png");
        PaaFile file = PaaFile.Read(PaaEncoder.Encode(picture, TextureType.Get(TextureKind.Color), format));
        Assert.Equal(format, file.Format);
        Assert.InRange(Compare.Mean(picture, file.DecodePicture()), 0, most);
    }

    [Fact]
    public void ChoosesTheFormatByTransparency()
    {
        TextureType color = TextureType.Get(TextureKind.Color);
        PaaFile opaque = PaaFile.Read(PaaEncoder.Encode(Fixture.Draw(64, 64), color));
        PaaFile translucent = PaaFile.Read(PaaEncoder.Encode(Fixture.Draw(64, 64, translucent: true), color));
        Assert.Equal((PaaFormat.Dxt1, PaaAlpha.None), (opaque.Format, opaque.Alpha));
        Assert.Equal((PaaFormat.Dxt5, PaaAlpha.Smooth), (translucent.Format, translucent.Alpha));
    }

    [Fact]
    public void WritesTheHeaderThatTheGameExpects()
    {
        byte[] file = PaaEncoder.Encode(Fixture.Draw(512, 512, translucent: true), TextureType.Get(TextureKind.NormalHq));
        Assert.Equal([0x05, 0xFF], file[..2]);
        int at = 2;
        foreach ((string tag, int size) in new[] { ("CGVA", 4), ("CXAM", 4), ("GALF", 4), ("ZIWS", 4), ("SFFO", 64) })
        {
            Assert.Equal("GGAT" + tag, System.Text.Encoding.ASCII.GetString(file, at, 8));
            Assert.Equal(size, BitConverter.ToInt32(file, at + 8));
            if (tag == "SFFO")
            {
                // Each offset points at the width of a mipmap, and the unused ones are zero.
                int[] offsets = Enumerable.Range(0, 16).Select(i => BitConverter.ToInt32(file, at + 12 + i * 4)).ToArray();
                Assert.Equal([512, 256, 128, 64, 32, 16, 8, 4], offsets.TakeWhile(o => o != 0).Select(o => BitConverter.ToUInt16(file, o) & 0x7FFF));
                Assert.All(offsets.Skip(8), o => Assert.Equal(0, o));

                // Mipmaps from 256 pixels up are LZO compressed, as this picture gets smaller by it.
                Assert.Equal([true, true, false, false], offsets.Take(4).Select(o => (BitConverter.ToUInt16(file, o) & 0x8000) != 0));
            }

            at += 12 + size;
        }

        Assert.Equal(new byte[6], file[^6..]);
    }

    [Theory]
    [InlineData(1000, 600, "1024 x 512")]
    [InlineData(2, 2, "4 x 4")]
    [InlineData(8192, 4096, "4096 x 4096")]
    [InlineData(512, 500, "512 x 512")]
    public void ExplainsSizesThatDoNotWork(int width, int height, string nearest)
    {
        PaaException error = Assert.Throws<PaaException>(() => PaaEncoder.CheckSize(width, height));
        Assert.Contains($"{width} x {height}", error.Message);
        Assert.Contains(nearest, error.Message);
    }

    [Fact]
    public void Dxt5ColorsReadTheSameByTheRulesOfDxt1()
    {
        // Bohemia's converter reads DXT5 colours that way, so the first endpoint may not be the smaller one.
        PaaMipmap mipmap = PaaFile.EncodeStored(Fixture.Draw(256, 256, translucent: true, seed: 5), PaaFormat.Dxt5);
        PaaFile file = new() { Format = PaaFormat.Dxt5, Mipmaps = [mipmap] };
        byte[] blocks = Dxt.Encode(file.DecodeStored(), PaaFormat.Dxt5);
        for (int i = 8; i < blocks.Length; i += 16)
        {
            Assert.True(BitConverter.ToUInt16(blocks, i) >= BitConverter.ToUInt16(blocks, i + 2));
        }
    }
}
