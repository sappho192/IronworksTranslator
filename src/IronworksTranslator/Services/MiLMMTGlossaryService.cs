using IronworksTranslator.Models.Enums;
using IronworksTranslator.Utils;
using IronworksTranslator.Utils.Cloudflare;
using IronworksTranslator.Utils.Translator;
using Serilog;
using System.IO;
using System.Text;
using System.Text.Json;

namespace IronworksTranslator.Services
{
    /// <summary>
    /// Manages local caching and background synchronization of the MiLMMT runtime glossary.
    /// Safe to use offline: loads the last cached snapshot from disk and silently keeps it on sync failures.
    /// </summary>
    public sealed class MiLMMTGlossaryService : IDisposable
    {
        private readonly BiggsWorker _biggsWorker;
        private readonly string _cacheFilePath;
        private readonly string _metaFilePath;
        private readonly SemaphoreSlim _refreshLock = new(1, 1);
        private readonly CancellationTokenSource _disposeCts = new();
        private MiLMMTGlossaryMatcher _matcher = MiLMMTGlossaryMatcher.Empty;
        private string? _cachedETag;
        private int _disposed;

        public MiLMMTGlossaryService(BiggsWorker biggsWorker)
            : this(biggsWorker, AppPaths.GlossaryCacheFilePath, AppPaths.GlossaryMetaFilePath)
        {
        }

        internal MiLMMTGlossaryService(
            BiggsWorker biggsWorker,
            string cacheFilePath,
            string metaFilePath)
        {
            _biggsWorker = biggsWorker ?? throw new ArgumentNullException(nameof(biggsWorker));
            _cacheFilePath = cacheFilePath;
            _metaFilePath = metaFilePath;
            LoadFromDiskCache();
        }

        public MiLMMTGlossaryMatcher CurrentMatcher => Volatile.Read(ref _matcher);

        public string CurrentVersion => CurrentMatcher.Version;

        public int TermCount => CurrentMatcher.TermCount;

        public int NpcNameCount => CurrentMatcher.NpcNameCount;

        public int NpcStyleCount => CurrentMatcher.NpcStyleCount;

        public IReadOnlyList<MiLMMTGlossaryTerm> Match(
            TranslationLanguageCode sourceLanguage,
            TranslationLanguageCode targetLanguage,
            string? input,
            int maxTerms = MiLMMTGlossaryMatcher.DefaultMaxTerms)
        {
            return CurrentMatcher.Match(sourceLanguage, targetLanguage, input, maxTerms);
        }

        public bool TryResolveNpcName(
            TranslationLanguageCode sourceLanguage,
            TranslationLanguageCode targetLanguage,
            string? speaker,
            out string officialName)
        {
            return CurrentMatcher.TryResolveNpcName(sourceLanguage, targetLanguage, speaker, out officialName);
        }

        public bool TryResolveNpcStyle(
            TranslationLanguageCode sourceLanguage,
            TranslationLanguageCode targetLanguage,
            string? speaker,
            out string speechStyle)
        {
            return CurrentMatcher.TryResolveNpcStyle(sourceLanguage, targetLanguage, speaker, out speechStyle);
        }

        public async Task<bool> RefreshAsync(CancellationToken cancellationToken = default)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return false;
            }

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);
            var effectiveToken = linkedCts.Token;

            var lockAcquired = false;
            try
            {
                await _refreshLock.WaitAsync(effectiveToken).ConfigureAwait(false);
                lockAcquired = true;

                if (Volatile.Read(ref _disposed) != 0)
                {
                    return false;
                }

                var result = await _biggsWorker.FetchGlossaryAsync(_cachedETag, effectiveToken).ConfigureAwait(false);
                if (result.Status == BiggsGlossaryFetchStatus.NotModified)
                {
                    if (!string.IsNullOrWhiteSpace(result.ETag))
                    {
                        _cachedETag = result.ETag;
                    }

                    Log.Debug(
                        "MiLMMT glossary is already up to date. Version: {Version}, ETag: {ETag}",
                        CurrentVersion,
                        _cachedETag);
                    return true;
                }

                if (result.Status != BiggsGlossaryFetchStatus.Updated
                    || string.IsNullOrWhiteSpace(result.JsonContent))
                {
                    Log.Warning(
                        "MiLMMT glossary refresh skipped; keeping cached version '{Version}'. Reason: {Error}",
                        CurrentVersion,
                        result.ErrorMessage ?? "Unknown error");
                    return false;
                }

                if (!MiLMMTGlossaryMatcher.TryFromJson(result.JsonContent, out var parsedMatcher))
                {
                    Log.Warning("Fetched MiLMMT glossary payload was invalid JSON; keeping cached version '{Version}'.", CurrentVersion);
                    return false;
                }

                SaveToDiskCache(result.JsonContent, result.ETag, parsedMatcher.Version);
                _cachedETag = result.ETag;
                Volatile.Write(ref _matcher, parsedMatcher);
                Log.Information(
                    "MiLMMT glossary updated to version '{Version}' ({TermCount} terms, {NpcNameCount} NPC names, {NpcStyleCount} NPC styles).",
                    parsedMatcher.Version,
                    parsedMatcher.TermCount,
                    parsedMatcher.NpcNameCount,
                    parsedMatcher.NpcStyleCount);
                return true;
            }
            catch (OperationCanceledException) when (effectiveToken.IsCancellationRequested)
            {
                return false;
            }
            catch (ObjectDisposedException) when (Volatile.Read(ref _disposed) != 0)
            {
                return false;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Unexpected error while refreshing MiLMMT glossary; keeping cached snapshot.");
                return false;
            }
            finally
            {
                if (lockAcquired)
                {
                    _refreshLock.Release();
                }
            }
        }

        private void LoadFromDiskCache()
        {
            try
            {
                if (!File.Exists(_cacheFilePath))
                {
                    _cachedETag = null;
                    return;
                }

                var rawJson = File.ReadAllText(_cacheFilePath, Encoding.UTF8);
                if (MiLMMTGlossaryMatcher.TryFromJson(rawJson, out var parsedMatcher))
                {
                    Volatile.Write(ref _matcher, parsedMatcher);
                    if (File.Exists(_metaFilePath))
                    {
                        try
                        {
                            var metaJson = File.ReadAllText(_metaFilePath, Encoding.UTF8);
                            var meta = JsonSerializer.Deserialize<GlossaryCacheMetadata>(metaJson);
                            if (!string.IsNullOrWhiteSpace(meta?.ETag))
                            {
                                _cachedETag = meta.ETag;
                            }
                        }
                        catch (Exception ex)
                        {
                            Log.Warning(ex, "Failed to read MiLMMT glossary metadata from {Path}; continuing without ETag.", _metaFilePath);
                            _cachedETag = null;
                        }
                    }

                    Log.Information(
                        "Loaded cached MiLMMT glossary version '{Version}' ({TermCount} terms, {NpcNameCount} NPC names, {NpcStyleCount} NPC styles).",
                        parsedMatcher.Version,
                        parsedMatcher.TermCount,
                        parsedMatcher.NpcNameCount,
                        parsedMatcher.NpcStyleCount);
                }
                else
                {
                    Log.Warning("Cached MiLMMT glossary at {Path} could not be parsed; ignoring cache.", _cacheFilePath);
                    _cachedETag = null;
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to load cached MiLMMT glossary from {Path}; continuing with empty glossary.", _cacheFilePath);
                _cachedETag = null;
            }
        }

        private void SaveToDiskCache(string rawJson, string? etag, string version)
        {
            string? tempCachePath = null;
            string? tempMetaPath = null;
            try
            {
                var directory = Path.GetDirectoryName(_cacheFilePath);
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                tempCachePath = $"{_cacheFilePath}.{Guid.NewGuid():N}.tmp";
                File.WriteAllText(tempCachePath, rawJson, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.Move(tempCachePath, _cacheFilePath, overwrite: true);

                var meta = new GlossaryCacheMetadata
                {
                    Version = version,
                    ETag = etag,
                    UpdatedUtc = DateTimeOffset.UtcNow.ToString("O"),
                };
                tempMetaPath = $"{_metaFilePath}.{Guid.NewGuid():N}.tmp";
                File.WriteAllText(
                    tempMetaPath,
                    JsonSerializer.Serialize(meta),
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.Move(tempMetaPath, _metaFilePath, overwrite: true);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to persist MiLMMT glossary cache to {Path}.", _cacheFilePath);
            }
            finally
            {
                TryDeleteFile(tempCachePath);
                TryDeleteFile(tempMetaPath);
            }
        }

        private static void TryDeleteFile(string? path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return;
            }

            try
            {
                File.Delete(path);
            }
            catch
            {
                // Ignore temp cleanup failures.
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                _disposeCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            finally
            {
                _disposeCts.Dispose();
            }
        }

        private sealed class GlossaryCacheMetadata
        {
            public string? Version { get; set; }
            public string? ETag { get; set; }
            public string? UpdatedUtc { get; set; }
        }
    }
}
