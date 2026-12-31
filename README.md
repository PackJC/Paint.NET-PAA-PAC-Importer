# PAA and PAC file type for Paint.NET

Opens and saves DayZ and Arma textures (`.paa`) in Paint.NET, so you can edit a texture without converting it first. Old palette textures (`.pac`) can be opened. [Not affiliated with Bohemia Interactive.](#not-affiliated-with-bohemia-interactive)

## Requirements

**Paint.NET 5.2 or newer.** That version changed how file type plugins work, so this plugin does not load in 5.0 or 5.1.

## Installing

1. Close Paint.NET.
2. Download `OpenPAA.dll` from the [latest release](https://github.com/PackJC/Paint.NET-PAA-PAC-Importer/releases/latest) and copy it into the `FileTypes` folder. If an older `OpenPAA.dll` is there, replace it.
   - Normal install: `C:\Program Files\paint.net\FileTypes`
   - Microsoft Store version: `Documents\paint.net App Files\FileTypes`. Create the folder if it is not there.
3. Start Paint.NET. `.paa` and `.pac` now appear in the Open dialog, and `.paa` in the Save As dialog.

If they do not appear, look under **Settings > Plugin Errors** in Paint.NET.

## Saving a texture

Choose **File > Save** or **Save As** and pick `Arma/DayZ PAA`. There are two options:

- **Texture type** should match the end of the file name. It decides how the channels are stored and how the mipmaps are made.
- **Format** is normally fine on *Automatic*: DXT1 for an opaque image, DXT5 for one with transparency. Types that the game always stores one way have no choice here.

For a `.paa` that you opened, both options start out matching the file. Paint.NET does not tell plugins the file name, so the plugin works out the type from the contents. It is worth a look, because color textures and masks can be hard to tell apart. For any other image, Paint.NET starts with the options you used last.

| Texture type | File names | Stored as |
| --- | --- | --- |
| Color | `_co` `_ca` `_cat` `_can` | your choice |
| Mask, macro or other data | `_mask` `_mc` `_lco` `_lca` `_mco` `_pr` | your choice |
| Normal map | `_nohq` `_nshq` `_nofhq` | DXT5, red in alpha |
| Normal map, low quality | `_no` | DXT1 |
| Normal map, channels as drawn | `_ns` `_non` `_nof` `_noex` | your choice |
| Normal map with height in alpha | `_nopx` | DXT5 |
| Normal map without blue | `_novhq` | DXT5 |
| Specular or ambient, without red | `_smdi` `_ads` | DXT1 |
| Specular, all colors | `_sm` `_dtsmdi` | DXT1 |
| Ambient shadow | `_as` | DXT1, green only |
| Ambient shadow, high quality | `_adshq` | DXT5, green and blue only |
| Detail | `_dt` `_detail` | DXT1, one gray value |
| Color detail | `_cdt` | DXT1 |
| Sky | `_sky` | DXT5 |

You always see and edit the normal channels. The plugin moves them to where the game wants them when it saves. A channel that a type does not store is white when you open the file.

Every file gets a full set of mipmaps, LZO compression for the large ones, and the same header tags that the converter in DayZ Tools writes.

## Formats

| | Open | Save |
| --- | --- | --- |
| DXT1, DXT5 | yes | yes |
| ARGB4444, ARGB1555, AI88 | yes | yes |
| DXT2, DXT3, DXT4, ARGB8888, 256 colors | yes | saved as DXT1 or DXT5 |
| `.pac` | yes | no, save as `.paa` |

## Limits

- **Size:** width and height must each be a power of two from 4 to 4096. They can be different. If they do not fit, saving stops with a message that names the nearest size that works.
- **Quality:** DXT is lossy, so areas you edit are compressed again. Areas you did not touch normally stay exactly the same.
- **Mipmaps are always made new** from the image. Any that were edited by hand are lost.
- **`_cat`, `_can` and `_non`:** Bohemia's converter adds noise to the alpha of their mipmaps. This plugin does not, so foliage may look a little different from far away.
- **Layers** are merged in the `.paa`. Keep a `.pdn` copy if you need them.

## How it was tested

- 477 textures from DayZ and from mods were opened, saved unedited and opened again. Format, channel order and number of mipmaps stayed the same in all of them. The pixels were identical in 475, and differed by at most 3 out of 255 in the other two, both `_smdi` or `_ads`.
- The converter in DayZ Tools (`ImageToPAA`) read about 150 of the saved files and saw the same image as this plugin, within 1 out of 255.
- The plugin was loaded, and its files opened and saved, with the program files of Paint.NET 5.2.1 in a test program.
- Saving was also tried by hand in Paint.NET 5.2.1, and the result was checked in DayZ.

## Building

You need the .NET 11 SDK. The Paint.NET SDK comes from NuGet, so Paint.NET itself is not needed.

```powershell
dotnet build OpenPAA.csproj -c Release
```

The plugin is then `bin\Release\net11.0-windows\OpenPAA.dll`.

```powershell
dotnet test tests/OpenPAA.Tests
```

The test files are made by `tests/OpenPAA.Tests/Fixtures/make_fixtures.py`. None of them come from a game or from DayZ Tools.

Three tests are skipped unless you say where to find things that cannot be in this repository:

| Variable | Set it to |
| --- | --- |
| `OPENPAA_TEXTURES` | a folder with `.paa` files to open, save and compare. It is only read. |
| `OPENPAA_TEXTURE_COUNT` | how many of them to try, 300 if not set |
| `OPENPAA_IMAGETOPAA` | the full path of `ImageToPAA.exe` from DayZ Tools |

The code in `Paa` reads and writes the format and does not need Paint.NET. The code in `Plugin` connects it to Paint.NET.

## Not affiliated with Bohemia Interactive

This is a free, fan-made plugin. It is not affiliated with or authorized by Bohemia Interactive a.s. Bohemia Interactive, ARMA, DAYZ and all associated logos and designs are trademarks or registered trademarks of Bohemia Interactive a.s.

It contains nothing from their games or tools.

## License

[GPL-3.0](LICENSE)
