using OpenPAA.Paa;
using Xunit;

namespace OpenPAA.Tests;

public class TextureTypeTests
{
    [Theory]
    [InlineData("rifle_co.paa", TextureKind.Color)]
    [InlineData("leaves_ca.paa", TextureKind.Color)]
    [InlineData(@"C:\mod\data\Rifle_NOHQ.paa", TextureKind.NormalHq)]
    [InlineData("rifle_smdi.paa", TextureKind.Specular)]
    [InlineData("rifle_as.paa", TextureKind.AmbientShadow)]
    [InlineData("camo_mask.paa", TextureKind.Data)]
    [InlineData("wall_dt.paa", TextureKind.Detail)]
    public void KnowsTheSuffixes(string name, TextureKind expected) => Assert.Equal(expected, TextureType.FromFileName(name)!.Kind);

    [Theory]
    [InlineData("logo.paa")]
    [InlineData("wood_old.paa")]
    [InlineData("")]
    public void LeavesOtherNamesOpen(string name) => Assert.Null(TextureType.FromFileName(name));

    [Fact]
    public void NoSuffixBelongsToTwoTypes()
    {
        string[] suffixes = TextureType.All.SelectMany(t => t.Suffixes).ToArray();
        Assert.Equal(suffixes.Length, suffixes.Distinct().Count());
        Assert.Equal(Enum.GetValues<TextureKind>().Order(), TextureType.All.Select(t => t.Kind).Order());
    }

    /// <summary>Paint.NET does not tell the plugin the file name, so opened files have to be recognised by their contents.</summary>
    [Theory]
    [InlineData("color_co")]
    [InlineData("color_mask")]
    [InlineData("color_mc")]
    [InlineData("color_smdi")]
    [InlineData("color_dtsmdi")]
    [InlineData("color_as")]
    [InlineData("color_cdt")]
    [InlineData("alpha_ca")]
    [InlineData("alpha_mc")]
    [InlineData("alpha_dt")]
    [InlineData("alpha_adshq")]
    [InlineData("height_nopx")]
    [InlineData("alpha_sky")]
    [InlineData("normal_nohq")]
    [InlineData("normal_novhq")]
    [InlineData("normal_no")]
    [InlineData("normal_ns")]
    public void RecognisesFilesFromBohemiasConverter(string name) =>
        Assert.Equal(TextureType.FromFileName(name + ".paa")!.Kind, TextureType.Detect(Fixture.Paa(name + ".paa")).Kind);
}
