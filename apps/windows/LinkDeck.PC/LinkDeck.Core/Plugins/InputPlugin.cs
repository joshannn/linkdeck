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
        public string Name => "input";
        public string PacketTypePrefix => "linkdeck.input.";

        public Task InitializeAsync() => Task.CompletedTask;

        public Task HandlePacketAsync(DeviceConnection connection, Packet packet)
        {
            switch (packet.Type)
            {
                case PacketTypes.InputMouse:
                    HandleMousePacket(packet);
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

        private void HandleMousePacket(Packet packet)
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
                    InputSimulator.MouseDown(right);
                    break;

                case "mouseup":
                    bool rightUp = body.TryGetProperty("right", out var ruP) && ruP.GetBoolean();
                    InputSimulator.MouseUp(rightUp);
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

        public Task ShutdownAsync() => Task.CompletedTask;
    }
}
