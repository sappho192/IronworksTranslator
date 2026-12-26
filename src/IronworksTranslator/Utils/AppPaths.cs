using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Translator;
using Serilog;
using System.IO;

namespace IronworksTranslator.Utils
{
    public static class AppPaths
    {
        private const string StableFolderName = "IronworksTranslator";
#if !IRONWORKS_OFFICIAL_PUBLISH
        private const string AppFolderName = StableFolderName + ".Debug";
#else
        private const string AppFolderName = StableFolderName;
#endif

        // Increment this before shipping any persisted change that an older
        // application may not deserialize. Never reuse an existing schema file.
        internal const int SettingsSchemaVersion = 7;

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
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            StableFolderName, "data", "model");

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

#if !IRONWORKS_OFFICIAL_PUBLISH
            // Do not import settings or models from the working directory in a development build.
            InitializeDevelopmentSettings(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), StableFolderName),
                RoamingAppDataDirectory, SettingsSchemaVersion);
#else
            foreach (var baseDirectory in GetLegacyBaseDirectories())
            {
                MigrateLegacyFile(Path.Combine(baseDirectory, "settings.yaml"), LegacySettingsFilePath);
                MigrateLegacyMiLMMTModels(baseDirectory);
            }
#endif
        }

        internal static void InitializeDevelopmentSettings(string stableDirectory, string developmentDirectory, int schemaVersion)
        {
            // Logging creates the directory before settings load. Track initialization separately
            // so a reset or schema change never imports the Stable profile a second time.
            Directory.CreateDirectory(developmentDirectory);
            var marker = Path.Combine(developmentDirectory, ".settings-initialized");
            if (File.Exists(marker))
                return;

            if (!File.Exists(Path.Combine(developmentDirectory, "settings.yaml")) &&
                !Directory.EnumerateFiles(developmentDirectory, "settings.v*.yaml").Any())
            {
                var current = GetSettingsFilePath(stableDirectory, schemaVersion);
                var source = File.Exists(current) ? current : FindSettingsMigrationSourcePath(stableDirectory, schemaVersion);
                if (source != null)
                {
                    // Preserve the schema name so normal migration only operates on the development copy.
                    CopySnapshot(source, Path.Combine(developmentDirectory, Path.GetFileName(source)));
                }
            }

            using var initialized = File.Open(marker, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite);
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
            foreach (var directoryPath in AnyderModelProfiles.AllKnown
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

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
                CopySnapshot(sourcePath, destinationPath);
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
        }

        private static void CopySnapshot(string sourcePath, string destinationPath)
        {
            var tempPath = $"{destinationPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.Copy(sourcePath, tempPath, overwrite: false);
                File.Move(tempPath, destinationPath, overwrite: false);
            }
            catch (IOException) when (File.Exists(destinationPath))
            {
                // Another instance initialized this profile first.
            }
            finally
            {
                try { File.Delete(tempPath); } catch (IOException) { }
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
