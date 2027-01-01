using System.Buffers.Binary;
using System.Security.Cryptography;
using LinkDeck.Core.Protocol;
using Xunit;

namespace LinkDeck.Tests.Protocol;

public sealed class ResumeCacheTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("LinkDeck-Resume-");
    private string Cache => Path.Combine(_root.FullName, "partial");
    private string Target => Path.Combine(_root.FullName, "received");
    private readonly byte[] _data = Enumerable.Range(0, 85001).Select(i => (byte)i).ToArray();
    private const int Cut = 37655;
    private string Hash => Convert.ToHexString(SHA256.HashData(_data));
    private readonly MemoryStream _reply = new();
    private long Offset => BinaryPrimitives.ReadInt64BigEndian(_reply.ToArray());

    private Task<string> Receive(byte[] wire, string id = "a", string pin = "abc", string file = "f", string? hash = null)
    {
        _reply.SetLength(0);
        return new ResumeCache(Cache).ReceiveAsync(new MemoryStream(wire), _reply, Target, id, pin, file,
            _data.Length, hash ?? Hash, () => true, _ => { }, default);
    }

    private async Task Interrupt()
    {
        await Assert.ThrowsAsync<EndOfStreamException>(() => Receive(_data[..Cut]));
        Assert.False(File.Exists(Target));
        Assert.Equal(0, Offset);
    }

    [Fact]
    public async Task RestartSendsOnlyDigestAndTail()
    {
        await Interrupt();
        using var wire = new MemoryStream();
        await VerifiedPayload.CopyAsync(new MemoryStream(_data), wire, _data.Length, Hash,
            () => true, _ => { }, default, Cut);
        Assert.Equal(SHA256.HashData(_data[..Cut]).Concat(_data[Cut..]).ToArray(), wire.ToArray());
        await Receive(wire.ToArray());
        Assert.Equal(Cut, Offset);
        Assert.Equal(_data, File.ReadAllBytes(Target));
        Assert.Empty(Directory.GetFiles(Cache));
    }

    [Fact]
    public async Task AnotherPeerCertificateNameOrSourceCannotReuseBytes()
    {
        await Interrupt();
        foreach (var (id, pin, file, hash) in new[] { ("b","abc","f",Hash), ("a","def","f",Hash),
            ("a","abc","g",Hash), ("a","abc","f",new string('0',64)) })
        {
            await Assert.ThrowsAsync<EndOfStreamException>(() => Receive([], id, pin, file, hash));
            Assert.Equal(0, Offset);
        }
    }

    [Fact]
    public async Task PrefixMismatchRequiresCleanRetry()
    {
        await Interrupt();
        await Assert.ThrowsAsync<InvalidDataException>(() => Receive(new byte[32]));
        Assert.False(File.Exists(Target));
        await Receive(_data);
        Assert.Equal(0, Offset);
    }

    [Fact]
    public async Task PruneOnForgetAndExpiry()
    {
        await Interrupt();
        new ResumeCache(Cache).Prune([]);
        Assert.Empty(Directory.GetFiles(Cache));
        await Interrupt();
        File.SetLastWriteTimeUtc(Directory.GetFiles(Cache).Single(), DateTime.UtcNow.AddDays(-2));
        new ResumeCache(Cache).Prune();
        Assert.Empty(Directory.GetFiles(Cache));
    }

    [Fact]
    public async Task InvalidOffsetWritesNothing()
    {
        using var wire = new MemoryStream();
        await Assert.ThrowsAsync<InvalidDataException>(() => VerifiedPayload.CopyAsync(new MemoryStream(_data),
            wire, _data.Length, Hash, () => true, _ => { }, default, _data.Length + 1));
        Assert.Equal(0, wire.Length);
    }

    public void Dispose() { _reply.Dispose(); _root.Delete(true); }
}
