using OpenPAA.Paa;
using PaintDotNet;
using PaintDotNet.FileTypes;
using PaintDotNet.Imaging;
using System.Runtime.InteropServices;

namespace OpenPAA.Plugin;

/// <summary>Moves pictures between Paint.NET documents and <see cref="Image32"/>.</summary>
internal static class PaaDocument
{
    public static PaaFile ReadFile(Stream input, bool isPac)
    {
        using MemoryStream buffer = new();
        input.CopyTo(buffer);
        return PaaFile.Read(buffer.GetBuffer().AsSpan(0, (int)buffer.Length), isPac);
    }

    public static IFileTypeDocument Create(IFileTypeDocumentFactory factory, Image32 image)
    {
        IFileTypeDocument<ColorBgra32> document = factory.CreateDocumentBgra32(image.Width, image.Height);
        IFileTypeBitmapLayer<ColorBgra32> layer = document.CreateBitmapLayer();
        using (IFileTypeBitmapSink<ColorBgra32> sink = layer.GetBitmap())
        using (IFileTypeBitmapLock<ColorBgra32> bitmapLock = sink.Lock())
        {
            RegionPtr<ColorBgra32> region = bitmapLock.AsRegionPtr();
            for (int y = 0; y < image.Height; y++)
            {
                image.Pixels.AsSpan(y * image.Width * 4, image.Width * 4).CopyTo(MemoryMarshal.AsBytes(region.Rows[y].Span));
            }
        }

        document.Layers.Add(layer);
        return document;
    }

    public static Image32 ToImage(IReadOnlyFileTypeDocument document)
    {
        Image32 image = new(document.Size.Width, document.Size.Height);
        using IFileTypeCompositeBitmap<ColorBgra32> bitmap = document.GetCompositeBitmapBgra32();
        using IFileTypeBitmapLock<ColorBgra32> bitmapLock = bitmap.Lock();
        RegionPtr<ColorBgra32> region = bitmapLock.AsRegionPtr();
        for (int y = 0; y < image.Height; y++)
        {
            MemoryMarshal.AsBytes(region.Rows[y].Span).CopyTo(image.Pixels.AsSpan(y * image.Width * 4, image.Width * 4));
        }

        return image;
    }
}
