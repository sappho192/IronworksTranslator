using IronworksTranslator.Models.Translator;
using Serilog;
using System.IO;

namespace IronworksTranslator.Services
{
    internal static class MiLMMTModelStorageService
    {
        internal static async Task DeleteModelFileAsync(
            MiLMMTModelProfile profile,
            Func<string, Task> unloadIfLoadedAsync)
        {
            ArgumentNullException.ThrowIfNull(profile);
            ArgumentNullException.ThrowIfNull(unloadIfLoadedAsync);

            await unloadIfLoadedAsync(profile.FilePath).ConfigureAwait(false);

            if (File.Exists(profile.FilePath))
            {
                File.Delete(profile.FilePath);
            }

            var tempPath = $"{profile.FilePath}.download";
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }

            TryDeleteEmptyDirectory(profile.DirectoryPath);
        }

        internal static async Task DeleteModelFilesBestEffortAsync(
            IEnumerable<MiLMMTModelProfile> profiles,
            Func<string, Task> unloadIfLoadedAsync)
        {
            foreach (var profile in profiles)
            {
                try
                {
                    await DeleteModelFileAsync(profile, unloadIfLoadedAsync).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Failed to delete MiLMMT model file {ModelPath}.", profile.FilePath);
                }
            }
        }

        internal static long GetInstalledFileBytes(MiLMMTModelProfile profile)
        {
            try
            {
                var info = new FileInfo(profile.FilePath);
                return info.Exists ? info.Length : profile.FileSize;
            }
            catch
            {
                return profile.FileSize;
            }
        }

        private static void TryDeleteEmptyDirectory(string directoryPath)
        {
            try
            {
                if (Directory.Exists(directoryPath) && !Directory.EnumerateFileSystemEntries(directoryPath).Any())
                {
                    Directory.Delete(directoryPath);
                }
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Could not remove empty MiLMMT model directory {DirectoryPath}.", directoryPath);
            }
        }
    }
}
