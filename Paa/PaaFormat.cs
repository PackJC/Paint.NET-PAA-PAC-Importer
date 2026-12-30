namespace OpenPAA.Paa;

/// <summary>How the pixels of a texture are stored. Values are the two-byte marker at the start of the file.</summary>
public enum PaaFormat
{
    /// <summary>256-colour palette. Only old files have it, and they have no marker.</summary>
    Index8 = 0,
    Argb1555 = 0x1555,
    Argb4444 = 0x4444,
    Ai88 = 0x8080,
    Argb8888 = 0x8888,
    Dxt1 = 0xFF01,
    Dxt2 = 0xFF02,
    Dxt3 = 0xFF03,
    Dxt4 = 0xFF04,
    Dxt5 = 0xFF05,
}

public static class PaaFormatExtensions
{
    public static bool IsDxt(this PaaFormat format) => format is >= PaaFormat.Dxt1 and <= PaaFormat.Dxt5;

    /// <summary>The size of one mipmap once it is decompressed.</summary>
    public static int GetDataSize(this PaaFormat format, int width, int height) => format switch
    {
        PaaFormat.Dxt1 => checked(((width + 3) / 4) * ((height + 3) / 4) * 8),
        >= PaaFormat.Dxt2 and <= PaaFormat.Dxt5 => checked(((width + 3) / 4) * ((height + 3) / 4) * 16),
        PaaFormat.Argb8888 => checked(width * height * 4),
        PaaFormat.Index8 => checked(width * height),
        _ => checked(width * height * 2),
    };
}

/// <summary>Thrown when a file cannot be read, or an image cannot be stored as .paa. The message is meant for the user.</summary>
public sealed class PaaException : Exception
{
    public PaaException(string message)
        : base(message)
    {
    }

    public PaaException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
