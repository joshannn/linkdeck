using System;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using LinkDeck.Core.Config;
using LinkDeck.Core.Logging;
using LinkDeck.Core.Protocol;

namespace LinkDeck.Core.Plugins
{
    /// <summary>
    /// Handles execution of user pre-defined commands from phone:
    /// - Strictly enforces execution from the pre-configured whitelist in AppSettings
    /// - Prevents arbitrary command injection or unauthorized execution
    /// </summary>
    public class CommandPlugin : IPlugin
    {
        public string Name => "command";
        public string PacketTypePrefix => "linkdeck.command.";

        private readonly AppSettings _appSettings;

        public CommandPlugin(AppSettings appSettings)
        {
            _appSettings = appSettings ?? throw new ArgumentNullException(nameof(appSettings));
        }

        public Task InitializeAsync() => Task.CompletedTask;

        public Task HandlePacketAsync(DeviceConnection connection, Packet packet)
        {
            switch (packet.Type)
            {
                case PacketTypes.CommandList:
                    SendCommandList(connection);
                    break;

                case PacketTypes.CommandExecute:
                    ExecuteCommand(connection, packet);
                    break;
            }

            return Task.CompletedTask;
        }

        public void SendCommandList(DeviceConnection connection)
        {
            var commands = _appSettings.Data.UserCommands.Select(c => new
            {
                id = c.Id,
                name = c.Name,
                description = c.Command
            });

            var body = JsonSerializer.SerializeToElement(new { commands });
            connection.Send(new Packet { Type = PacketTypes.CommandList, Body = body });
        }

        private void ExecuteCommand(DeviceConnection connection, Packet packet)
        {
            string cmdId = packet.Body.TryGetProperty("id", out var idP) ? idP.GetString() ?? "" : "";
            var commandItem = _appSettings.Data.UserCommands.FirstOrDefault(c => c.Id == cmdId);

            if (commandItem == null)
            {
                FileLogger.Warning("CommandPlugin", $"Unauthorized or unknown command execution attempted: ID '{cmdId}'");
                connection.Send(new Packet
                {
                    Type = PacketTypes.CommandResult,
                    Body = JsonSerializer.SerializeToElement(new { id = cmdId, status = "error", output = "Unauthorized command ID" })
                });
                return;
            }

            FileLogger.Info("CommandPlugin", $"Executing pre-defined command '{commandItem.Name}': {commandItem.Command}");

            Task.Run(() =>
            {
                try
                {
                    var psi = new ProcessStartInfo("cmd.exe", $"/c \"{commandItem.Command}\"")
                    {
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };

                    using var proc = Process.Start(psi);
                    if (proc != null)
                    {
                        string stdout = proc.StandardOutput.ReadToEnd();
                        string stderr = proc.StandardError.ReadToEnd();
                        proc.WaitForExit(10000); // 10 second timeout

                        string output = string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\nError: {stderr}";

                        connection.Send(new Packet
                        {
                            Type = PacketTypes.CommandResult,
                            Body = JsonSerializer.SerializeToElement(new
                            {
                                id = cmdId,
                                status = proc.ExitCode == 0 ? "ok" : "error",
                                output = output.Trim()
                            })
                        });
                    }
                }
                catch (Exception ex)
                {
                    FileLogger.Error("CommandPlugin", $"Command execution failed for {commandItem.Name}", ex);
                    connection.Send(new Packet
                    {
                        Type = PacketTypes.CommandResult,
                        Body = JsonSerializer.SerializeToElement(new { id = cmdId, status = "error", output = ex.Message })
                    });
                }
            });
        }

        public Task ShutdownAsync() => Task.CompletedTask;
    }
}
