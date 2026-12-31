using System.Collections.Concurrent;
using System.Diagnostics;
using OpenPAA.Paa;
using Xunit;
using Xunit.Abstractions;

namespace OpenPAA.Tests;

/// <summary>Tests with things that cannot be in this repository: the game's textures and Bohemia's converter.</summary>
public class LocalTests(ITestOutputHelper output)
{
    /// <summary>Opens real textures, saves them unedited, opens the result and compares. Only reads from the folder.</summary>
    [Needs("OPENPAA_TEXTURES")]
    public void RealTexturesSurviveSaving()
    {
        string[] all = Directory.EnumerateFiles(Environment.GetEnvironmentVariable("OPENPAA_TEXTURES")!, "*.pa?", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".paa", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".pac", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        int count = int.TryParse(Environment.GetEnvironmentVariable("OPENPAA_TEXTURE_COUNT"), out int set) ? set : 300;
        string[] files = all.Length <= count ? all : Enumerable.Range(0, count).Select(i => all[(long)i * all.Length / count]).ToArray();
        Assert.NotEmpty(files);

        ConcurrentBag<string> problems = [];
        int identical = 0;
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 6 }, path =>
        {
            try
            {
                PaaFile before = PaaFile.Read(File.ReadAllBytes(path), path.EndsWith(".pac", StringComparison.OrdinalIgnoreCase));
                Image32 opened = before.DecodePicture();
                TextureType type = TextureType.Detect(before);
                bool canKeep = before.Format is PaaFormat.Dxt1 or PaaFormat.Dxt5 or PaaFormat.Argb4444 or PaaFormat.Argb1555 or PaaFormat.Ai88;
                PaaFile after = PaaFile.Read(PaaEncoder.Encode(opened, type, canKeep ? before.Format : null));

                int largest = Compare.Largest(opened, after.DecodePicture());
                if (largest == 0)
                {
                    Interlocked.Increment(ref identical);
                }

                List<string> wrong = [];
                if (canKeep && largest > 3)
                {
                    wrong.Add($"pixels differ by up to {largest}");
                }

                if (canKeep && after.Format != before.Format)
                {
                    wrong.Add($"{before.Format} became {after.Format}");
                }

                if (after.Swizzle != before.Swizzle)
                {
                    wrong.Add("the swizzle changed");
                }

                if (after.Mipmaps.Count < before.Mipmaps.Count)
                {
                    wrong.Add($"{before.Mipmaps.Count} mipmaps became {after.Mipmaps.Count}");
                }

                if (before.Alpha != PaaAlpha.None && after.Alpha == PaaAlpha.None && Array.Exists(Alphas(opened), a => a < 128))
                {
                    wrong.Add("the transparency flag was lost");
                }

                if (wrong.Count > 0)
                {
                    problems.Add($"{path}: {string.Join(", ", wrong)}");
                }
            }
            catch (Exception e)
            {
                problems.Add($"{path}: {e.GetType().Name}: {e.Message}");
            }
        });

        output.WriteLine($"{files.Length} of {all.Length} textures, {identical} with identical pixels.");
        Assert.True(problems.IsEmpty, string.Join(Environment.NewLine, problems.Order().Take(40)));
    }

    /// <summary>
    /// The converter from DayZ Tools makes a file of every kind, and this plugin has to read, recognise and save them the
    /// same way. They go to a temporary folder: the license of DayZ Tools doesn't let them be in this repository.
    /// </summary>
    [Needs("OPENPAA_IMAGETOPAA")]
    public void MatchesBohemiasConverter()
    {
        string folder = Directory.CreateTempSubdirectory("OpenPAA").FullName;
        try
        {
            ConcurrentBag<string> problems = [];
            string[] names = Fixture.Names("*.paa").Where(n => !n.StartsWith("legacy")).ToArray();
            Assert.NotEmpty(names);
            Parallel.ForEach(names, new ParallelOptions { MaxDegreeOfParallelism = 6 }, name =>
            {
                try
                {
                    File.WriteAllBytes(Path.Combine(folder, name + ".png"), Fixture.Bytes(name.Split('_')[0] + ".png"));
                    Convert(folder, name + ".png", name + ".paa");
                    Convert(folder, name + ".paa", name + "-back.png");
                    PaaFile file = PaaFile.Read(File.ReadAllBytes(Path.Combine(folder, name + ".paa")));
                    TextureType? type = TextureType.FromFileName(name);
                    bool alpha = type?.Kind is not (TextureKind.Detail or TextureKind.AmbientShadowHq or TextureKind.NormalVhq);
                    int largest = Compare.Largest(Fixture.ReadPng(Path.Combine(folder, name + "-back.png")), file.DecodePicture(), alpha);
                    Assert.True(largest <= 1, $"It opens with differences of up to {largest}.");
                    if (type != null)
                    {
                        Assert.Equal(type.Kind, TextureType.Detect(file).Kind);
                    }

                    // For this one the converter sets the flag for transparency, although the file has none. This plugin does not.
                    if (name != "alpha_adshq")
                    {
                        SavingTests.SavesLike(file, name, type ?? TextureType.Get(TextureKind.Data));
                    }
                }
                catch (Exception e)
                {
                    problems.Add($"{name}: {e.Message}");
                }
            });
            Assert.True(problems.IsEmpty, string.Join(Environment.NewLine, problems.Order()));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Lets the converter from DayZ Tools read files that this encoder wrote.</summary>
    [Needs("OPENPAA_IMAGETOPAA")]
    public void BohemiasConverterReadsSavedFiles()
    {
        string folder = Directory.CreateTempSubdirectory("OpenPAA").FullName;
        try
        {
            ConcurrentBag<string> problems = [];
            var jobs =
                from type in TextureType.All
                from source in new[] { "color.png", "alpha.png", "normal.png" }
                from format in type.Format != null ? [null] : new PaaFormat?[] { null, PaaFormat.Dxt1, PaaFormat.Dxt5, PaaFormat.Argb4444, PaaFormat.Argb1555, PaaFormat.Ai88 }
                select (type, source, format);
            Parallel.ForEach(jobs, new ParallelOptions { MaxDegreeOfParallelism = 6 }, job =>
            {
                string name = $"{job.type.Kind}-{job.format}-{job.source}";
                byte[] saved = PaaEncoder.Encode(Fixture.Png(job.source), job.type, job.format);
                File.WriteAllBytes(Path.Combine(folder, name + ".paa"), saved);
                Convert(folder, name + ".paa", name);
                string result = Path.Combine(folder, name);
                if (!File.Exists(result))
                {
                    problems.Add($"{name}: the converter wrote nothing");
                    return;
                }

                // For these the converter shows the stored alpha, which repeats another channel. This plugin does not.
                bool alpha = job.type.Kind is not (TextureKind.Detail or TextureKind.AmbientShadowHq or TextureKind.NormalVhq);
                int largest = Compare.Largest(Fixture.ReadPng(result), PaaFile.Read(saved).DecodePicture(), alpha);
                if (largest > 1)
                {
                    problems.Add($"{name}: differs by up to {largest}");
                }
            });
            Assert.True(problems.IsEmpty, string.Join(Environment.NewLine, problems.Order()));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void Convert(string folder, string from, string to)
    {
        ProcessStartInfo start = new(Environment.GetEnvironmentVariable("OPENPAA_IMAGETOPAA")!, [from, to])
        {
            WorkingDirectory = folder, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using Process process = Process.Start(start)!;
        process.StandardInput.Close();
        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        if (!process.WaitForExit(20_000))
        {
            process.Kill();
        }
    }

    private static byte[] Alphas(Image32 image) => Enumerable.Range(0, image.Width * image.Height).Select(i => image.Pixels[i * 4 + 3]).ToArray();
}
