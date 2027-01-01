using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace LinkDeck.Core.Protocol;

internal static class VerifiedPayload
{
    internal static void Validate(long size, string checksum)
    {
        if (size < 0 || checksum is not { Length: 64 } || !System.Linq.Enumerable.All(checksum, Uri.IsHexDigit))
            throw new InvalidDataException("Invalid payload size or missing SHA-256");
    }

    internal static async Task CopyAsync(Stream input, Stream output, long size, string checksum,
        Func<bool> allowed, Action<long> progress, CancellationToken token, long skip = 0)
    {
        Validate(size, checksum);
        if (skip < 0 || skip > size) throw new InvalidDataException("Invalid resume offset");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[32768];
        long total = 0;
        while (true)
        {
            if (!allowed()) throw new UnauthorizedAccessException("Transfer access ended");
            var length = total < skip ? (int)Math.Min(skip - total, buffer.Length) : buffer.Length;
            int count = await input.ReadAsync(buffer.AsMemory(0, length), token).ConfigureAwait(false);
            if (count == 0) break;
            if (count > size - total) throw new InvalidDataException("Payload exceeds declared size");
            if (!allowed()) throw new UnauthorizedAccessException("Transfer access ended");
            hash.AppendData(buffer, 0, count);
            if (total >= skip) await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            else if (total + count == skip) await output.WriteAsync(hash.GetCurrentHash(), token).ConfigureAwait(false);
            total += count;
            progress(total);
        }
        token.ThrowIfCancellationRequested();
        if (total != size) throw new InvalidDataException("Incomplete payload");
        if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(checksum, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Checksum verification failed");
        if (!allowed()) throw new UnauthorizedAccessException("Transfer access ended");
    }

    internal static async Task<string> ReceiveAsync(Stream input, string destination, long size, string checksum,
        Func<bool> allowed, Action<long> progress, CancellationToken token)
    {
        Validate(size, checksum);
        var directory = Path.GetDirectoryName(destination)!;
        var part = Path.Combine(directory, $"linkdeck-{Guid.NewGuid():N}.part");
        var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 32768, true);
        try
        {
            await using (output)
                await CopyAsync(input, output, size, checksum, allowed, progress, token).ConfigureAwait(false);
            for (int i = 0; ; i++)
            {
                token.ThrowIfCancellationRequested();
                if (!allowed()) throw new UnauthorizedAccessException("Transfer access ended");
                string target = i == 0 ? destination : Path.Combine(directory,
                    $"{Path.GetFileNameWithoutExtension(destination)} ({i}){Path.GetExtension(destination)}");
                try
                {
                    File.Move(part, target);
                    return target;
                }
                catch (IOException) when (i < 999 && File.Exists(target)) { }
            }
        }
        catch
        {
            try { File.Delete(part); } catch (IOException) { }
            throw;
        }
    }
}
