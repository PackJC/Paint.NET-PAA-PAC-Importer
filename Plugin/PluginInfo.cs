using OpenPAA.Plugin;
using PaintDotNet;

[assembly: PluginSupportInfo<PluginInfo>]

namespace OpenPAA.Plugin;

/// <summary>What Paint.NET shows about this plugin when something goes wrong.</summary>
public sealed class PluginInfo : IPluginSupportInfo
{
    public string DisplayName => "PAA/PAC file type";

    public string Author => "PackJC";

    public string Copyright => "Copyright © PackJC. Licensed under the GPL, version 3.";

    public Version Version => typeof(PluginInfo).Assembly.GetName().Version!;

    public Uri WebsiteUri { get; } = new("https://github.com/PackJC/Paint.NET-PAA-PAC-Importer");
}
