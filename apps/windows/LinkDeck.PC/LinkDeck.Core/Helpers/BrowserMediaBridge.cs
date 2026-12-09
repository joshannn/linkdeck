using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LinkDeck.Core.Logging;

namespace LinkDeck.Core.Helpers;

public sealed record BrowserMediaSource(
    string Id,
    string ClientId,
    int TabId,
    string Name,
    string Title,
    string Artist,
    string Album,
    long PositionMs,
    long DurationMs,
    bool IsPlaying,
    DateTimeOffset LastSeen)
{
    public PlayerInfo ToPlayerInfo(bool isActive) => new(
        Id,
        Name,
        isActive,
        Title,
        Artist,
        Album,
        PositionMs,
        DurationMs,
        IsPlaying,
        AlbumArtAvailable: false);
}

/// <summary>
/// Loopback-only WebSocket bridge for the LinkDeck Chromium extension. A per-user random token
/// and a fixed extension origin keep page scripts and non-LinkDeck extensions out of this control path.
/// </summary>
public sealed class BrowserMediaBridge : IDisposable
{
    public const int Port = 17162;
    public const string ExtensionId = "kpoffifogihfonghfkmihhckabecmfhm";
    private const int MaximumMessageBytes = 128 * 1024;
    private const int MaximumTabsPerUpdate = 100;

    private readonly ConcurrentDictionary<string, BrowserMediaSource> _sources = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, BrowserClient> _clients = new(StringComparer.Ordinal);
    private readonly object _lifecycleGate = new();
    private HttpListener? _listener;
    private CancellationTokenSource? _stopCts;
    private Task? _acceptTask;
    private string? _token;
    private bool _disposed;

    public BrowserMediaBridge(int port = Port)
    {
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        ListeningPort = port;
    }

    public event Action? SourcesChanged;

    public int ListeningPort { get; }
    public string SetupToken => _token ?? "";
    public string TokenFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LinkDeck",
        "browser-extension-token.txt");

    public Task StartAsync()
    {
        lock (_lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_listener is not null) return Task.CompletedTask;

            _token = LoadOrCreateToken();
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{ListeningPort}/");
            try
            {
                listener.Start();
            }
            catch
            {
                listener.Close();
                throw;
            }

            _listener = listener;
            _stopCts = new CancellationTokenSource();
            _acceptTask = AcceptLoopAsync(listener, _stopCts.Token);
            FileLogger.Info("BrowserMediaBridge", $"Trusted Chromium media bridge listening on 127.0.0.1:{ListeningPort}; extension origin is chrome-extension://{ExtensionId}.");
        }

        return Task.CompletedTask;
    }

    public IReadOnlyList<BrowserMediaSource> GetSources()
    {
        var cutoff = DateTimeOffset.UtcNow.AddSeconds(-8);
        foreach (var stale in _sources.Values.Where(source => source.LastSeen < cutoff).ToList())
        {
            if (_sources.TryRemove(stale.Id, out _)) SourcesChanged?.Invoke();
        }

        return _sources.Values
            .OrderByDescending(source => source.IsPlaying)
            .ThenBy(source => source.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(source => source.TabId)
            .ToList();
    }

    public async Task<bool> SendCommandAsync(string sourceId, string action, object? value = null)
    {
        if (!_sources.TryGetValue(sourceId, out var source) ||
            !_clients.TryGetValue(source.ClientId, out var client) ||
            client.Socket.State != WebSocketState.Open)
        {
            return false;
        }

        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "command",
            tabId = source.TabId,
            action,
            value
        });

        try
        {
            await client.SendGate.WaitAsync().ConfigureAwait(false);
            try
            {
                await client.Socket.SendAsync(
                    new ArraySegment<byte>(payload),
                    WebSocketMessageType.Text,
                    endOfMessage: true,
                    CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                client.SendGate.Release();
            }

            FileLogger.Debug("BrowserMediaBridge", $"Sent browser media action '{action}' to '{source.Name}' (tab {source.TabId}).");
            return true;
        }
        catch (Exception ex)
        {
            FileLogger.Warning("BrowserMediaBridge", $"Failed to send browser media action '{action}'.", ex);
            return false;
        }
    }

    private async Task AcceptLoopAsync(HttpListener listener, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (HttpListenerException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                FileLogger.Warning("BrowserMediaBridge", "Loopback WebSocket accept failed.", ex);
                continue;
            }

            _ = HandleClientAsync(context, cancellationToken);
        }
    }

    private async Task HandleClientAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        var expectedOrigin = $"chrome-extension://{ExtensionId}";
        if (!context.Request.IsWebSocketRequest ||
            !string.Equals(context.Request.Url?.AbsolutePath, "/media", StringComparison.Ordinal) ||
            !string.Equals(context.Request.Headers["Origin"], expectedOrigin, StringComparison.Ordinal))
        {
            context.Response.StatusCode = (int)HttpStatusCode.Forbidden;
            context.Response.Close();
            FileLogger.Warning("BrowserMediaBridge", $"Rejected loopback request with origin '{context.Request.Headers["Origin"] ?? "missing"}'.");
            return;
        }

        WebSocket? socket = null;
        BrowserClient? client = null;
        try
        {
            var accepted = await context.AcceptWebSocketAsync(subProtocol: null).ConfigureAwait(false);
            socket = accepted.WebSocket;
            var hello = await ReceiveJsonAsync(socket, cancellationToken).ConfigureAwait(false);
            if (hello is null || !TryAuthenticate(hello.RootElement, out var clientId))
            {
                await CloseSocketAsync(socket, WebSocketCloseStatus.PolicyViolation, "invalid token or client id").ConfigureAwait(false);
                return;
            }

            client = new BrowserClient(clientId, socket);
            BrowserClient? replaced = null;
            _clients.AddOrUpdate(clientId, client, (_, existing) => { replaced = existing; return client; });
            if (replaced is not null) replaced.Dispose();

            FileLogger.Info("BrowserMediaBridge", $"Trusted Chromium extension connected (client {clientId}).");
            while (!cancellationToken.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                using var message = await ReceiveJsonAsync(socket, cancellationToken).ConfigureAwait(false);
                if (message is null) break;
                if (!TryApplyState(client, message.RootElement)) continue;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (WebSocketException ex)
        {
            FileLogger.Debug("BrowserMediaBridge", $"Browser WebSocket closed: {ex.Message}");
        }
        catch (Exception ex)
        {
            FileLogger.Warning("BrowserMediaBridge", "Browser WebSocket session failed.", ex);
        }
        finally
        {
            if (client is not null && _clients.TryGetValue(client.ClientId, out var current) && ReferenceEquals(current, client))
            {
                _clients.TryRemove(client.ClientId, out _);
                foreach (var sourceId in client.SourceIds)
                    _sources.TryRemove(sourceId, out _);
                SourcesChanged?.Invoke();
                FileLogger.Info("BrowserMediaBridge", $"Chromium extension disconnected (client {client.ClientId}).");
                client.Dispose();
            }

            if (socket is not null && socket.State != WebSocketState.Closed)
                socket.Dispose();
            if (client is null)
            {
                try { context.Response.Close(); } catch { }
            }
        }
    }

    private bool TryAuthenticate(JsonElement root, out string clientId)
    {
        clientId = "";
        if (!root.TryGetProperty("type", out var type) || type.GetString() != "hello" ||
            !root.TryGetProperty("token", out var tokenElement) || tokenElement.GetString() is not { } candidate ||
            !root.TryGetProperty("clientId", out var clientElement) || clientElement.GetString() is not { } rawClientId ||
            !Guid.TryParse(rawClientId, out var parsedClientId) || _token is null)
        {
            return false;
        }

        var expectedBytes = Encoding.UTF8.GetBytes(_token);
        var candidateBytes = Encoding.UTF8.GetBytes(candidate);
        if (candidateBytes.Length != expectedBytes.Length ||
            !CryptographicOperations.FixedTimeEquals(candidateBytes, expectedBytes))
        {
            return false;
        }

        clientId = parsedClientId.ToString("N");
        return true;
    }

    private bool TryApplyState(BrowserClient client, JsonElement root)
    {
        if (!root.TryGetProperty("type", out var type) || type.GetString() != "state" ||
            !root.TryGetProperty("clientId", out var clientIdElement) ||
            !string.Equals(clientIdElement.GetString()?.Replace("-", "", StringComparison.Ordinal), client.ClientId, StringComparison.Ordinal) ||
            !root.TryGetProperty("tabs", out var tabs) || tabs.ValueKind != JsonValueKind.Array || tabs.GetArrayLength() > MaximumTabsPerUpdate)
        {
            return false;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var now = DateTimeOffset.UtcNow;
        foreach (var tab in tabs.EnumerateArray())
        {
            if (!tab.TryGetProperty("tabId", out var tabIdElement) || !tabIdElement.TryGetInt32(out var tabId) || tabId < 0)
                continue;

            string title = ReadString(tab, "title", 256);
            string artist = ReadString(tab, "artist", 160);
            string album = ReadString(tab, "album", 160);
            string host = ReadString(tab, "host", 120);
            if (title.Length == 0 && !TryReadBool(tab, "playing", out _)) continue;

            var sourceId = $"browser:{client.ClientId}:{tabId}";
            var source = new BrowserMediaSource(
                Id: sourceId,
                ClientId: client.ClientId,
                TabId: tabId,
                Name: host.Length == 0 ? "Browser tab" : $"Browser · {host}",
                Title: title,
                Artist: artist,
                Album: album,
                PositionMs: Math.Max(0, ReadLong(tab, "positionMs")),
                DurationMs: Math.Max(0, ReadLong(tab, "durationMs")),
                IsPlaying: TryReadBool(tab, "playing", out var playing) && playing,
                LastSeen: now);
            _sources[sourceId] = source;
            seen.Add(sourceId);
        }

        foreach (var oldSourceId in client.SourceIds)
        {
            if (!seen.Contains(oldSourceId)) _sources.TryRemove(oldSourceId, out _);
        }

        client.ReplaceSources(seen);
        SourcesChanged?.Invoke();
        return true;
    }

    private static async Task<JsonDocument?> ReceiveJsonAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[8192];
        using var stream = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close) return null;
            if (result.MessageType != WebSocketMessageType.Text)
                throw new WebSocketException("Only JSON text messages are accepted.");
            if (stream.Length + result.Count > MaximumMessageBytes)
            {
                await CloseSocketAsync(socket, WebSocketCloseStatus.MessageTooBig, "message too large").ConfigureAwait(false);
                return null;
            }
            stream.Write(buffer, 0, result.Count);
        } while (!result.EndOfMessage);

        stream.Position = 0;
        try { return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false); }
        catch (JsonException ex)
        {
            FileLogger.Warning("BrowserMediaBridge", "Rejected malformed extension JSON.", ex);
            return null;
        }
    }

    private static string ReadString(JsonElement element, string name, int maximumLength)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) return "";
        var raw = value.GetString() ?? "";
        return raw[..Math.Min(raw.Length, maximumLength)].Trim();
    }

    private static long ReadLong(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)) return 0;
        if (value.TryGetInt64(out var integer)) return integer;
        return value.TryGetDouble(out var number) && double.IsFinite(number) ? (long)Math.Clamp(number, 0, long.MaxValue) : 0;
    }

    private static bool TryReadBool(JsonElement element, string name, out bool value)
    {
        value = false;
        if (!element.TryGetProperty(name, out var property) || property.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return false;
        value = property.GetBoolean();
        return true;
    }

    private string LoadOrCreateToken()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(TokenFilePath)!);
        if (File.Exists(TokenFilePath))
        {
            var existing = File.ReadAllText(TokenFilePath, Encoding.UTF8).Trim();
            if (existing.Length >= 40 && existing.Length <= 100) return existing;
        }

        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        File.WriteAllText(TokenFilePath, token, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return token;
    }

    private static async Task CloseSocketAsync(WebSocket socket, WebSocketCloseStatus status, string description)
    {
        try
        {
            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                await socket.CloseAsync(status, description, CancellationToken.None).ConfigureAwait(false);
        }
        catch { }
    }

    public void Dispose()
    {
        lock (_lifecycleGate)
        {
            if (_disposed) return;
            _disposed = true;
            _stopCts?.Cancel();
            try { _listener?.Stop(); } catch { }
            try { _listener?.Close(); } catch { }
            _listener = null;
            _stopCts?.Dispose();
            _stopCts = null;
        }

        foreach (var client in _clients.Values)
        {
            _ = CloseSocketAsync(client.Socket, WebSocketCloseStatus.EndpointUnavailable, "LinkDeck is closing");
            client.Dispose();
        }
        _clients.Clear();
        _sources.Clear();
        GC.SuppressFinalize(this);
    }

    private sealed class BrowserClient(string clientId, WebSocket socket) : IDisposable
    {
        private readonly object _gate = new();
        public string ClientId { get; } = clientId;
        public WebSocket Socket { get; } = socket;
        public SemaphoreSlim SendGate { get; } = new(1, 1);
        public HashSet<string> SourceIds { get; private set; } = new(StringComparer.Ordinal);

        public void ReplaceSources(HashSet<string> sourceIds)
        {
            lock (_gate) SourceIds = sourceIds;
        }

        public void Dispose()
        {
            try { Socket.Dispose(); } catch { }
            SendGate.Dispose();
        }
    }
}
