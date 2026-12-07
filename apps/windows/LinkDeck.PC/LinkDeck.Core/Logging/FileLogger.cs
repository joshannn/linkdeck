using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LinkDeck.Core.Logging
{
    public enum LogLevel
    {
        Debug,
        Info,
        Warning,
        Error
    }

    public record LogEntry(DateTime Timestamp, LogLevel Level, string Source, string Message, Exception? Exception)
    {
        public override string ToString()
        {
            var exStr = Exception != null ? $" | Exception: {Exception.GetType().Name}: {Exception.Message}" : "";
            return $"[{Timestamp:HH:mm:ss.fff}] [{Level.ToString().ToUpperInvariant()}] [{Source}] {Message}{exStr}";
        }
    }

    /// <summary>
    /// Thread-safe logger writing to %APPDATA%/LinkDeck/logs/ with rotation and an in-memory ring buffer.
    /// </summary>
    public static class FileLogger
    {
        private const int MaxInMemoryEntries = 500;
        private const int MaxLogAgeDays = 7;
        private const long MaxTotalLogBytes = 10 * 1024 * 1024; // 10 MB

        private static readonly ConcurrentQueue<LogEntry> InMemoryBuffer = new();
        private static readonly ConcurrentQueue<string> WriteQueue = new();
        private static readonly object FileLock = new();
        private static readonly string LogDirectory;
        private static readonly CancellationTokenSource FlushCts = new();
        private static readonly Task FlushTask;

        public static event Action<LogEntry>? LogAppended;

        static FileLogger()
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            LogDirectory = Path.Combine(appData, "LinkDeck", "logs");

            try
            {
                if (!Directory.Exists(LogDirectory))
                {
                    Directory.CreateDirectory(LogDirectory);
                }
                CleanupOldLogs();
            }
            catch
            {
                // Ignore initialization file errors
            }

            FlushTask = Task.Run(FlushLoop);
        }

        public static void Debug(string source, string message) => Log(LogLevel.Debug, source, message, null);
        public static void Info(string source, string message) => Log(LogLevel.Info, source, message, null);
        public static void Warning(string source, string message, Exception? ex = null) => Log(LogLevel.Warning, source, message, ex);
        public static void Error(string source, string message, Exception? ex = null) => Log(LogLevel.Error, source, message, ex);

        public static void Log(LogLevel level, string source, string message, Exception? ex = null)
        {
            var entry = new LogEntry(DateTime.Now, level, source, message, ex);
            var line = entry.ToString();

            // In-memory buffer for settings / log viewer window
            InMemoryBuffer.Enqueue(entry);
            while (InMemoryBuffer.Count > MaxInMemoryEntries && InMemoryBuffer.TryDequeue(out _)) { }

            WriteQueue.Enqueue(line);

            try
            {
                LogAppended?.Invoke(entry);
            }
            catch
            {
                // Prevent listener errors from crashing logger
            }
        }

        public static IReadOnlyList<LogEntry> GetRecentEntries()
        {
            return InMemoryBuffer.ToArray();
        }

        private static async Task FlushLoop()
        {
            while (!FlushCts.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(500, FlushCts.Token).ConfigureAwait(false);
                    FlushQueueToFile();
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    // Ignore background flushing errors
                }
            }
            FlushQueueToFile();
        }

        private static void FlushQueueToFile()
        {
            if (WriteQueue.IsEmpty) return;

            var lines = new List<string>();
            while (WriteQueue.TryDequeue(out var line))
            {
                lines.Add(line);
            }

            if (lines.Count == 0) return;

            lock (FileLock)
            {
                try
                {
                    var logFile = Path.Combine(LogDirectory, $"linkdeck-{DateTime.Now:yyyy-MM-dd}.log");
                    File.AppendAllLines(logFile, lines, Encoding.UTF8);
                }
                catch
                {
                    // Disk full or permissions error
                }
            }
        }

        private static void CleanupOldLogs()
        {
            try
            {
                var dir = new DirectoryInfo(LogDirectory);
                if (!dir.Exists) return;

                var files = dir.GetFiles("linkdeck-*.log").OrderBy(f => f.CreationTimeUtc).ToList();
                var cutoff = DateTime.UtcNow.AddDays(-MaxLogAgeDays);

                // Delete files older than 7 days
                foreach (var file in files)
                {
                    if (file.CreationTimeUtc < cutoff)
                    {
                        file.Delete();
                    }
                }

                // If still over 10 MB total, delete oldest until under budget
                files = dir.GetFiles("linkdeck-*.log").OrderBy(f => f.CreationTimeUtc).ToList();
                long totalSize = files.Sum(f => f.Length);

                while (totalSize > MaxTotalLogBytes && files.Count > 1)
                {
                    var oldest = files.First();
                    totalSize -= oldest.Length;
                    oldest.Delete();
                    files.RemoveAt(0);
                }
            }
            catch
            {
                // Silently ignore cleanup errors
            }
        }
    }
}
