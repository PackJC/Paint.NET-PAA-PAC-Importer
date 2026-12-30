using OpenPAA.Paa;
using PaintDotNet;
using PaintDotNet.FileTypes;
using PaintDotNet.IndirectUI;
using PaintDotNet.PropertySystem;

namespace OpenPAA.Plugin;

/// <summary>Opens and saves .paa.</summary>
public sealed class PaaFileType : PropertyBasedFileType
{
    private enum PropertyNames
    {
        Kind,
        Format,
    }

    /// <summary>The formats to choose from in the dialog. The names appear in saved settings, so do not rename them.</summary>
    private enum FormatChoice
    {
        Automatic,
        Dxt1,
        Dxt5,
        Argb4444,
        Argb1555,
        Ai88,
    }

    private const string KindKey = "OpenPAA.Kind";
    private const string FormatKey = "OpenPAA.Format";

    public PaaFileType(IFileTypeHost host)
        : base(host, "Arma/DayZ PAA", FileTypeOptions.Create() with
        {
            LoadExtensions = [".paa"],
            SaveExtensions = [".paa"],
            IsSavingConfigurable = true,
        })
    {
    }

    protected override PropertyBasedFileTypeLoader OnCreatePropertyBasedLoader() => new Loader(this);

    protected override PropertyBasedFileTypeSaver OnCreatePropertyBasedSaver() => new Saver(this);

    private sealed class Loader(PaaFileType fileType) : PropertyBasedFileTypeLoader(fileType)
    {
        protected override IFileTypeDocument OnLoad(IPropertyBasedFileTypeLoadContext context)
        {
            PaaFile file = PaaDocument.ReadFile(context.Input, isPac: false);
            IFileTypeDocument document = PaaDocument.Create(context.Factory, file.DecodePicture());

            // Paint.NET hands these back when the document is saved, so that the dialog starts with matching options.
            // It does not tell file types the file name, so the contents have to show what kind of texture this is.
            context.MetadataForSaveOptions.SetItem(KindKey, TextureType.Detect(file).Kind);
            context.MetadataForSaveOptions.SetItem(FormatKey, ChooseFormat(file));
            return document;
        }

        private static FormatChoice ChooseFormat(PaaFile file) => file.Format switch
        {
            // An opaque DXT1 texture may become DXT5 if transparency is painted into it.
            PaaFormat.Dxt1 => file.Alpha == PaaAlpha.None ? FormatChoice.Automatic : FormatChoice.Dxt1,
            PaaFormat.Dxt5 => FormatChoice.Dxt5,
            PaaFormat.Argb4444 => FormatChoice.Argb4444,
            PaaFormat.Argb1555 => FormatChoice.Argb1555,
            PaaFormat.Ai88 => FormatChoice.Ai88,
            _ => FormatChoice.Automatic,
        };
    }

    private sealed class Saver(PaaFileType fileType) : PropertyBasedFileTypeSaver(fileType)
    {
        protected override PropertyCollection OnCreateDefaultSaveProperties()
        {
            object[] fixedFormat = TextureType.All.Where(t => t.Format != null).Select(t => (object)t.Kind).ToArray();
            return new PropertyCollection(
                [
                    StaticListChoiceProperty.CreateForEnum(PropertyNames.Kind, TextureKind.Color),
                    StaticListChoiceProperty.CreateForEnum(PropertyNames.Format, FormatChoice.Automatic),
                ],
                [
                    new ReadOnlyBoundToValueRule<object, StaticListChoiceProperty>(
                        PropertyNames.Format, PropertyNames.Kind, fixedFormat, inverse: false),
                ]);
        }

        protected override PropertyCollection OnCreateSavePropertiesForDocument(ICreateSavePropertiesForDocumentContext context)
        {
            PropertyCollection properties = context.ProposedProperties;
            if (context.MetadataFromLoad is { } metadata
                && metadata.TryGetValue(KindKey, out TextureKind kind)
                && metadata.TryGetValue(FormatKey, out FormatChoice format))
            {
                // The format first, as some kinds make it read-only.
                Property kindProperty = properties[PropertyNames.Kind]!;
                kindProperty.Value = TextureKind.Color;
                properties[PropertyNames.Format]!.Value = format;
                kindProperty.Value = kind;
            }

            return properties;
        }

        protected override ControlInfo OnCreateSaveOptionsUI(PropertyCollection properties)
        {
            ControlInfo controls = CreateDefaultSaveOptionsUI(properties);

            PropertyControlInfo kind = controls.FindControlForPropertyName(PropertyNames.Kind)!;
            kind.ControlProperties[ControlInfoPropertyNames.DisplayName]!.Value = "Texture type";
            kind.ControlProperties[ControlInfoPropertyNames.Description]!.Value =
                "Match this to the end of the file name. It decides how the channels are stored and how the smaller sizes are made.";
            foreach (TextureType type in TextureType.All)
            {
                kind.SetValueDisplayName(type.Kind, $"{type.Name} ({string.Join(", ", type.Suffixes.Take(3).Select(s => "_" + s))})");
            }

            PropertyControlInfo format = controls.FindControlForPropertyName(PropertyNames.Format)!;
            format.ControlProperties[ControlInfoPropertyNames.DisplayName]!.Value = "Format";
            format.ControlProperties[ControlInfoPropertyNames.Description]!.Value =
                "Automatic uses DXT1 for an opaque image and DXT5 for one with transparency. Types that the game always stores one way have no choice here.";
            format.SetValueDisplayName(FormatChoice.Automatic, "Automatic");
            format.SetValueDisplayName(FormatChoice.Dxt1, "DXT1 (transparency is on or off)");
            format.SetValueDisplayName(FormatChoice.Dxt5, "DXT5 (smooth transparency)");
            format.SetValueDisplayName(FormatChoice.Argb4444, "ARGB4444 (uncompressed, 16 levels per channel)");
            format.SetValueDisplayName(FormatChoice.Argb1555, "ARGB1555 (uncompressed, transparency is on or off)");
            format.SetValueDisplayName(FormatChoice.Ai88, "AI88 (uncompressed gray with smooth transparency)");
            return controls;
        }

        protected override void OnSave(IPropertyBasedFileTypeSaveContext context)
        {
            // Before copying the pixels, as this is the most likely thing to be wrong.
            PaaEncoder.CheckSize(context.Document.Size.Width, context.Document.Size.Height);

            TextureKind kind = (TextureKind)context.Options.GetProperty(PropertyNames.Kind)!.Value!;
            PaaFormat? format = (FormatChoice)context.Options.GetProperty(PropertyNames.Format)!.Value! switch
            {
                FormatChoice.Dxt1 => PaaFormat.Dxt1,
                FormatChoice.Dxt5 => PaaFormat.Dxt5,
                FormatChoice.Argb4444 => PaaFormat.Argb4444,
                FormatChoice.Argb1555 => PaaFormat.Argb1555,
                FormatChoice.Ai88 => PaaFormat.Ai88,
                _ => null,
            };

            Image32 picture = PaaDocument.ToImage(context.Document);
            byte[] file = PaaEncoder.Encode(
                picture, TextureType.Get(kind), format, done => context.ProgressCallback?.Invoke(this, new ProgressEventArgs(done * 100)));
            context.Output.Write(file);
        }
    }
}
