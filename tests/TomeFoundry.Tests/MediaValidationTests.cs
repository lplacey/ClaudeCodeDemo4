using TomeFoundry.Application.Media;

namespace TomeFoundry.Tests;

public sealed class MediaValidationTests
{
    public static TheoryData<byte[], string?> Signatures => new()
    {
        { [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0], "image/png" },
        { [0xFF, 0xD8, 0xFF, 0xE0, 0, 0], "image/jpeg" },
        { "GIF89a..."u8.ToArray(), "image/gif" },
        { "RIFF\0\0\0\0WEBPVP8 "u8.ToArray(), "image/webp" },
        { "<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray(), null },
        { "%PDF-1.7"u8.ToArray(), null },
        { "MZ\x90\0"u8.ToArray(), null },
        { [], null },
    };

    [Theory]
    [MemberData(nameof(Signatures))]
    public void DetectsAllowedImageTypesBySignature(byte[] data, string? expected) =>
        Assert.Equal(expected, MediaService.DetectImageType(data)?.ContentType);

    [Theory]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, "photo.png", "image/png", ".png")]
    [InlineData(new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D, 0x31 }, "paper.bin", "application/pdf", ".pdf")]
    [InlineData(new byte[] { 0x3C, 0x73, 0x76, 0x67 }, "drawing.SVG", "application/octet-stream", ".svg")]
    [InlineData(new byte[] { 0x4D, 0x5A }, "tool.exe", "application/octet-stream", ".exe")]
    [InlineData(new byte[] { 0x41 }, "notes.weird-extension-name", "application/octet-stream", ".bin")]
    public void ResearchFilesAreTypedBySignatureAndOtherFilesAreNeverInline(byte[] data, string fileName, string contentType, string extension)
    {
        var detected = MediaService.DetectFileType(data, fileName);
        Assert.Equal((contentType, extension), detected);
        Assert.Equal(contentType != MediaService.OctetStream, MediaService.IsInlineType(detected.ContentType));
    }
}
