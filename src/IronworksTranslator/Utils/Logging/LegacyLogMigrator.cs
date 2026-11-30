using Serilog;
using System.IO;
using System.Text;

namespace IronworksTranslator.Utils.Logging
{
    internal static class LegacyLogMigrator
    {
        private const int ChunkCharSize = 16 * 1024;
        private const int DefaultMaxEncryptedLogFiles = 30;

        public static void MigrateLegacyTextLogs(string logsDirectory)
        {
            if (!Directory.Exists(logsDirectory))
            {
                return;
            }

            foreach (var filePath in Directory.EnumerateFiles(logsDirectory, "*.txt", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var fileName = Path.GetFileName(filePath);
                    using (var reader = new StreamReader(filePath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
                    {
                        var buffer = new char[ChunkCharSize];
                        var chunkIndex = 0;
                        int read;
                        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            var chunk = new string(buffer, 0, read);
                            Log.Information(
                                "Migrating legacy plaintext log {LegacyLogFileName} (chunk {ChunkIndex}):{NewLine}{LegacyLogContents}",
                                fileName,
                                ++chunkIndex,
                                Environment.NewLine,
                                chunk);
                        }
                    }

                    File.Delete(filePath);
                    Log.Information("Deleted legacy plaintext log {LegacyLogFileName}.", fileName);
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Failed to migrate legacy plaintext log {LegacyLogFilePath}.", filePath);
                }
            }
        }

        public static void PruneOldEncryptedLogs(
            string logsDirectory,
            int maxFiles = DefaultMaxEncryptedLogFiles,
            string? activeLogFilePath = null)
        {
            if (maxFiles <= 0 || !Directory.Exists(logsDirectory))
            {
                return;
            }

            try
            {
                var logFiles = Directory.EnumerateFiles(logsDirectory, "*.iwlog", SearchOption.TopDirectoryOnly)
                    .Select(path => new FileInfo(path))
                    .OrderByDescending(file => file.LastWriteTimeUtc)
                    .ThenByDescending(file => file.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var hasActiveFile = !string.IsNullOrEmpty(activeLogFilePath)
                    && logFiles.Any(file => string.Equals(file.FullName, activeLogFilePath, StringComparison.OrdinalIgnoreCase));
                var nonActiveQuota = hasActiveFile ? Math.Max(0, maxFiles - 1) : maxFiles;

                var keptNonActive = 0;
                foreach (var file in logFiles)
                {
                    if (hasActiveFile
                        && string.Equals(file.FullName, activeLogFilePath, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (keptNonActive < nonActiveQuota)
                    {
                        keptNonActive++;
                        continue;
                    }

                    try
                    {
                        file.Delete();
                    }
                    catch (Exception ex)
                    {
                        Log.Debug(ex, "Could not prune old encrypted log {LogFile}.", file.Name);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Failed while pruning old encrypted logs in {LogsDirectory}.", logsDirectory);
            }
        }
    }
}
