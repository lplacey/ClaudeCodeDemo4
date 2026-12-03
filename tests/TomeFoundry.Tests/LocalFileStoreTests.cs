using System.Text;
using Microsoft.Extensions.Options;
using TomeFoundry.Application;
using TomeFoundry.Infrastructure.Files;

namespace TomeFoundry.Tests;

public sealed class LocalFileStoreTests : IDisposable
{
    private readonly TempFolder temp = new();
    private readonly LocalFileStore store;

    public LocalFileStoreTests() =>
        store = new LocalFileStore(Options.Create(new StorageOptions { MediaRoot = temp.Path }));

    public void Dispose() => temp.Dispose();

    [Fact]
    public async Task SaveReadDelete_RoundTrips()
    {
        var path = await store.SaveAsync(new MemoryStream(Encoding.UTF8.GetBytes("hello")), ".png");

        Assert.Matches(@"^\d{4}/[0-9a-f]{32}\.png$", path);
        Assert.True(File.Exists(Path.Combine(temp.Path, path)));

        await using (var read = await store.OpenReadAsync(path))
        {
            Assert.NotNull(read);
            using var reader = new StreamReader(read!);
            Assert.Equal("hello", await reader.ReadToEndAsync());
        }

        await store.DeleteAsync(path);
        Assert.Null(await store.OpenReadAsync(path));
    }

    [Theory]
    [InlineData("../outside.png")]
    [InlineData("2026/../../outside.png")]
    [InlineData("..\\outside.png")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("/etc/passwd")]
    [InlineData("\\\\server\\share\\file.png")]
    [InlineData("")]
    public async Task RejectsPathsOutsideTheRoot(string path)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => store.OpenReadAsync(path));
        await Assert.ThrowsAsync<ArgumentException>(() => store.DeleteAsync(path));
    }

    [Theory]
    [InlineData("png")]
    [InlineData("../x")]
    [InlineData(".p/g")]
    [InlineData(".")]
    public async Task RejectsInvalidExtensions(string extension) =>
        await Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync(new MemoryStream([1]), extension));
}
