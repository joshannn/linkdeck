using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using LinkDeck.Core.Plugins;
using LinkDeck.Core.Protocol;
using Xunit;

namespace LinkDeck.Tests.Protocol;

public sealed class VerifiedPayloadTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("LinkDeck-Verify-");
    private readonly byte[] _data = new byte[33000];
    private string PathA => Path.Combine(_root.FullName, "sample.txt");
    private string Hash => Convert.ToHexString(SHA256.HashData(_data));
    private Task<string> Receive(long size, string hash, Func<bool>? allowed = null, Action<long>? progress = null,
        CancellationToken token = default) => VerifiedPayload.ReceiveAsync(new MemoryStream(_data), PathA,
            size, hash, allowed ?? (() => true), progress ?? (_ => { }), token);

    [Fact]
    public async Task SameNameDoesNotReplaceExistingFile()
    {
        File.WriteAllText(PathA, "previous");
        var result = await Receive(_data.Length, Hash.ToLowerInvariant());
        Assert.Equal("previous", File.ReadAllText(PathA));
        Assert.Equal(_data, File.ReadAllBytes(result));
        Assert.Empty(_root.GetFiles("*.part"));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(32999)]
    [InlineData(33001)]
    public async Task InvalidLengthLeavesNoPartialFile(int expected)
    {
        File.WriteAllText(PathA, "previous");
        long last = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => Receive(expected, Hash, progress: n => last = n));
        Assert.InRange(last, 0, Math.Max(0, expected));
        Assert.Equal("previous", File.ReadAllText(PathA));
        Assert.Single(_root.GetFiles());
    }

    [Fact]
    public async Task MissingChangedOrMalformedChecksumIsRejected()
    {
        foreach (var hash in new[] { "", new string('z', 64), new string('0', 64) })
            await Assert.ThrowsAsync<InvalidDataException>(() => Receive(_data.Length, hash));
        Assert.Empty(_root.GetFiles());
    }

    [Fact]
    public async Task CancellationAndRevocationBlockCommit()
    {
        bool active = true;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Receive(_data.Length, Hash, () => active, n => active = n < _data.Length));
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Receive(_data.Length, Hash, progress: _ => stop.Cancel(), token: stop.Token));
        Assert.Empty(_root.GetFiles());
    }

    [Fact]
    public void ResolveOnlyExistingPathsInsideSelectedRoot()
    {
        File.WriteAllText(PathA, "local");
        bool Resolve(string path) => FilePlugin.TryResolveSharedPath([_root.FullName], path, out _, out _);
        Assert.True(Resolve("/0/sample.txt"));
        foreach (var path in new[] { "/1/sample.txt", "/0/../sample.txt", "/0/sample.txt:stream",
            "/0/missing", "/0/./sample.txt", "/0/sample.txt." })
            Assert.False(Resolve(path));
    }

    public void Dispose() => _root.Delete(true);
}
