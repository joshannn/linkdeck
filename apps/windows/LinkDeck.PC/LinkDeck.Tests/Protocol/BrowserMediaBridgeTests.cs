using System.Net.WebSockets;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using LinkDeck.Core.Helpers;
using Xunit;

namespace LinkDeck.Tests.Protocol;

public class BrowserMediaBridgeTests
{
    [Fact]
    public async Task TrustedExtension_ReportsTabStateAndReceivesMediaCommands()
    {
        using var bridge = new BrowserMediaBridge(FindFreePort());
        await bridge.StartAsync();

        using (var wrongOriginSocket = new ClientWebSocket())
        {
            wrongOriginSocket.Options.SetRequestHeader("Origin", "https://untrusted.example");
            await Assert.ThrowsAnyAsync<WebSocketException>(() => wrongOriginSocket.ConnectAsync(
                new Uri($"ws://127.0.0.1:{bridge.ListeningPort}/media"),
                CancellationToken.None));
        }

        var rejectedClientId = Guid.NewGuid();
        using (var untrustedSocket = new ClientWebSocket())
        {
            untrustedSocket.Options.SetRequestHeader("Origin", $"chrome-extension://{BrowserMediaBridge.ExtensionId}");
            await untrustedSocket.ConnectAsync(new Uri($"ws://127.0.0.1:{bridge.ListeningPort}/media"), CancellationToken.None);
            await SendJsonAsync(untrustedSocket, new { type = "hello", clientId = rejectedClientId, token = "not-the-pc-token" });
            using var rejectedTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var rejected = await untrustedSocket.ReceiveAsync(new ArraySegment<byte>(new byte[256]), rejectedTimeout.Token);
            rejected.MessageType.Should().Be(WebSocketMessageType.Close);
            untrustedSocket.CloseStatus.Should().Be(WebSocketCloseStatus.PolicyViolation);
        }

        var clientId = Guid.NewGuid();
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", $"chrome-extension://{BrowserMediaBridge.ExtensionId}");
        await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{bridge.ListeningPort}/media"), CancellationToken.None);

        await SendJsonAsync(socket, new
        {
            type = "hello",
            clientId,
            token = bridge.SetupToken
        });
        await SendJsonAsync(socket, new
        {
            type = "state",
            clientId,
            tabs = new[]
            {
                new
                {
                    tabId = 7,
                    host = "music.example",
                    title = "Test track",
                    artist = "Test artist",
                    album = "Test album",
                    positionMs = 12_500,
                    durationMs = 90_000,
                    playing = true,
                    hasMedia = true
                }
            }
        });

        BrowserMediaSource? source = null;
        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (source is null && !wait.IsCancellationRequested)
        {
            source = bridge.GetSources().SingleOrDefault();
            if (source is null) await Task.Delay(30, wait.Token).ContinueWith(_ => { }, TaskScheduler.Default);
        }

        source.Should().NotBeNull();
        source!.Id.Should().Be($"browser:{clientId:N}:7");
        source.Name.Should().Be("Browser · music.example");
        source.Title.Should().Be("Test track");
        source.Artist.Should().Be("Test artist");
        source.Album.Should().Be("Test album");
        source.PositionMs.Should().Be(12_500);
        source.DurationMs.Should().Be(90_000);
        source.IsPlaying.Should().BeTrue();

        (await bridge.SendCommandAsync(source.Id, "seekby", 5_000L)).Should().BeTrue();
        using var receiveTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var commandBytes = await ReceiveMessageAsync(socket, receiveTimeout.Token);
        using var command = JsonDocument.Parse(commandBytes);
        command.RootElement.GetProperty("type").GetString().Should().Be("command");
        command.RootElement.GetProperty("tabId").GetInt32().Should().Be(7);
        command.RootElement.GetProperty("action").GetString().Should().Be("seekby");
        command.RootElement.GetProperty("value").GetInt64().Should().Be(5_000);
    }

    private static Task SendJsonAsync<T>(WebSocket socket, T value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        return socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, CancellationToken.None);
    }

    private static int FindFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<byte[]> ReceiveMessageAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[4096];
        using var stream = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close)
                throw new WebSocketException("The browser bridge closed before sending a command.");
            stream.Write(buffer, 0, result.Count);
        } while (!result.EndOfMessage);
        return stream.ToArray();
    }
}
