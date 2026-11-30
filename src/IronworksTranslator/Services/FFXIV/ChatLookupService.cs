using IronworksTranslator.Models;
using IronworksTranslator.Models.Enums;
using IronworksTranslator.Utils;
using IronworksTranslator.Utils.Aspect;
using IronworksTranslator.ViewModels.Pages;
using Microsoft.Extensions.Hosting;
using Serilog;
using Sharlayan;
using Sharlayan.Enums;
using Sharlayan.Models;
using Sharlayan.Models.ReadResults;
using Sharlayan.Models.Resources;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace IronworksTranslator.Services.FFXIV
{
    public class ChatLookupService : IHostedService, IDisposable
    {
        public bool Attached { get; private set; }
        public static MemoryHandler? CurrentMemoryHandler { get; private set; }
        public int GameProcessID { get; private set; }

        private Timer? chatTimer;
        private Timer? dialogueTimer;
        // Chat polling interval: 250ms provides good responsiveness without excessive CPU usage
        private const int period = 250;
        // Dialogue polling interval: 200ms for faster dialogue detection
        private const int dPeriod = 200;
        private static readonly Uri HermesV2LatestUri = new("https://hermes.sapphosound.com/v2/latest.json");

        // For chatlog you must locally store previous array offsets and indexes in order to pull the correct log from the last time you read it.
        private int _previousArrayIndex = 0;
        private int _previousOffset = 0;

        private readonly object _lifecycleLock = new();
        private readonly object _timerLock = new();
        private readonly TalkObservationTracker _talkObservationTracker = new();
        private int _chatTickRunning;
        private int _dialogueTickRunning;
        private int _disposed;
        private bool _hostStarted;
        private bool _chatLogUnavailableLogged;
        private bool _talkUnavailableLogged;
        private bool _resourceDiagnosticsLogged;

        public ChatLookupService()
        {
            AttachGame();
            NotifyDashboardAttachedState(Attached);
        }

        public void Initialize()
        {
            lock (_lifecycleLock)
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    return;
                }

                DestructLocked();
                AttachGameLocked();
                if (Attached)
                {
                    StartAsync(CancellationToken.None);
                }
                else
                {
                    NotifyDashboardAttachedState(false);
                }
            }
        }

        public void Destruct()
        {
            lock (_lifecycleLock)
            {
                DestructLocked();
            }
        }

        private void DestructLocked()
        {
            _talkObservationTracker.Reset();
            if (!Attached)
            {
                return;
            }

            StopAsync(CancellationToken.None);
            WaitForActivePollingTicksToDrain();

            DetachMemoryHandlerEvents();
            var handler = CurrentMemoryHandler;
            if (GameProcessID <= 0 || !SharlayanMemoryManager.Instance.RemoveHandler(GameProcessID))
            {
                handler?.Dispose();
            }

            CurrentMemoryHandler = null;
            GameProcessID = 0;
            Attached = false;
            NotifyDashboardAttachedState(false);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            GC.SuppressFinalize(this);
            lock (_lifecycleLock)
            {
                DestructLocked();
                lock (_timerLock)
                {
                    chatTimer?.Dispose();
                    chatTimer = null;
                    dialogueTimer?.Dispose();
                    dialogueTimer = null;
                }
            }
        }

        private void WaitForActivePollingTicksToDrain()
        {
            SpinWait.SpinUntil(
                () => Volatile.Read(ref _chatTickRunning) == 0 && Volatile.Read(ref _dialogueTickRunning) == 0,
                TimeSpan.FromSeconds(2));
        }

        private static void NotifyDashboardAttachedState(bool attached)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted)
            {
                return;
            }

            void Apply()
            {
                var dashboard = App.GetService<DashboardViewModel>();
                if (dashboard == null)
                {
                    return;
                }

                dashboard.IsTranslatorActive = attached;
                dashboard.InitTranslatorToggle();
            }

            if (dispatcher.CheckAccess())
            {
                Apply();
            }
            else
            {
                dispatcher.BeginInvoke((Action)Apply);
            }
        }

        public Task StartAsync(CancellationToken stoppingToken)
        {
            if (Attached)
            {
                lock (_timerLock)
                {
                    _hostStarted = true;
                    EnsureDialogueTimerStartedIfReady();
                    EnsureChatTimerStartedIfReady();
                }
            }

            return Task.CompletedTask;
        }

#pragma warning disable CS8602
        private void UpdateChat(object? state)
        {
            if (Volatile.Read(ref _disposed) != 0 || Interlocked.CompareExchange(ref _chatTickRunning, 1, 0) != 0)
            {
                return;
            }

            var processLost = false;
            try
            {
                var handler = CurrentMemoryHandler;
                if (handler?.Reader.CanGetChatLog() != true)
                {
                    LogChatLogNotReady();
                    return;
                }

                ChatLogResult readResult = handler.Reader.GetChatLog(_previousArrayIndex, _previousOffset);
                _previousArrayIndex = readResult.PreviousArrayIndex;
                _previousOffset = readResult.PreviousOffset;
                if (!readResult.ChatLogItems.IsEmpty)
                {
                    foreach (var item in readResult.ChatLogItems)
                    {
                        if (!int.TryParse(item.Code, System.Globalization.NumberStyles.HexNumber, null, out var intCode))
                        {
                            Log.Warning("Failed to parse chat code: {Code}", item.Code);
                            continue;
                        }

                        ChatCode code = (ChatCode)intCode;
                        if ((int)code < 0x9F || code == ChatCode.BossQuotes) // Skips battle log except bossquotes
                        {
                            Log.Debug(
                                "Enqueuing chat item. Code: {Code}, Length: {Length}",
                                item.Code,
                                item.Message?.Length ?? 0);
                            // TryAdd with timeout to prevent blocking if queue is full
                            if (!ChatQueue.q.TryAdd(item, 100))
                            {
                                Log.Warning("Chat queue is full, dropping message. Code: {Code}", item.Code);
                            }
                        }
                    }
                }
            }
            catch (System.ComponentModel.Win32Exception)
            {
                Log.Information("Process lost while polling chat log.");
                processLost = true;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error in UpdateChat timer callback");
            }
            finally
            {
                Interlocked.Exchange(ref _chatTickRunning, 0);
            }

            if (processLost)
            {
                _ = Task.Run(Destruct);
            }
        }

        private void UpdateDialogue(object? state)
        {
            if (Volatile.Read(ref _disposed) != 0 || Interlocked.CompareExchange(ref _dialogueTickRunning, 1, 0) != 0)
            {
                return;
            }

            var processLost = false;
            try
            {
                var handler = CurrentMemoryHandler;
                if (handler == null)
                {
                    LogTalkNotReady();
                    return;
                }

                _talkUnavailableLogged = false;
                PollStandardTalk(handler);
                PollBattleTalk(handler);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                Log.Information("Process lost");
                processLost = true;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error in UpdateDialogue timer callback");
            }
            finally
            {
                Interlocked.Exchange(ref _dialogueTickRunning, 0);
            }

            if (processLost)
            {
                _ = Task.Run(Destruct);
            }
        }

        private void PollStandardTalk(MemoryHandler handler)
        {
            if (!handler.Reader.CanGetCurrentTalk())
            {
                return;
            }

            try
            {
                TalkResult talk = handler.Reader.GetCurrentTalk();
                if (!_talkObservationTracker.ShouldEnqueue(talk))
                {
                    return;
                }

                EnqueueDialogue(DialogueKind.StandardTalk, talk.Name, talk.Text);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "StandardTalk polling failed; other dialogue sources will continue.");
            }
        }

        private void PollBattleTalk(MemoryHandler handler)
        {
            if (!handler.Reader.CanGetBattleTalk())
            {
                return;
            }

            try
            {
                BattleTalkResult battleTalk = handler.Reader.GetBattleTalk();
                if (!_talkObservationTracker.ShouldEnqueue(battleTalk))
                {
                    return;
                }

                EnqueueDialogue(
                    DialogueKind.BattleTalk,
                    battleTalk.Name,
                    battleTalk.Text,
                    battleTalk.Sequence);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "BattleTalk polling failed; other dialogue sources will continue.");
            }
        }

        private static void EnqueueDialogue(
            DialogueKind kind,
            string? speaker,
            string text,
            long? sequence = null)
        {
            var sanitizedSpeaker = FfxivTextSanitizer.SanitizeSpeaker(speaker);
            var sanitizedText = FfxivTextSanitizer.SanitizeDialogueText(text);
            if (string.IsNullOrWhiteSpace(sanitizedText))
            {
                return;
            }

            var dialogueEntry = new DialogueEntry(kind, sanitizedSpeaker, sanitizedText);
            ChatQueue.EnqueueDialogue(dialogueEntry);
            Log.Debug(
                "Enqueued dialogue observation. Kind: {DialogueKind}, Sequence: {Sequence}, " +
                "Speaker length: {SpeakerLength}, Text length: {TextLength}",
                kind,
                sequence,
                dialogueEntry.Speaker.Length,
                dialogueEntry.Text.Length);
        }

        [TraceMethod]
        public void AttachGame()
        {
            lock (_lifecycleLock)
            {
                AttachGameLocked();
            }
        }

        private void AttachGameLocked()
        {
            string processName = "ffxiv_dx11";
            var allProcesses = Process.GetProcessesByName(processName);
            Process? selectedProcess = null;

            foreach (var candidate in allProcesses)
            {
                if (selectedProcess == null && IsGlobalFfxivProcess(candidate))
                {
                    selectedProcess = candidate;
                }
                else
                {
                    candidate.Dispose();
                }
            }

            if (selectedProcess != null)
            {
                GameLanguage gameLanguage = GameLanguage.English;
                ProcessModel processModel = new()
                {
                    Process = selectedProcess
                };
                GameProcessID = selectedProcess.Id;

                var configuration = new SharlayanConfiguration
                {
                    ProcessModel = processModel,
                    GameLanguage = gameLanguage,
                    ResourceMode = ResourceMode.RemotePreferred,
                    HermesV2LatestUri = HermesV2LatestUri,
                    ResourceCacheDirectory = AppPaths.SharlayanCacheDirectory
                };
                _previousArrayIndex = 0;
                _previousOffset = 0;
                _chatLogUnavailableLogged = false;
                _talkUnavailableLogged = false;
                _resourceDiagnosticsLogged = false;
                _talkObservationTracker.Reset();

                CurrentMemoryHandler = SharlayanMemoryManager.Instance.AddHandler(configuration);
                CurrentMemoryHandler.OnMemoryLocationsFound += OnMemoryLocationsFound;
                _ = ObserveResourceInitializationAsync(CurrentMemoryHandler);

                Log.Information(
                    "Attached {ProcessName}.exe ({GameLanguage}). Sharlayan cache: {CacheDirectory}",
                    processName,
                    gameLanguage,
                    AppPaths.SharlayanCacheDirectory);
                Attached = true;
            }
            else
            {
                Log.Error("Couldn't find FFXIV process.");
                Attached = false;
                MessageBox.Show(Localizer.GetString("dashboard.game.not_found"));
            }
        }

        private static bool IsGlobalFfxivProcess(Process process)
        {
            try
            {
                var executablePath = process.MainModule?.FileName;
                return IsGlobalFfxivExecutablePath(executablePath, System.IO.File.Exists);
            }
            catch
            {
                return false;
            }
        }

        internal static bool IsGlobalFfxivExecutablePath(string? executablePath, Func<string, bool> fileExists)
        {
            if (string.IsNullOrWhiteSpace(executablePath))
            {
                return false;
            }

            var gameDir = System.IO.Path.GetDirectoryName(executablePath);
            if (string.IsNullOrWhiteSpace(gameDir))
            {
                return false;
            }

            var rootDir = System.IO.Directory.GetParent(gameDir)?.FullName;
            if (string.IsNullOrWhiteSpace(rootDir))
            {
                return false;
            }

            var bootExePath = System.IO.Path.Combine(rootDir, "boot", "ffxivboot.exe");
            return fileExists(bootExePath);
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            lock (_timerLock)
            {
                _hostStarted = false;
                chatTimer?.Change(Timeout.Infinite, 0);
                dialogueTimer?.Change(Timeout.Infinite, 0);
            }

            return Task.CompletedTask;
        }

        private void EnsureChatTimerStartedIfReady()
        {
            var handler = CurrentMemoryHandler;
            if (handler?.Reader.CanGetChatLog() != true)
            {
                LogChatLogNotReady();
                return;
            }

            _chatLogUnavailableLogged = false;
            if (chatTimer == null)
            {
                chatTimer = new Timer(UpdateChat, null, 0, period);
                Log.Information("Chat log polling started.");
            }
            else
            {// Resume
                chatTimer.Change(0, period);
            }
        }

        private void EnsureDialogueTimerStartedIfReady()
        {
            var handler = CurrentMemoryHandler;
            if (handler == null
                || !HasAnyDialogueCapability(
                    handler.Reader.CanGetCurrentTalk(),
                    handler.Reader.CanGetBattleTalk()))
            {
                LogTalkNotReady();
                return;
            }

            _talkUnavailableLogged = false;
            if (dialogueTimer == null)
            {
                dialogueTimer = new Timer(UpdateDialogue, null, 0, dPeriod);
                Log.Information("Talk polling started.");
            }
            else
            {
                dialogueTimer.Change(0, dPeriod);
            }
        }

        internal static bool HasAnyDialogueCapability(
            bool standardTalk,
            bool battleTalk)
        {
            return standardTalk || battleTalk;
        }

        private void OnMemoryLocationsFound(
            object sender,
            ConcurrentDictionary<string, MemoryLocation> memoryLocations,
            long processingTime)
        {
            if (sender is not MemoryHandler handler || !ReferenceEquals(handler, CurrentMemoryHandler))
            {
                return;
            }

            LogResourceDiagnosticsOnce(handler);
            var hasChatLog = memoryLocations.ContainsKey(Signatures.CHATLOG_KEY);
            var hasTalk = handler.Reader.CanGetCurrentTalk();
            var hasBattleTalk = handler.Reader.CanGetBattleTalk();
            Log.Information(
                "Sharlayan memory locations resolved in {ProcessingTime} ms. CHATLOG: {HasChatLog}, " +
                "StandardTalk: {HasTalk}, BattleTalk: {HasBattleTalk}",
                processingTime,
                hasChatLog,
                hasTalk,
                hasBattleTalk);

            lock (_timerLock)
            {
                if (_hostStarted)
                {
                    EnsureChatTimerStartedIfReady();
                    EnsureDialogueTimerStartedIfReady();
                }
            }
        }

        private async Task ObserveResourceInitializationAsync(MemoryHandler handler)
        {
            try
            {
                await handler.InitializationTask.ConfigureAwait(false);
                if (ReferenceEquals(handler, CurrentMemoryHandler))
                {
                    LogResourceDiagnosticsOnce(handler);
                    lock (_timerLock)
                    {
                        if (_hostStarted)
                        {
                            EnsureChatTimerStartedIfReady();
                            EnsureDialogueTimerStartedIfReady();
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                Log.Debug("Sharlayan Hermes v2 resource initialization was canceled.");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Sharlayan Hermes v2 resource initialization failed.");
            }
        }

        private void LogResourceDiagnosticsOnce(MemoryHandler handler)
        {
            ResourceInfo? resourceInfo = handler.ResourceInfo;
            if (resourceInfo == null)
            {
                return;
            }

            lock (_timerLock)
            {
                if (_resourceDiagnosticsLogged)
                {
                    return;
                }

                _resourceDiagnosticsLogged = true;
            }

            Log.Information(
                "Sharlayan Hermes v2 resource selected. Source: {ResourceSource}, Revision: {ResourceRevision}, " +
                "FCS commit: {FcsCommit}, Generator commit: {GeneratorCommit}, Validation: {ValidationStatus}, " +
                "Resolved locations: {ResolvedLocationCount}, Fallback: {FallbackReason}",
                resourceInfo.Source,
                resourceInfo.ResourceRevision,
                resourceInfo.FcsCommit,
                resourceInfo.GeneratorCommit,
                resourceInfo.ValidationStatus,
                resourceInfo.ResolvedLocationCount,
                resourceInfo.FallbackReason);
        }

        private void DetachMemoryHandlerEvents()
        {
            if (CurrentMemoryHandler != null)
            {
                CurrentMemoryHandler.OnMemoryLocationsFound -= OnMemoryLocationsFound;
            }
        }

        private void LogChatLogNotReady()
        {
            if (_chatLogUnavailableLogged)
            {
                return;
            }

            _chatLogUnavailableLogged = true;
            Log.Information("Waiting for Sharlayan CHATLOG memory location before starting chat polling.");
        }

        private void LogTalkNotReady()
        {
            if (_talkUnavailableLogged)
            {
                return;
            }

            _talkUnavailableLogged = true;
            Log.Information("Waiting for Sharlayan Talk memory locations before starting dialogue polling.");
        }
#pragma warning restore CS8602
    }
}
