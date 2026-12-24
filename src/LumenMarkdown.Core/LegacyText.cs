using System.Text;

namespace LumenMarkdown.Core;

/// <summary>Older Windows files store accents as single Windows-1252 bytes, which are not valid UTF-8.</summary>
internal static class LegacyText
{
    /// <summary>Converting needs the whole file in memory, so larger files keep showing "�" for such characters.</summary>
    public const long MaxBytes = 256L * 1024 * 1024;

    public static Encoding Windows1252 { get; } = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    /// <summary>A UTF-8 file with a few damaged bytes stays UTF-8: its accents outnumber the damage.</summary>
    public static bool IsWindows1252(ReadOnlySpan<byte> bytes)
    {
        int valid = 0, invalid = 0;
        while (bytes.IndexOfAnyExceptInRange((byte)0, (byte)0x7F) is >= 0 and var next)
        {
            bytes = bytes[next..];
            if (Rune.DecodeFromUtf8(bytes, out _, out var length) == System.Buffers.OperationStatus.Done) valid++;
            else invalid++;
            bytes = bytes[length..];
        }
        return invalid > valid;
    }

    public static async Task<byte[]> ReadAllBytesAsync(Stream stream, CancellationToken cancellationToken)
    {
        stream.Position = 0;
        var bytes = new byte[stream.Length];
        var read = await stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
        return read == bytes.Length ? bytes : bytes[..read];
    }
}
