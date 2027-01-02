using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using LinkDeck.Core.Helpers;
using LinkDeck.Core.Logging;
using LinkDeck.Core.Protocol;

namespace LinkDeck.Core.Plugins
{
    /// <summary>
    /// Handles remote touchpad, mouse buttons, keyboard text and key combos, and presentation remote.
    /// </summary>
    public class InputPlugin : IPlugin
    {
        private readonly object _dragLock = new();
        private DeviceConnection? _dragOwner;
        private bool _rightDrag;

        private void ReleaseDrag(DeviceConnection connection, string reason)
        {
            lock (_dragLock)
            {
                if (_dragOwner != connection) return;
                connection.Disconnected -= ReleaseDrag;
                _dragOwner = null;
                InputSimulator.MouseUp(_rightDrag);
            }
        }

        public string Name => "input";
        public string PacketTypePrefix => "linkdeck.input.";

        public Task InitializeAsync() => Task.CompletedTask;

        public Task HandlePacketAsync(DeviceConnection connection, Packet packet)
        {
            switch (packet.Type)
            {
                case PacketTypes.InputMouse:
                    HandleMousePacket(connection, packet);
                    break;

                case PacketTypes.InputKeyboard:
                    HandleKeyboardPacket(packet);
                    break;

                case PacketTypes.InputPresentation:
                    HandlePresentationPacket(packet);
                    break;
            }

            return Task.CompletedTask;
        }

        private void HandleMousePacket(DeviceConnection connection, Packet packet)
        {
            var body = packet.Body;
            if (!body.TryGetProperty("action", out var actionProp)) return;
            string action = actionProp.GetString()?.ToLowerInvariant() ?? "";

            switch (action)
            {
                case "move":
                    int dx = body.TryGetProperty("dx", out var dxP) && dxP.TryGetInt32(out var dxV) ? dxV : 0;
                    int dy = body.TryGetProperty("dy", out var dyP) && dyP.TryGetInt32(out var dyV) ? dyV : 0;
                    InputSimulator.MoveMouse(dx, dy);
                    break;

                case "click":
                    InputSimulator.LeftClick();
                    break;

                case "rightclick":
                    InputSimulator.RightClick();
                    break;

                case "scroll":
                    int delta = body.TryGetProperty("scrollDelta", out var sdP) && sdP.TryGetInt32(out var sdV) ? sdV : 0;
                    InputSimulator.Scroll(delta);
                    break;

                case "mousedown":
                    bool right = body.TryGetProperty("right", out var rP) && rP.GetBoolean();
                    lock (_dragLock)
                    {
                        if (_dragOwner != null) return;
                        _dragOwner = connection;
                        _rightDrag = right;
                        connection.Disconnected += ReleaseDrag;
                        if (connection.Allows(PacketTypes.InputMouse, false)) InputSimulator.MouseDown(right);
                        else
                        {
                            _dragOwner = null;
                            connection.Disconnected -= ReleaseDrag;
                        }
                    }
                    break;

                case "mouseup":
                    ReleaseDrag(connection, "released");
                    break;
            }
        }

        private void HandleKeyboardPacket(Packet packet)
        {
            var body = packet.Body;
            if (!body.TryGetProperty("action", out var actionProp)) return;
            string action = actionProp.GetString()?.ToLowerInvariant() ?? "";

            switch (action)
            {
                case "place":
                    if (body.TryGetProperty("side", out var side) && side.ValueKind == JsonValueKind.String)
                        WindowPlacement.Place(side.GetString());
                    break;

                case "type":
                    string text = body.TryGetProperty("text", out var tP) ? tP.GetString() ?? "" : "";
                    InputSimulator.SendText(text);
                    break;

                case "key":
                    string key = body.TryGetProperty("key", out var kP) ? kP.GetString() ?? "" : "";
                    InputSimulator.SendSpecialKey(key);
                    break;

                case "combo":
                    string mainKey = body.TryGetProperty("key", out var mkP) ? mkP.GetString() ?? "" : "";
                    var mods = new List<string>();
                    if (body.TryGetProperty("modifiers", out var modArray) && modArray.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in modArray.EnumerateArray())
                        {
                            var s = el.GetString();
                            if (!string.IsNullOrEmpty(s)) mods.Add(s);
                        }
                    }
                    InputSimulator.SendCombo(mainKey, mods.ToArray());
                    break;
            }
        }

        private void HandlePresentationPacket(Packet packet)
        {
            var body = packet.Body;
            if (!body.TryGetProperty("action", out var actionProp)) return;
            string action = actionProp.GetString()?.ToLowerInvariant() ?? "";

            switch (action)
            {
                case "next":
                    InputSimulator.PresentationNext();
                    break;
                case "previous":
                    InputSimulator.PresentationPrevious();
                    break;
                case "blank":
                    InputSimulator.PresentationBlankScreen();
                    break;
                case "start":
                    InputSimulator.PresentationStart();
                    break;
            }
        }

        public Task ShutdownAsync()
        {
            lock (_dragLock)
            {
                if (_dragOwner != null) ReleaseDrag(_dragOwner, "shutdown");
            }
            return Task.CompletedTask;
        }
    }
}
