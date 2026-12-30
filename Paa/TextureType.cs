namespace OpenPAA.Paa;

/// <summary>The kinds of texture that DayZ handles differently. The names appear in saved settings, so do not rename them.</summary>
public enum TextureKind
{
    Color,
    Data,
    NormalHq,
    Normal,
    NormalPlain,
    NormalParallax,
    NormalVhq,
    Specular,
    SpecularFull,
    AmbientShadow,
    AmbientShadowHq,
    Detail,
    ColorDetail,
    Sky,
}

/// <summary>
/// How one kind of texture is stored. This follows TexConvert.cfg, the settings of the converter in DayZ Tools.
/// </summary>
/// <param name="Format">The only format this kind uses, or null if there is a choice.</param>
public sealed record TextureType(
    TextureKind Kind, string Name, string[] Suffixes, PaaFormat? Format, Swizzle Swizzle, MipmapFilter Filter)
{
    /// <summary>The size of the areas that <see cref="Detect"/> compares.</summary>
    private const int Cell = 4;

    public static IReadOnlyList<TextureType> All { get; } =
    [
        new(TextureKind.Color, "Color", ["co", "ca", "cat", "can"], null, Swizzle.None, MipmapFilter.Color),
        new(TextureKind.Data, "Mask, macro or other data", ["mask", "mc", "lco", "lca", "mco", "pr"], null, Swizzle.None, MipmapFilter.Data),
        new(TextureKind.NormalHq, "Normal map", ["nohq", "nshq", "nofhq"], PaaFormat.Dxt5, new(5, 4, 2, 3), MipmapFilter.Normal),
        new(TextureKind.Normal, "Normal map, low quality", ["no"], PaaFormat.Dxt1, new(8, 1, 2, 3), MipmapFilter.Normal),
        new(TextureKind.NormalPlain, "Normal map, channels as drawn", ["ns", "non", "nof", "noex"], null, Swizzle.None, MipmapFilter.Normal),
        new(TextureKind.NormalParallax, "Normal map with height in alpha", ["nopx"], PaaFormat.Dxt5, new(5, 0, 2, 3), MipmapFilter.Normal),
        new(TextureKind.NormalVhq, "Normal map without blue", ["novhq"], PaaFormat.Dxt5, new(5, 8, 2, 8), MipmapFilter.Normal),
        new(TextureKind.Specular, "Specular or ambient, without red", ["smdi", "ads"], PaaFormat.Dxt1, new(8, 8, 2, 3), MipmapFilter.Data),
        new(TextureKind.SpecularFull, "Specular, all colors", ["sm", "dtsmdi"], PaaFormat.Dxt1, new(8, 1, 2, 3), MipmapFilter.Data),
        new(TextureKind.AmbientShadow, "Ambient shadow", ["as"], PaaFormat.Dxt1, new(8, 8, 2, 8), MipmapFilter.Data),
        new(TextureKind.AmbientShadowHq, "Ambient shadow, high quality", ["adshq"], PaaFormat.Dxt5, new(2, 9, 3, 9), MipmapFilter.Data),
        new(TextureKind.Detail, "Detail", ["dt", "detail"], PaaFormat.Dxt1, Swizzle.AlphaToGray, MipmapFilter.Fade),
        new(TextureKind.ColorDetail, "Color detail", ["cdt"], PaaFormat.Dxt1, Swizzle.None, MipmapFilter.Fade),
        new(TextureKind.Sky, "Sky", ["sky"], PaaFormat.Dxt5, new(6, 1, 4, 3), MipmapFilter.Data),
    ];

    public static TextureType Get(TextureKind kind) => All.First(t => t.Kind == kind);

    /// <summary>Finds the type from the end of a file name, such as "_nohq" in "axe_nohq.paa".</summary>
    public static TextureType? FromFileName(string? name)
    {
        string stem = Path.GetFileNameWithoutExtension(name ?? "");
        int underscore = stem.LastIndexOf('_');
        return underscore < 0
            ? null
            : All.FirstOrDefault(t => t.Suffixes.Contains(stem[(underscore + 1)..], StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Works out the type of an opened file from its contents. The swizzle narrows it down. Where several types share
    /// a swizzle, the smaller mipmaps show which filter made them.
    /// </summary>
    public static TextureType Detect(PaaFile file)
    {
        List<TextureType> candidates = All
            .Where(t => t.Swizzle == file.Swizzle && (t.Format == null || t.Format == file.Format))
            .ToList();
        if (candidates.Count == 0)
        {
            // An unknown swizzle. Saving the picture as plain data at least keeps how it looks.
            return Get(TextureKind.Data);
        }

        if (candidates.Count == 1 || file.Mipmaps.Count < 2)
        {
            return candidates[0];
        }

        // Start low enough to be quick, but leave some detail to compare.
        int start = 0;
        while (start + 2 < file.Mipmaps.Count && Math.Min(file.Mipmaps[start].Width, file.Mipmaps[start].Height) > 256)
        {
            start++;
        }

        // All of them down to the smallest: a filter that does not fit drifts further away with every step.
        int depth = file.Mipmaps.Skip(start + 1).TakeWhile(m => m.Width >= Cell && m.Height >= Cell).Count();
        Image32 top = file.DecodePicture(start);
        Image32[] actual = Enumerable.Range(start + 1, depth).Select(i => file.DecodePicture(i)).ToArray();

        TextureType best = candidates[0];
        double bestError = double.MaxValue;
        foreach (TextureType candidate in candidates)
        {
            List<Image32> expected = MipmapChain.Create(top, candidate.Filter, 1, depth).Mipmaps;
            double error = 0.05;
            for (int i = 0; i < depth && i < expected.Count; i++)
            {
                error += Difference(expected[i], actual[i]);
            }

            // Earlier types are more common, so another one has to be clearly better.
            if (error < bestError * 0.9)
            {
                best = candidate;
                bestError = error;
            }
        }

        return best;
    }

    private static double Difference(Image32 a, Image32 b)
    {
        // Averages first: DXT noise mostly cancels out, while a different filter shifts whole areas.
        double total = 0;
        int cells = 0;
        for (int y = 0; y + Cell <= a.Height; y += Cell)
        {
            for (int x = 0; x + Cell <= a.Width; x += Cell)
            {
                for (int channel = 0; channel < 3; channel++)
                {
                    int sum = 0;
                    for (int i = 0; i < Cell * Cell; i++)
                    {
                        int at = ((y + i / Cell) * a.Width + x + i % Cell) * 4;
                        if (a.Pixels[at + 3] != 0 && b.Pixels[at + 3] != 0)
                        {
                            sum += a.Pixels[at + channel] - b.Pixels[at + channel];
                        }
                    }

                    total += Math.Abs(sum) / (double)(Cell * Cell);
                }

                cells++;
            }
        }

        return cells == 0 ? 0 : total / cells;
    }
}
