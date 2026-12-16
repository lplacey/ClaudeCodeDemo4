using System.Text;
using RtfPipe;
using TomeFoundry.Application.Formats;

namespace TomeFoundry.Infrastructure.Formats;

/// <summary>Reading text and RTF from imported files.</summary>
internal static class TextFiles
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    static TextFiles()
    {
        // RTF files and older text files use Windows code pages, which .NET Core only provides through this provider.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>Reads text as UTF-8 (with or without a byte-order mark), UTF-16 with a BOM, or else Windows-1252.</summary>
    public static async Task<string> ReadTextAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken);
        return Decode(buffer.ToArray());
    }

    public static string Decode(byte[] bytes)
    {
        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(1252).GetString(bytes);
        }
    }

    /// <summary>Converts RTF (as written by Scrivener, Word or WordPad) to editor blocks.</summary>
    public static List<PmNode> RtfToBlocks(string rtf)
    {
        if (string.IsNullOrWhiteSpace(rtf))
        {
            return [];
        }

        // Embedded pictures would become large data: URIs that the converter drops anyway.
        var html = Rtf.ToHtml(rtf, new RtfHtmlSettings { ImageUriGetter = _ => "" });
        return HtmlBlocks.Convert(html);
    }

    /// <summary>RTF is 7-bit text with escapes; Latin-1 keeps every byte as-is for the parser.</summary>
    public static string ReadRtf(byte[] bytes) => Encoding.Latin1.GetString(bytes);
}
