using PaintDotNet.FileTypes;

namespace OpenPAA.Plugin;

/// <summary>Paint.NET finds this class by its interface.</summary>
public sealed class PaaFileTypeFactory : IFileTypeFactory
{
    public IFileType[] CreateFileTypes(IFileTypeHost host) => [new PaaFileType(host), new PacFileType(host)];
}
