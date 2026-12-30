using PaintDotNet.FileTypes;

namespace OpenPAA.Plugin;

/// <summary>Opens .pac. DayZ only still has a few of these, and new textures should be .paa, so there is no saving.</summary>
public sealed class PacFileType : FileType
{
    public PacFileType(IFileTypeHost host)
        : base(host, "Arma/DayZ PAC", FileTypeOptions.Create() with { LoadExtensions = [".pac"] })
    {
    }

    protected override IFileTypeLoader OnCreateLoader() => new Loader(this);

    private sealed class Loader(PacFileType fileType) : FileTypeLoader(fileType)
    {
        protected override IFileTypeDocument OnLoad(IFileTypeLoadContext context)
            => PaaDocument.Create(context.Factory, PaaDocument.ReadFile(context.Input, isPac: true).DecodePicture());
    }
}
