using OpenPAA.Paa;
using Xunit;

namespace OpenPAA.Tests;

/// <summary>Files made by the converter in DayZ Tools, compared with how that converter reads them.</summary>
public class ReadingTests
{
    [Theory]
    [InlineData("color_co")]
    [InlineData("color_mask")]
    [InlineData("color_mc")]
    [InlineData("color_smdi")]
    [InlineData("color_dtsmdi")]
    [InlineData("color_as")]
    [InlineData("color_ads")]
    [InlineData("color_cdt")]
    [InlineData("alpha_ca")]
    [InlineData("alpha_mc")]
    [InlineData("alpha_4444")]
    [InlineData("alpha_1555")]
    [InlineData("alpha_88")]
    [InlineData("height_nopx")]
    [InlineData("alpha_sky")]
    [InlineData("normal_nohq")]
    [InlineData("normal_no")]
    [InlineData("normal_ns")]
    [InlineData("legacy_tdxt2")]
    [InlineData("legacy_tdxt3")]
    [InlineData("legacy_tdxt4")]
    [InlineData("legacy_targb8888")]
    public void LooksTheSameAsInBohemiasConverter(string name) =>
        Assert.InRange(Compare.Largest(Fixture.Png(name + ".png"), Fixture.Paa(name + ".paa").DecodePicture()), 0, 1);

    /// <summary>These open without transparency on purpose, because it only repeats a colour channel or is not stored.</summary>
    [Theory]
    [InlineData("alpha_dt")]
    [InlineData("alpha_adshq")]
    [InlineData("normal_novhq")]
    public void HasTheSameColorsAsInBohemiasConverter(string name)
    {
        Image32 picture = Fixture.Paa(name + ".paa").DecodePicture();
        Assert.InRange(Compare.Largest(Fixture.Png(name + ".png"), picture, alpha: false), 0, 1);
        Assert.All(Enumerable.Range(0, picture.Width * picture.Height), i => Assert.Equal(255, picture.Pixels[i * 4 + 3]));
    }

    [Theory]
    [InlineData("legacy_tp8.pac")]
    [InlineData("legacy_tp8.paa")]
    public void OpensPaletteFiles(string name)
    {
        PaaFile file = Fixture.Paa(name);
        Assert.Equal(PaaFormat.Index8, file.Format);
        Assert.InRange(Compare.Largest(Fixture.Png("legacy_tp8.png"), file.DecodePicture()), 0, 1);
    }

    [Theory]
    [InlineData("alpha_ca.paa")]
    [InlineData("alpha_4444.paa")]
    [InlineData("legacy_tp8.pac")]
    public void DamagedFilesGiveAClearError(string name)
    {
        byte[] whole = Fixture.Bytes(name);
        Random random = new(3);
        for (int i = 0; i < 400; i++)
        {
            byte[] damaged = i < 200 ? whole[..random.Next(whole.Length)] : (byte[])whole.Clone();
            for (int k = 0; i >= 200 && k < 3; k++)
            {
                damaged[random.Next(i % 2 == 0 ? 200 : damaged.Length)] = (byte)random.Next(256);
            }

            try
            {
                PaaFile.Read(damaged, name.EndsWith(".pac")).DecodePicture();
            }
            catch (PaaException e)
            {
                Assert.NotEmpty(e.Message);
            }
        }
    }

    [Fact]
    public void OtherFilesAreRefused()
    {
        Assert.Throws<PaaException>(() => PaaFile.Read([]));
        Assert.Throws<PaaException>(() => PaaFile.Read(Fixture.Bytes("color.png")));
    }
}
