using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Translator;
using Serilog;
using System.IO;

namespace IronworksTranslator.Utils
{
    public static class AppPaths
    {
        private const string AppFolderName = "IronworksTranslator";
        // Increment this before shipping any persisted change that an older
        // application may not deserialize. Never reuse an existing schema file.
        internal const int SettingsSchemaVersion = 6;

        public static string RoamingAppDataDirectory { get; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            AppFolderName);

        public static string LocalAppDataDirectory { get; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppFolderName);

        public static string LegacySettingsFilePath { get; } = Path.Combine(
            RoamingAppDataDirectory,
            "settings.yaml");

        public static string SettingsFilePath { get; } = GetSettingsFilePath(
            RoamingAppDataDirectory,
            SettingsSchemaVersion);

        public static string LogsDirectory { get; } = Path.Combine(
            LocalAppDataDirectory,
            "logs");

        public static string DataDirectory { get; } = Path.Combine(
            LocalAppDataDirectory,
            "data");

        public static string SharlayanCacheDirectory { get; } = Path.Combine(
            DataDirectory,
            "sharlayan");

        public static string GlossaryDirectory { get; } = Path.Combine(
            DataDirectory,
            "glossary");

        public static string GlossaryCacheFilePath { get; } = Path.Combine(
            GlossaryDirectory,
            "glossary.json");

        public static string GlossaryMetaFilePath { get; } = Path.Combine(
            GlossaryDirectory,
            "glossary.meta.json");

        public static string ModelDirectory { get; } = Path.Combine(
            DataDirectory,
            "model");

        public static string MiLMMTModelDirectory { get; } = Path.Combine(
            ModelDirectory,
            "ironworks-translator-1b-v0.3");

        public static string MiLMMTModelPath { get; } = Path.Combine(
            MiLMMTModelDirectory,
            "ironworks-translator-1b-v0.3.Q8_0.gguf");

        public static string GetMiLMMTModelDirectory(MiLMMTModelSize modelSize)
        {
            return Path.Combine(
                ModelDirectory,
                modelSize switch
                {
                    MiLMMTModelSize.MiLMMT_1B => "milmmt-46-1b-v1.0",
                    MiLMMTModelSize.MiLMMT_4B => "milmmt-46-4b-v1.0",
                    MiLMMTModelSize.MiLMMT_12B => "milmmt-46-12b-v1.0",
                    MiLMMTModelSize.MiLMMT_1B_Compact => "milmmt-46-1b-v0.1",
                    MiLMMTModelSize.Ironworks_1B => "ironworks-translator-1b-v0.3",
                    MiLMMTModelSize.Ironworks_4B => "ironworks-translator-4b-v0.3",
                    _ => "ironworks-translator-1b-v0.3",
                });
        }

        public static void EnsureDirectories()
        {
            Directory.CreateDirectory(RoamingAppDataDirectory);
            Directory.CreateDirectory(LocalAppDataDirectory);
            Directory.CreateDirectory(LogsDirectory);
            Directory.CreateDirectory(DataDirectory);
            Directory.CreateDirectory(SharlayanCacheDirectory);
            Directory.CreateDirectory(GlossaryDirectory);
        }

        public static void MigrateLegacyUserData()
        {
            EnsureDirectories();

            foreach (var baseDirectory in GetLegacyBaseDirectories())
            {
                MigrateLegacyFile(Path.Combine(baseDirectory, "settings.yaml"), LegacySettingsFilePath);
                MigrateLegacyMiLMMTModels(baseDirectory);
            }
        }

        public static string? FindSettingsMigrationSourcePath()
        {
            return FindSettingsMigrationSourcePath(
                RoamingAppDataDirectory,
                SettingsSchemaVersion);
        }

        internal static string GetSettingsFilePath(string directory, int schemaVersion)
        {
            if (schemaVersion < 2)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(schemaVersion),
                    "Versioned settings schemas start at version 2.");
            }

            return Path.Combine(directory, $"settings.v{schemaVersion}.yaml");
        }

        internal static string? FindSettingsMigrationSourcePath(
            string directory,
            int currentSchemaVersion)
        {
            for (var schemaVersion = currentSchemaVersion - 1; schemaVersion >= 2; schemaVersion--)
            {
                var candidate = GetSettingsFilePath(directory, schemaVersion);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            var legacyCandidate = Path.Combine(directory, "settings.yaml");
            return File.Exists(legacyCandidate) ? legacyCandidate : null;
        }

        private static void MigrateLegacyMiLMMTModels(string baseDirectory)
        {
            foreach (var directoryPath in MiLMMTModelProfiles.AllKnown
                .Select(profile => profile.DirectoryPath)
                .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var sourceDirectory = Path.Combine(baseDirectory, "data", "model", Path.GetFileName(directoryPath));
                MigrateLegacyDirectory(sourceDirectory, directoryPath);
            }
        }

        private static IEnumerable<string> GetLegacyBaseDirectories()
        {
            return new[]
                {
                    AppContext.BaseDirectory,
                    Environment.CurrentDirectory,
                }
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase);
        }

        private static void MigrateLegacyFile(string sourcePath, string destinationPath)
        {
            if (!File.Exists(sourcePath) || File.Exists(destinationPath))
            {
                return;
            }

            string? tempPath = null;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
                tempPath = $"{destinationPath}.{Guid.NewGuid():N}.tmp";
                File.Copy(sourcePath, tempPath, overwrite: true);
                File.Move(tempPath, destinationPath, overwrite: false);
                Log.Information(
                    "Migrated legacy user file from {SourcePath} to {DestinationPath}",
                    sourcePath,
                    destinationPath);
            }
            catch (Exception ex)
            {
                Log.Warning(
                    ex,
                    "Failed to migrate legacy user file from {SourcePath} to {DestinationPath}.",
                    sourcePath,
                    destinationPath);
            }
            finally
            {
                if (!string.IsNullOrEmpty(tempPath) && File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { }
                }
            }
        }

        private static void MigrateLegacyDirectory(string sourcePath, string destinationPath)
        {
            if (!Directory.Exists(sourcePath) || DirectoryHasFiles(destinationPath))
            {
                return;
            }

            try
            {
                CopyDirectory(sourcePath, destinationPath);
                Log.Information(
                    "Migrated legacy user directory from {SourcePath} to {DestinationPath}",
                    sourcePath,
                    destinationPath);
            }
            catch (Exception ex)
            {
                Log.Warning(
                    ex,
                    "Failed to migrate legacy user directory from {SourcePath} to {DestinationPath}.",
                    sourcePath,
                    destinationPath);
            }
        }

        private static bool DirectoryHasFiles(string path)
        {
            return Directory.Exists(path)
                && Directory.EnumerateFileSystemEntries(path).Any();
        }

        private static void CopyDirectory(string sourcePath, string destinationPath)
        {
            Directory.CreateDirectory(destinationPath);

            foreach (var directoryPath in Directory.EnumerateDirectories(sourcePath, "*", SearchOption.AllDirectories))
            {
                var relativePath = Path.GetRelativePath(sourcePath, directoryPath);
                Directory.CreateDirectory(Path.Combine(destinationPath, relativePath));
            }

            foreach (var filePath in Directory.EnumerateFiles(sourcePath, "*", SearchOption.AllDirectories))
            {
                var relativePath = Path.GetRelativePath(sourcePath, filePath);
                var destinationFilePath = Path.Combine(destinationPath, relativePath);
                if (File.Exists(destinationFilePath))
                {
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destinationFilePath)!);
                var tempFilePath = $"{destinationFilePath}.{Guid.NewGuid():N}.tmp";
                try
                {
                    File.Copy(filePath, tempFilePath, overwrite: true);
                    File.Move(tempFilePath, destinationFilePath, overwrite: false);
                }
                finally
                {
                    if (File.Exists(tempFilePath))
                    {
                        try { File.Delete(tempFilePath); } catch { }
                    }
                }
            }
        }
    }
}
