using IronworksTranslator.Helpers;
using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Translator;
using IronworksTranslator.Utils;
using IronworksTranslator.Utils.Aspect;
using Serilog;
using System.IO;
using System.Text.RegularExpressions;
using Wpf.Ui.Appearance;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace IronworksTranslator.Models.Settings
{
    public class IronworksSettings
    {
        private static readonly object SettingsFileLock = new();
        private static readonly TimeSpan DeferredSaveDebounce = TimeSpan.FromMilliseconds(250);
        private static readonly TimeSpan DeferredSaveRetryDelay = TimeSpan.FromSeconds(2);
        private const int MaxDeferredSaveRetries = 3;
        private static Timer? _deferredSaveTimer;
        private static int _deferredSaveFailureCount;
        private static IronworksSettings? _pendingDeferredSaveSettings;
        private static string? _pendingDeferredSavePath;
        private static int _autoSaveSuppressionDepth;

        private static readonly Regex LegacyLocalEngineLineRegex = new(
            @"(?m)^(\s*translator_engine\s*:\s*)['""]?(?:MiLMMT|MiLLMT)['""]?(\s*)$",
            RegexOptions.Compiled);

        private static readonly Regex ExplicitAnyderModelTierRegex = new(
            @"(?m)^\s*anyder_model_tier\s*:",
            RegexOptions.Compiled);

        private static readonly IDeserializer SettingsDeserializer = new DeserializerBuilder()
            .WithNamingConvention(UnderscoredNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();

        private static readonly ISerializer SettingsSerializer = new SerializerBuilder()
            .WithNamingConvention(UnderscoredNamingConvention.Instance)
            .WithTypeInspector(inspector => new SettingsTypeInspector(inspector))
            .DisableAliases()
            .Build();

        private static readonly ISerializer LegacyV1SettingsSerializer = new SerializerBuilder()
            .WithNamingConvention(UnderscoredNamingConvention.Instance)
            .WithTypeConverter(new LegacyV1SettingsYamlTypeConverter())
            .WithTypeInspector(inspector => new SettingsTypeInspector(inspector))
            .Build();

        public static IronworksSettings? Instance { get; set; }

        internal static bool IsAutoSaveSuppressed => Volatile.Read(ref _autoSaveSuppressionDepth) > 0;

        internal static IDisposable SuppressAutoSave()
        {
            Interlocked.Increment(ref _autoSaveSuppressionDepth);
            return new AutoSaveSuppressionScope();
        }

        private sealed class AutoSaveSuppressionScope : IDisposable
        {
            private int _disposed;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    Interlocked.Decrement(ref _autoSaveSuppressionDepth);
                }
            }
        }

        public UISettings? UiSettings { get; set; }
        public ChatUISettings? ChatUiSettings { get; set; }
        public TranslatorSettings? TranslatorSettings { get; set; }
        public ChannelSettings? ChannelSettings { get; set; }

        [TraceMethod]
        public static IronworksSettings CreateDefault()
        {
            var currentLocale = System.Globalization.CultureInfo.CurrentCulture.Name;
            var localModelDevicePriority = LocalModelDevicePrioritySelector.GetDefaultPriority();

            return new IronworksSettings
            {
                UiSettings = new UISettings
                {
                    IsTosDisplayed = false,
                    Theme = ApplicationTheme.Light,
                    AppLanguage = currentLocale switch
                    {
                        "ko-KR" => AppLanguage.Korean,
                        _ => AppLanguage.English
                    },
                    DialogueWindowVisible = true,
                    ChatWindowWidth = 400,
                    ChatWindowHeight = 200,
                    DialogueWindowWidth = 400,
                    DialogueWindowHeight = 100,
                    ChatWindowTop = 100,
                    ChatWindowLeft = 50,
                    DialogueWindowTop = 50,
                    DialogueWindowLeft = 350,
                    ChatWindowScreen = @"\\.\DISPLAY1",
                    DialogueWindowScreen = @"\\.\DISPLAY1",
                },
                ChatUiSettings = new ChatUISettings
                {
                    ChatboxFontSize = 12,
                    DialogueFontSize = 12,
                    Font = "KoPubWorld Dotum",
                    ChatMargin = 0,
                    IsDraggable = true,
                    IsResizable = true,
                    WindowOpacity = 1.0,
                    ChatWindowOpacity = 1.0,
                    DialogueWindowOpacity = 1.0
                },
                TranslatorSettings = new TranslatorSettings
                {
                    ClientLanguage = ClientLanguage.Korean,
                    TranslatorEngine = TranslatorEngine.Papago,
                    AnyderModelTier = AnyderModelProfiles.DefaultTier,
                    HasExplicitAnyderModelTier = true,
                    LocalModelDevicePriority = localModelDevicePriority,
                    LocalModelDevicePriorityUserSelected = false,
                    DialogueTranslationMethod = DialogueTranslationMethod.MemorySearch,
                    DeeplApiKeys = [],
                    DeeplAutoSourceLanguage = false
                },
                ChannelSettings = new ChannelSettings
                {
                    PresetName = "Default",
                    Guid = Guid.NewGuid(),
                }
            };
        }

        public static void UpdateSettingsFile(IronworksSettings settings)
        {
            lock (SettingsFileLock)
            {
                _pendingDeferredSaveSettings = null;
                _pendingDeferredSavePath = null;
                _deferredSaveTimer?.Change(Timeout.Infinite, Timeout.Infinite);
                WriteSettingsFile(
                    AppPaths.SettingsFilePath,
                    SerializeSettings(settings));
            }
        }

        public static void RequestDeferredSave(IronworksSettings settings)
        {
            if (IsAutoSaveSuppressed)
            {
                return;
            }

            lock (SettingsFileLock)
            {
                EnqueuePendingSave(settings);
                _deferredSaveTimer ??= new Timer(OnDeferredSaveTimerTick, null, Timeout.Infinite, Timeout.Infinite);
                _deferredSaveTimer.Change(DeferredSaveDebounce, Timeout.InfiniteTimeSpan);
            }
        }

        internal static void EnqueuePendingSave(IronworksSettings settings)
        {
            lock (SettingsFileLock)
            {
                _pendingDeferredSaveSettings = settings;
                _pendingDeferredSavePath = null;
            }
        }

        public static void FlushPendingSave()
        {
            FlushPendingSaveCore(AppPaths.SettingsFilePath);
        }

        internal static void FlushPendingSave(string settingsFilePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(settingsFilePath);
            FlushPendingSaveCore(settingsFilePath);
        }

        internal static void FlushPendingSaveFromTimer()
        {
            FlushPendingSaveCore(explicitSettingsFilePath: null);
        }

        private static void FlushPendingSaveCore(string? explicitSettingsFilePath)
        {
            lock (SettingsFileLock)
            {
                _deferredSaveTimer?.Change(Timeout.Infinite, Timeout.Infinite);
                var pending = _pendingDeferredSaveSettings;
                var targetPath = explicitSettingsFilePath ?? _pendingDeferredSavePath ?? AppPaths.SettingsFilePath;
                _pendingDeferredSaveSettings = null;
                _pendingDeferredSavePath = null;
                if (pending == null)
                {
                    return;
                }

                try
                {
                    WriteSettingsFile(
                        targetPath,
                        SerializeSettings(pending));
                    _deferredSaveFailureCount = 0;
                }
                catch (Exception ex)
                {
                    _deferredSaveFailureCount++;
                    if (_deferredSaveFailureCount <= MaxDeferredSaveRetries)
                    {
                        // Keep the change and its target path together; a newer request wins if one arrived.
                        Log.Warning(
                            ex,
                            "Failed to flush pending settings save (attempt {Attempt}); retrying in {RetryDelay}.",
                            _deferredSaveFailureCount,
                            DeferredSaveRetryDelay);
                        if (_pendingDeferredSaveSettings == null)
                        {
                            _pendingDeferredSaveSettings = pending;
                            _pendingDeferredSavePath = targetPath;
                        }
                        _deferredSaveTimer?.Change(DeferredSaveRetryDelay, Timeout.InfiniteTimeSpan);
                    }
                    else
                    {
                        Log.Error(
                            ex,
                            "Failed to flush pending settings save after {Attempts} attempts; the change will be saved with the next settings change.",
                            _deferredSaveFailureCount);
                        _deferredSaveFailureCount = 0;
                    }
                }
            }
        }

        private static void OnDeferredSaveTimerTick(object? state)
        {
            // Serialize on the UI thread: settings objects are mutated there, so serializing them from the
            // timer thread can observe a collection mid-change and fail or write a torn snapshot.
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.HasShutdownStarted && !dispatcher.CheckAccess())
            {
                try
                {
                    dispatcher.BeginInvoke(
                        System.Windows.Threading.DispatcherPriority.Background,
                        new Action(FlushPendingSaveFromTimer));
                    return;
                }
                catch (Exception ex)
                {
                    Log.Debug(ex, "Failed to marshal deferred settings save to the UI thread; saving on the timer thread.");
                }
            }

            FlushPendingSaveFromTimer();
        }

        internal static void RepairLegacyV1SettingsSnapshotForBeta2(IronworksSettings settings)
        {
            lock (SettingsFileLock)
            {
                WriteSettingsFile(
                    AppPaths.LegacySettingsFilePath,
                    SerializeLegacyV1Settings(settings));
            }
        }

        internal static IronworksSettings DeserializeSettings(string settingsYaml)
        {
            var normalized = NormalizeLegacySettingsYaml(settingsYaml);
            normalized = ExpandLegacyYamlAnchors(normalized);
            var settings = SettingsDeserializer.Deserialize<IronworksSettings>(normalized);
            if (settings.TranslatorSettings != null)
            {
                settings.TranslatorSettings.HasExplicitAnyderModelTier = ExplicitAnyderModelTierRegex.IsMatch(normalized);
                MigrateLegacyAnyderModelTier(settings.TranslatorSettings);
            }

            return settings;
        }

        private static string ExpandLegacyYamlAnchors(string yaml)
        {
            if (string.IsNullOrWhiteSpace(yaml)
                || (!yaml.Contains("&o", StringComparison.Ordinal) && !yaml.Contains("*o", StringComparison.Ordinal)))
            {
                return yaml;
            }

            var stream = new YamlStream();
            using (var reader = new StringReader(yaml))
            {
                stream.Load(reader);
            }

            if (stream.Documents.Count == 0)
            {
                return yaml;
            }

            if (stream.Documents[0].RootNode is YamlMappingNode root
                && root.Children.TryGetValue(new YamlScalarNode("channel_settings"), out var channelNode)
                && channelNode is YamlMappingNode channelMap)
            {
                // Pre-931b3db settings files serialized chat_channels with &oN anchors
                // referenced by echo: *o0 etc. Removing chat_channels after YamlStream
                // has resolved every alias and saving with assignAnchors: false inlines
                // every channel mapping cleanly.
                channelMap.Children.Remove(new YamlScalarNode("chat_channels"));
            }

            ClearAnchorsRecursive(stream.Documents[0].RootNode);

            using var writer = new StringWriter();
            stream.Save(writer, assignAnchors: false);
            return writer.ToString();
        }

        private static void ClearAnchorsRecursive(YamlNode node)
        {
            node.Anchor = AnchorName.Empty;
            switch (node)
            {
                case YamlMappingNode map:
                    foreach (var entry in map.Children)
                    {
                        ClearAnchorsRecursive(entry.Key);
                        ClearAnchorsRecursive(entry.Value);
                    }
                    break;
                case YamlSequenceNode seq:
                    foreach (var child in seq.Children)
                    {
                        ClearAnchorsRecursive(child);
                    }
                    break;
            }
        }

        internal static string SerializeSettings(IronworksSettings settings)
        {
            lock (SettingsFileLock)
            {
                return SettingsSerializer.Serialize(settings);
            }
        }

        internal static string SerializeLegacyV1Settings(IronworksSettings settings)
        {
            lock (SettingsFileLock)
            {
                var translatorSettings = settings.TranslatorSettings;
                var previousLegacySize = translatorSettings?.LegacyMiLMMTModelSize;
                if (translatorSettings != null && previousLegacySize == null)
                {
                    translatorSettings.LegacyMiLMMTModelSize =
                        AnyderModelProfiles.MapTierToLegacyModelSize(translatorSettings.AnyderModelTier);
                }

                try
                {
                    return LegacyV1SettingsSerializer.Serialize(settings);
                }
                finally
                {
                    if (translatorSettings != null)
                    {
                        translatorSettings.LegacyMiLMMTModelSize = previousLegacySize;
                    }
                }
            }
        }

        public static bool IsSettingsFileInValid(IronworksSettings settings)
        {
            if (settings == null ||
                settings.UiSettings == null ||
                settings.ChatUiSettings == null ||
                settings.TranslatorSettings == null ||
                settings.ChannelSettings == null)
            {
                return true;
            }

            if (settings.ChatUiSettings.Font == null)
            {
                return true;
            }

            NormalizeSettings(settings);
            ChatUISettings.CheckSpecificFontExists(settings.ChatUiSettings, settings.ChatUiSettings.Font);

            return false;
        }

        internal static string NormalizeLegacySettingsYaml(string settingsYaml)
        {
            var normalized = settingsYaml
                .Replace("MiLLMT_1B_Q4_K_M", nameof(TranslatorEngine.Anyder))
                .Replace("Ironworks_Ja_Ko", nameof(TranslatorEngine.Anyder))
                .Replace("Ironworks Ja→Ko (사용 금지)", nameof(TranslatorEngine.Anyder))
                .Replace("MiLLMT_", "MiLMMT_");

            return LegacyLocalEngineLineRegex.Replace(
                normalized,
                $"$1{nameof(TranslatorEngine.Anyder)}$2");
        }

        private static void WriteSettingsFile(string filePath, string contents)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            var tempPath = $"{filePath}.{Guid.NewGuid():N}.tmp";

            try
            {
                File.WriteAllText(tempPath, contents);
                File.Move(tempPath, filePath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
        }

        internal static void NormalizeSettings(IronworksSettings settings)
        {
            NormalizeSettings(settings, LocalModelDevicePrioritySelector.GetDefaultPriority());
        }

        internal static void NormalizeSettings(
            IronworksSettings settings,
            LocalModelDevicePriority? recommendedDevicePriority)
        {
            var chatUiSettings = settings.ChatUiSettings!;
            var translatorSettings = settings.TranslatorSettings!;

            chatUiSettings.WindowOpacity = NormalizeOpacity(chatUiSettings.WindowOpacity, 1.0);
            chatUiSettings.ChatWindowOpacity = NormalizeOpacity(chatUiSettings.ChatWindowOpacity, chatUiSettings.WindowOpacity);
            chatUiSettings.DialogueWindowOpacity = NormalizeOpacity(chatUiSettings.DialogueWindowOpacity, chatUiSettings.WindowOpacity);

            translatorSettings.DeeplApiKeys ??= [];
            if (!Enum.IsDefined(translatorSettings.ComposeSourceLanguage))
                translatorSettings.ComposeSourceLanguage = TranslationLanguageCode.Korean;
            if (!Enum.IsDefined(translatorSettings.ComposeTargetLanguage))
                translatorSettings.ComposeTargetLanguage = TranslationLanguageCode.Japanese;
            NormalizeTranslatorEngine(translatorSettings);
            NormalizeAnyderModelTier(translatorSettings);
            NormalizeLocalModelDevicePriority(settings.TranslatorSettings!, recommendedDevicePriority);
        }

        private static void NormalizeTranslatorEngine(TranslatorSettings translatorSettings)
        {
            if (!Enum.IsDefined(typeof(TranslatorEngine), translatorSettings.TranslatorEngine))
            {
                Log.Warning(
                    "Unknown translator engine value {TranslatorEngine}. Falling back to Papago.",
                    translatorSettings.TranslatorEngine);
                translatorSettings.TranslatorEngine = TranslatorEngine.Papago;
            }
        }

        private static void NormalizeLocalModelDevicePriority(
            TranslatorSettings translatorSettings,
            LocalModelDevicePriority? recommendedDevicePriority)
        {
            var resolvedPriority = LocalModelDevicePrioritySelector.ResolveStartupPriority(
                translatorSettings.LocalModelDevicePriority,
                translatorSettings.LocalModelDevicePriorityUserSelected,
                recommendedDevicePriority);

            if (translatorSettings.LocalModelDevicePriority == resolvedPriority)
            {
                return;
            }

            Log.Information(
                "LocalModelDevicePriority normalized from {PreviousPriority} to {ResolvedPriority}.",
                translatorSettings.LocalModelDevicePriority,
                resolvedPriority);
            translatorSettings.LocalModelDevicePriority = resolvedPriority;
        }

        private static void MigrateLegacyAnyderModelTier(TranslatorSettings translatorSettings)
        {
            if (translatorSettings.LegacyMiLMMTModelSize is { } legacySize)
            {
                if (!translatorSettings.HasExplicitAnyderModelTier)
                {
                    var mappedTier = AnyderModelProfiles.MapLegacyModelSizeToTier(legacySize);
                    Log.Information(
                        "Migrated legacy local model size {LegacyModelSize} to Anyder tier {AnyderTier}.",
                        legacySize,
                        mappedTier);
                    translatorSettings.AnyderModelTier = mappedTier;
                    translatorSettings.HasExplicitAnyderModelTier = true;
                }

                translatorSettings.LegacyMiLMMTModelSize = null;
            }
        }

        private static void NormalizeAnyderModelTier(TranslatorSettings translatorSettings)
        {
            MigrateLegacyAnyderModelTier(translatorSettings);

            if (AnyderModelProfiles.IsSupported(translatorSettings.AnyderModelTier))
            {
                return;
            }

            var normalizedTier = AnyderModelProfiles.NormalizeTier(translatorSettings.AnyderModelTier);
            Log.Information(
                "Anyder model tier normalized from {PreviousTier} to {ResolvedTier}.",
                translatorSettings.AnyderModelTier,
                normalizedTier);
            translatorSettings.AnyderModelTier = normalizedTier;
        }

        internal static double NormalizeOpacity(double value, double fallback)
        {
            if (double.IsNaN(value) || value < 0.0 || value > 1.0)
            {
                return fallback;
            }

            return value;
        }
    }
}
