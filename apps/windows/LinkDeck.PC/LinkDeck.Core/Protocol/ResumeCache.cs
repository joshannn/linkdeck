using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LinkDeck.Core.Protocol;

internal sealed class ResumeCache(string root, TimeProvider? clock = null)
{
    private readonly HashSet<string> _active = new();
    private readonly HashSet<string> _discarded = new();
    private static string Key(params string[] fields) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', fields))));

    private IEnumerable<string> Files() => !Directory.Exists(root) ? [] :
        Directory.EnumerateFiles(root, "*.part").Where(path =>
            Regex.IsMatch(Path.GetFileName(path), "^[0-9A-F]{64}-[0-9A-F]{64}[.]part$") &&
            !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint));

    internal void Prune(IEnumerable<string>? trusted = null)
    {
        lock (_active)
        {
            var owners = trusted?.Select(id => Key(id)).ToHashSet();
            var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
            foreach (var file in Files())
            {
                var age = now - File.GetLastWriteTimeUtc(file);
                if (owners != null && !owners.Contains(Path.GetFileName(file)[..64]))
                {
                    if (_active.Contains(file)) _discarded.Add(file);
                    else File.Delete(file);
                }
                else if (!_active.Contains(file) && (age < TimeSpan.Zero || age >= TimeSpan.FromDays(1)))
                    File.Delete(file);
            }
        }
    }

    private string? Reserve(string id, string pin, string name, long size, string checksum)
    {
        if (size is < 1 or > 536870912) return null;
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(pin);
        lock (_active)
        {
            if (Directory.CreateDirectory(root).Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
            Prune();
            var part = Path.Combine(root, Key(id) + "-" + Key(pin.ToLowerInvariant(), name,
                size.ToString(System.Globalization.CultureInfo.InvariantCulture), checksum.ToLowerInvariant()) + ".part");
            if (_active.Contains(part)) throw new IOException("Already receiving this file");
            var others = Files().Union(_active).Where(path => path != part).ToList();
            if (others.Count >= 4)
            {
                var oldest = others.Except(_active).MinBy(File.GetLastWriteTimeUtc);
                if (oldest == null) return null;
                File.Delete(oldest);
            }
            if (File.Exists(part))
            {
                if (File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Invalid checkpoint");
                if (new FileInfo(part).Length >= size) File.Delete(part);
            }
            _active.Add(part);
            return part;
        }
    }

    internal async Task<string> ReceiveAsync(Stream input, Stream reply, string destination, string id, string pin,
        string name, long size, string checksum, Func<bool> allowed, Action<long> progress, CancellationToken token)
    {
        VerifiedPayload.Validate(size, checksum);
        if (!allowed()) throw new UnauthorizedAccessException();
        string? part = Reserve(id, pin, name, size, checksum);
        bool keep = false;
        try
        {
            long offset = part != null && File.Exists(part) ? new FileInfo(part).Length : 0L;
            var request = new byte[8];
            BinaryPrimitives.WriteInt64BigEndian(request, offset);
            await reply.WriteAsync(request, token).ConfigureAwait(false);
            await reply.FlushAsync(token).ConfigureAwait(false);
            if (part == null)
                return await VerifiedPayload.ReceiveAsync(input, destination, size, checksum, allowed, progress, token).ConfigureAwait(false);
            keep = true;
            if (offset > 0)
            {
                var remote = new byte[32];
                await input.ReadExactlyAsync(remote, token).ConfigureAwait(false);
                await using var previous = File.OpenRead(part);
                var local = await SHA256.HashDataAsync(previous, token).ConfigureAwait(false);
                if (!remote.SequenceEqual(local))
                {
                    keep = false;
                    throw new InvalidDataException("Resume data changed. Send again to restart.");
                }
                progress(offset);
            }
            long total = offset;
            await using (var output = new FileStream(part, FileMode.Append, FileAccess.Write, FileShare.None, 32768, true))
            {
                var buffer = new byte[32768];
                while (true)
                {
                    if (!allowed()) throw new UnauthorizedAccessException();
                    int count = await input.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
                    if (count == 0) break;
                    if (count > size - total)
                    {
                        keep = false;
                        throw new InvalidDataException("Payload exceeds declared size");
                    }
                    if (!allowed()) throw new UnauthorizedAccessException();
                    await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                    progress(total += count);
                }
            }
            if (total != size) throw new EndOfStreamException("Interrupted. Send the same file to resume.");
            keep = false;
            await using var source = File.OpenRead(part);
            return await VerifiedPayload.ReceiveAsync(source, destination, size, checksum, allowed, _ => { }, token).ConfigureAwait(false);
        }
        finally
        {
            if (part != null) lock (_active)
            {
                _active.Remove(part);
                if (_discarded.Remove(part) || !keep || token.IsCancellationRequested ||
                    (File.Exists(part) && (new FileInfo(part).Length == 0 || new FileInfo(part).Length >= size)))
                    File.Delete(part);
            }
        }
    }
}
