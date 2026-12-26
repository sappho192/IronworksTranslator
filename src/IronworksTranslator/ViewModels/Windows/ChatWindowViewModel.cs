using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.Mvvm.Messaging.Messages;
using IronworksTranslator.Helpers.Extensions;
using IronworksTranslator.Models;
using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Settings;
using IronworksTranslator.Models.Translator;
using IronworksTranslator.Services;
using IronworksTranslator.Services.FFXIV;
using IronworksTranslator.Utils;
using IronworksTranslator.Utils.Aspect;
using IronworksTranslator.Utils.Translator;
using IronworksTranslator.ViewModels.Dialogs;
using IronworksTranslator.ViewModels.Pages;
using IronworksTranslator.Views.Windows;
using Serilog;
using Sharlayan.Core;
using System.Collections.Frozen;
using System.Text;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using MenuItem = Wpf.Ui.Controls.MenuItem;

namespace IronworksTranslator.ViewModels.Windows
{
    public partial class ChatWindowViewModel : ObservableRecipient, IDisposable
    {
#pragma warning disable CS8602
        [ObservableProperty]
        private bool _isDraggable = IronworksSettings.Instance.ChatUiSettings.IsDraggable;
        [ObservableProperty]
        private double _chatWindowOpacity = IronworksSettings.Instance.ChatUiSettings.ChatWindowOpacity;
        [ObservableProperty]
        private double _width = IronworksSettings.Instance.UiSettings.ChatWindowWidth;
        [ObservableProperty]
        private double _height = IronworksSettings.Instance.UiSettings.ChatWindowHeight;
#pragma warning restore CS8602
        public FlowDocument ChatDocument { get; }

        private readonly Random random = new();
        private readonly FontWeight[] fontWeights = [
                FontWeights.Bold, FontWeights.Regular
            ];

        private readonly DispatcherTimer chatboxTimer;
        private readonly TranslationReportService _reportService;
        private readonly ITranslationDispatcher _translationDispatcher;

        // Semaphore to ensure messages are processed in strict FIFO order
        private readonly SemaphoreSlim _translationSemaphore = new(1, 1);
        private const int MaxChatMicroBatchSize = MiLMMTInferenceSession.MaxSupportedBatchSequences;
        private int _disposed;

#if DEBUG
        private const bool IsRetranslateUiEnabled = true;
#else
        private const bool IsRetranslateUiEnabled = false;
#endif

        public ChatWindowViewModel(
            TranslationReportService reportService,
            ITranslationDispatcher translationDispatcher)
        {
            _reportService = reportService;
            _translationDispatcher = translationDispatcher;
            ChatDocument = new FlowDocument();
            Messenger.Register<PropertyChangedMessage<double>>(this, OnDoubleMessage);

            const int period = 250;
            chatboxTimer = new DispatcherTimer(DispatcherPriority.Background, Application.Current.Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(period)
            };
            chatboxTimer.Tick += UpdateChatbox;
            chatboxTimer.Start();
            Log.Debug($"New RefreshChatbox timer with period {period}ms");
        }

        private void OnDoubleMessage(object recipient, PropertyChangedMessage<double> message)
        {
            switch (message.PropertyName)
            {
                case nameof(SettingsViewModel.ChatWindowOpacity):
                    ChatWindowOpacity = message.NewValue;
                    break;
            }
        }

#pragma warning disable CS8602
        private void UpdateChatbox(object? sender, EventArgs e)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            if (!_translationSemaphore.Wait(0))
            {
                // Preserve FIFO delivery: queued messages must not supersede the
                // translation already in progress.
                return;
            }

            if (!ChatQueue.q.TryTake(out var chat))
            {
                _translationSemaphore.Release();
                return;
            }

            _ = Task.Run(() => ProcessPendingChatsAsync(chat));
        }

        internal static async Task InvokeOnUiThreadAsync(Action action)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted)
            {
                return;
            }

            if (dispatcher.CheckAccess())
            {
                action();
                return;
            }

            try
            {
                await dispatcher.InvokeAsync(action);
            }
            catch (TaskCanceledException)
            {
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            Messenger.UnregisterAll(this);
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.HasShutdownStarted)
            {
                if (dispatcher.CheckAccess())
                {
                    chatboxTimer.Stop();
                    chatboxTimer.Tick -= UpdateChatbox;
                }
                else
                {
                    dispatcher.BeginInvoke(() =>
                    {
                        chatboxTimer.Stop();
                        chatboxTimer.Tick -= UpdateChatbox;
                    });
                }
            }
        }

        private sealed record PreparedChatItem(
            ChatChannel Channel,
            string Author,
            TranslationText Text,
            ClientLanguage SourceLanguage,
            bool IsDialogueWindowItem,
            bool NeedsTranslation);

        private async Task ProcessPendingChatsAsync(ChatLogItem firstChat)
        {
            try
            {
                var current = firstChat;
                while (Volatile.Read(ref _disposed) == 0)
                {
                    var engine = IronworksSettings.Instance.TranslatorSettings.TranslatorEngine;
                    if (engine == TranslatorEngine.Anyder && MaxChatMicroBatchSize > 1)
                    {
                        var burst = new List<ChatLogItem>(MaxChatMicroBatchSize) { current };
                        while (burst.Count < MaxChatMicroBatchSize && ChatQueue.q.TryTake(out var next))
                        {
                            burst.Add(next);
                        }

                        if (burst.Count == 1)
                        {
                            await ProcessSingleChatAsync(burst[0]);
                        }
                        else
                        {
                            await ProcessChatBatchAsync(burst, engine);
                        }
                    }
                    else
                    {
                        await ProcessSingleChatAsync(current);
                    }

                    if (!ChatQueue.q.TryTake(out current))
                    {
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error while draining pending chat messages");
            }
            finally
            {
                _translationSemaphore.Release();
            }
        }

        private async Task ProcessChatBatchAsync(IReadOnlyList<ChatLogItem> chats, TranslatorEngine engine)
        {
            var prepared = new List<PreparedChatItem>(chats.Count);
            var targetLanguage = IronworksSettings.Instance.TranslatorSettings.ClientLanguage;

            // Each chat is isolated like ProcessSingleChatAsync: one failing item must not drop the rest of the burst.
            for (var i = 0; i < chats.Count; i++)
            {
                PreparedChatItem? item;
                try
                {
                    item = TryPrepareChatItem(chats[i], targetLanguage);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Error while preparing chat message in micro-batch");
                    continue;
                }

                if (item == null)
                {
                    continue;
                }

                prepared.Add(item);
            }

            await TranslatePendingBatchAsync(
                prepared.Where(item => item.NeedsTranslation).Select(item => item.Text),
                engine, requests => _translationDispatcher.TranslateBatchAsync(requests, engine))
                .ConfigureAwait(false);

            for (var i = 0; i < prepared.Count; i++)
            {
                var item = prepared[i];
                try
                {
                    await DeliverPreparedChatItemAsync(item);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Error while displaying chat message from micro-batch");
                }
            }
        }

        internal static async Task TranslatePendingBatchAsync(
            IEnumerable<TranslationText> pending, TranslatorEngine engine,
            Func<IReadOnlyList<TranslationBatchRequest>, Task<IReadOnlyList<string>>> translate)
        {
            var items = pending.Where(text => TranslationDispatcher.ShouldDispatch(
                engine, text.SourceLanguage, text.TargetLanguage)).ToArray();
            if (items.Length == 0)
                return;

            var modelProfile = AnyderModelProfiles.GetEffectiveProfileForEngine(engine);
            var requests = items.Select(text => new TranslationBatchRequest(
                text.OriginalText, text.SourceLanguage, text.TargetLanguage, text.TranslationKind,
                text.OriginalSpeaker)).ToArray();
            try
            {
                var translated = await translate(requests).ConfigureAwait(false);
                for (var i = 0; i < items.Length && i < translated.Count; i++)
                {
                    items[i].TranslatedText = translated[i];
                    PopulateTranslationMetadata(items[i], engine, modelProfile);
                }
            }
            catch (Exception ex)
            {
                // Show the burst untranslated instead of losing every message in it.
                Log.Error(ex, "Error while translating chat micro-batch ({Count} items); showing original text.", items.Length);
            }
        }

        private async Task DeliverPreparedChatItemAsync(PreparedChatItem item)
        {
            if (item.IsDialogueWindowItem)
            {
                item.Text.Author = await TranslateDialogueSpeakerAsync(
                    item.Text.Author,
                    item.SourceLanguage,
                    CancellationToken.None);
                var dialogueEntry = CreateDialogueEntry(item.Text);
                await InvokeOnUiThreadAsync(() =>
                {
                    App.GetService<DialogueWindow>()?.PushDialogueTextBox(dialogueEntry, item.Text);
                });
                return;
            }

            await InvokeOnUiThreadAsync(() =>
            {
                if (string.IsNullOrEmpty(item.Author))
                {
                    AddMessage(item.Text, item.Channel);
                }
                else
                {
                    AddMessage(item.Text, item.Channel, item.Author);
                }

                Diet();
            });
        }

        private PreparedChatItem? TryPrepareChatItem(ChatLogItem chat, ClientLanguage targetLanguage)
        {
            Log.Information($"Dequeued {chat.Line}");

            if (!int.TryParse(chat.Code, System.Globalization.NumberStyles.HexNumber, null, out var intCode))
            {
                Log.Warning("Failed to parse chat code: {Code}", chat.Code);
                return null;
            }

            var code = (ChatCode)intCode;
            var channel = IronworksSettings.Instance.ChannelSettings.ChatChannels
                .FirstOrDefault(ch => ch.Code == code && ch.Show);
            if (channel == null)
            {
                return null;
            }

            var (markerDecode, sourceDecode, targetDecode) = chat.Bytes.DecodeAutoTranslateAll(
                channel.MajorLanguage,
                targetLanguage);

            var decodedChat = sourceDecode.DecodedChat;
            var targetChat = targetDecode.DecodedChat;
            var pureAutoTranslate = IsPureAutoTranslateMessage(markerDecode);

            if (IsEmoteMessage(code))
            {
                var emoteBody = GetEmoteBody(chat, decodedChat);
                var sourceLanguage = ResolveEmoteSourceLanguage(emoteBody, channel.MajorLanguage);
                if (pureAutoTranslate)
                {
                    return new PreparedChatItem(
                        channel,
                        string.Empty,
                        CreateResolvedAutoTranslateText(
                            emoteBody,
                            GetEmoteBody(chat, targetChat),
                            sourceLanguage,
                            targetLanguage),
                        sourceLanguage,
                        IsDialogueWindowItem: false,
                        NeedsTranslation: false);
                }

                var text = CreatePendingTranslationText(emoteBody, sourceLanguage, targetLanguage, string.Empty, MiLMMTTranslationKind.Chat);
                return new PreparedChatItem(
                    channel,
                    string.Empty,
                    text,
                    sourceLanguage,
                    IsDialogueWindowItem: false,
                    NeedsTranslation: !IsTargetLanguageText(emoteBody, targetLanguage));
            }

            if (IsSystemMessage(code))
            {
                var sourceLine = FirstNonEmpty(decodedChat.Line, chat.Line);
                var targetLine = FirstNonEmpty(targetChat.Line, sourceLine);
                if (pureAutoTranslate)
                {
                    return new PreparedChatItem(
                        channel,
                        string.Empty,
                        CreateResolvedAutoTranslateText(
                            sourceLine,
                            targetLine,
                            channel.MajorLanguage,
                            targetLanguage),
                        channel.MajorLanguage,
                        IsDialogueWindowItem: false,
                        NeedsTranslation: false);
                }

                var text = CreatePendingTranslationText(sourceLine, channel.MajorLanguage, targetLanguage, string.Empty, MiLMMTTranslationKind.Chat);
                return new PreparedChatItem(
                    channel,
                    string.Empty,
                    text,
                    channel.MajorLanguage,
                    IsDialogueWindowItem: false,
                    NeedsTranslation: !IsTargetLanguageText(sourceLine, targetLanguage));
            }

            var decodedLine = FirstNonEmpty(decodedChat.Line, chat.Line);
            var targetLineForChat = FirstNonEmpty(targetChat.Line, decodedLine);
            var author = FirstNonEmpty(GetAuthorFromLine(decodedLine), decodedChat.PlayerName);
            var sentence = GetBodyFromLine(decodedLine);
            var targetSentence = GetBodyFromLine(targetLineForChat);

            if (!IsDialogueMessage(code))
            {
                if (pureAutoTranslate)
                {
                    return new PreparedChatItem(
                        channel,
                        author,
                        CreateResolvedAutoTranslateText(
                            sentence,
                            targetSentence,
                            channel.MajorLanguage,
                            targetLanguage,
                            author),
                        channel.MajorLanguage,
                        IsDialogueWindowItem: false,
                        NeedsTranslation: false);
                }

                var text = CreatePendingTranslationText(sentence, channel.MajorLanguage, targetLanguage, author, MiLMMTTranslationKind.Chat);
                return new PreparedChatItem(
                    channel,
                    author,
                    text,
                    channel.MajorLanguage,
                    IsDialogueWindowItem: false,
                    NeedsTranslation: !IsTargetLanguageText(sentence, targetLanguage));
            }

            if (IronworksSettings.Instance.TranslatorSettings.DialogueTranslationMethod
                != DialogueTranslationMethod.ChatMessage)
            {
                return null;
            }

            if (pureAutoTranslate)
            {
                return new PreparedChatItem(
                    channel,
                    author,
                    CreateResolvedAutoTranslateText(
                        sentence,
                        targetSentence,
                        channel.MajorLanguage,
                        targetLanguage,
                        author),
                    channel.MajorLanguage,
                    IsDialogueWindowItem: true,
                    NeedsTranslation: false);
            }

            var dialogueText = CreatePendingTranslationText(sentence, channel.MajorLanguage, targetLanguage, author, MiLMMTTranslationKind.Dialogue);
            return new PreparedChatItem(
                channel,
                author,
                dialogueText,
                channel.MajorLanguage,
                IsDialogueWindowItem: true,
                NeedsTranslation: !IsTargetLanguageText(sentence, targetLanguage));
        }

        private static TranslationText CreatePendingTranslationText(
            string originalText,
            ClientLanguage sourceLanguage,
            ClientLanguage targetLanguage,
            string author,
            MiLMMTTranslationKind requestKind)
        {
            return new TranslationText(
                originalText,
                (TranslationLanguageCode)sourceLanguage,
                (TranslationLanguageCode)targetLanguage)
            {
                Author = author,
                OriginalSpeaker = requestKind == MiLMMTTranslationKind.Dialogue ? author : null,
                TranslationKind = requestKind,
            };
        }

        private async Task ProcessSingleChatAsync(ChatLogItem chat)
        {
            try
            {
                Log.Information($"Dequeued {chat.Line}");

                if (!int.TryParse(chat.Code, System.Globalization.NumberStyles.HexNumber, null, out var intCode))
                {
                    Log.Warning("Failed to parse chat code: {Code}", chat.Code);
                    return;
                }

                ChatCode code = (ChatCode)intCode;
                var channel = IronworksSettings.Instance.ChannelSettings.ChatChannels
                    .FirstOrDefault(ch => ch.Code == code && ch.Show);
                if (channel == null)
                {
                    return;
                }

                var targetLanguage = IronworksSettings.Instance.TranslatorSettings.ClientLanguage;
                var (markerDecode, sourceDecode, targetDecode) = chat.Bytes.DecodeAutoTranslateAll(
                    channel.MajorLanguage,
                    targetLanguage);

                ChatLogItem decodedChat = sourceDecode.DecodedChat;
                ChatLogItem targetChat = targetDecode.DecodedChat;
                var pureAutoTranslate = IsPureAutoTranslateMessage(markerDecode);

                if (IsEmoteMessage(code))
                {
                    var emoteBody = GetEmoteBody(chat, decodedChat);
                    var sourceLanguage = ResolveEmoteSourceLanguage(emoteBody, channel.MajorLanguage);
                    var text = pureAutoTranslate
                        ? CreateResolvedAutoTranslateText(
                            emoteBody,
                            GetEmoteBody(chat, targetChat),
                            sourceLanguage,
                            targetLanguage)
                        : await CreateTranslationTextAsync(
                            emoteBody,
                            sourceLanguage,
                            string.Empty,
                            MiLMMTTranslationKind.Chat,
                            CancellationToken.None);
                    await InvokeOnUiThreadAsync(() =>
                    {
                        AddMessage(text, channel);
                        Diet();
                    });
                    return;
                }

                if (IsSystemMessage(code))
                {
                    var sourceLine = FirstNonEmpty(decodedChat.Line, chat.Line);
                    var targetLine = FirstNonEmpty(targetChat.Line, sourceLine);
                    var text = pureAutoTranslate
                        ? CreateResolvedAutoTranslateText(
                            sourceLine,
                            targetLine,
                            channel.MajorLanguage,
                            targetLanguage)
                        : await CreateTranslationTextAsync(
                            sourceLine,
                            channel.MajorLanguage,
                            string.Empty,
                            MiLMMTTranslationKind.Chat,
                            CancellationToken.None);
                    await InvokeOnUiThreadAsync(() =>
                    {
                        AddMessage(text, channel);
                        Diet();
                    });
                    return;
                }

                var decodedLine = FirstNonEmpty(decodedChat.Line, chat.Line);
                var targetLineForChat = FirstNonEmpty(targetChat.Line, decodedLine);
                var author = FirstNonEmpty(GetAuthorFromLine(decodedLine), decodedChat.PlayerName);
                var sentence = GetBodyFromLine(decodedLine);
                var targetSentence = GetBodyFromLine(targetLineForChat);

                if (!IsDialogueMessage(code))
                {
                    var text = pureAutoTranslate
                        ? CreateResolvedAutoTranslateText(
                            sentence,
                            targetSentence,
                            channel.MajorLanguage,
                            targetLanguage,
                            author)
                        : await CreateTranslationTextAsync(
                            sentence,
                            channel.MajorLanguage,
                            author,
                            MiLMMTTranslationKind.Chat,
                            CancellationToken.None);
                    await InvokeOnUiThreadAsync(() =>
                    {
                        AddMessage(text, channel, author);
                        Diet();
                    });
                    return;
                }

                if (IronworksSettings.Instance.TranslatorSettings.DialogueTranslationMethod
                    == DialogueTranslationMethod.ChatMessage)
                {
                    var text = pureAutoTranslate
                        ? CreateResolvedAutoTranslateText(
                            sentence,
                            targetSentence,
                            channel.MajorLanguage,
                            targetLanguage,
                            author)
                        : await CreateTranslationTextAsync(
                            sentence,
                            channel.MajorLanguage,
                            author,
                            MiLMMTTranslationKind.Dialogue,
                            CancellationToken.None);
                    text.Author = await TranslateDialogueSpeakerAsync(
                        text.Author,
                        channel.MajorLanguage,
                        CancellationToken.None);
                    DialogueEntry? dialogueEntry = CreateDialogueEntry(text);
                    await InvokeOnUiThreadAsync(() =>
                    {
                        App.GetService<DialogueWindow>()?.PushDialogueTextBox(dialogueEntry, text);
                    });
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error while processing chat message");
            }
        }

        internal static bool IsSystemMessage(ChatCode code)
        {
            return code == ChatCode.Recruitment ||
                   code == ChatCode.System ||
                   code == ChatCode.Error ||
                   code == ChatCode.Notice ||
                   code == ChatCode.MarketSold ||
                   code == ChatCode.Echo ||
                   code == ChatCode.GilReceive ||
                   code == ChatCode.Gather ||
                   code == ChatCode.FieldAttack;
        }

        internal static bool IsDialogueMessage(ChatCode code)
        {
            return code == ChatCode.NPCDialog ||
                   code == ChatCode.NPCAnnounce ||
                   code == ChatCode.BossQuotes;
        }

        internal static bool IsEmoteMessage(ChatCode code)
        {
            return code == ChatCode.Emote ||
                   code == ChatCode.EmoteCustom;
        }

        internal static bool IsPureAutoTranslateMessage(AutoTranslateDecodeResult markerDecode)
        {
            if (!markerDecode.HasAutoTranslate)
            {
                return false;
            }

            var lineBody = GetBodyFromLine(markerDecode.DecodedChat.Line);
            var body = string.IsNullOrWhiteSpace(GetAuthorFromLine(markerDecode.DecodedChat.Line))
                ? FirstNonEmpty(markerDecode.DecodedChat.Message, lineBody)
                : lineBody;
            foreach (var block in markerDecode.Blocks)
            {
                body = body.Replace(block.MarkerText, string.Empty, StringComparison.Ordinal);
            }

            return body.All(char.IsWhiteSpace);
        }

        internal static string GetEmoteBody(ChatLogItem chat, ChatLogItem decodedChat)
        {
            var author = GetAuthorFromLine(decodedChat.Line);
            var body = FirstNonEmpty(decodedChat.Message, chat.Message);

            if (string.IsNullOrWhiteSpace(body))
            {
                body = GetBodyFromLine(decodedChat.Line);
            }

            if (string.IsNullOrWhiteSpace(body))
            {
                body = GetBodyFromLine(chat.Line);
            }

            return StripAuthorPrefix(
                body,
                author,
                decodedChat.PlayerName,
                chat.PlayerName,
                decodedChat.PlayerCharacterName,
                chat.PlayerCharacterName);
        }

        internal static ClientLanguage ResolveEmoteSourceLanguage(
            string sentence,
            ClientLanguage configuredSourceLanguage)
        {
            if (configuredSourceLanguage is ClientLanguage.Japanese or ClientLanguage.Korean &&
                sentence.HasEnglish() &&
                !sentence.HasJapanese() &&
                !sentence.HasKorean())
            {
                return ClientLanguage.English;
            }

            return configuredSourceLanguage;
        }

        internal static string FirstNonEmpty(params string?[] values)
        {
            return values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim()
                ?? string.Empty;
        }

        internal static string GetAuthorFromLine(string? line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                return string.Empty;
            }

            var index = line.IndexOf(':');
            return index > 0
                ? line[..index].Trim()
                : string.Empty;
        }

        internal static string GetBodyFromLine(string? line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                return string.Empty;
            }

            var index = line.IndexOf(':');
            return index > 0
                ? line[(index + 1)..].Trim()
                : line.Trim();
        }

        internal static string StripAuthorPrefix(string value, params string?[] authors)
        {
            var result = value.Trim();
            foreach (var author in authors.Where(author => !string.IsNullOrWhiteSpace(author)).Distinct())
            {
                var trimmedAuthor = author!.Trim();
                if (!result.StartsWith(trimmedAuthor, StringComparison.Ordinal))
                {
                    continue;
                }

                var remainder = result[trimmedAuthor.Length..];
                if (string.IsNullOrWhiteSpace(remainder))
                {
                    return string.Empty;
                }

                if (remainder[0] == ':' || remainder[0] == '：')
                {
                    return remainder[1..].Trim();
                }

                if (char.IsWhiteSpace(remainder[0]))
                {
                    return remainder.Trim();
                }

                var firstSpace = remainder.IndexOf(' ');
                if (firstSpace >= 0)
                {
                    return remainder[(firstSpace + 1)..].Trim();
                }
            }

            return result;
        }

        private async Task<TranslationText> CreateTranslationTextAsync(
            string originalText,
            ClientLanguage sourceLanguage,
            string author,
            MiLMMTTranslationKind requestKind,
            CancellationToken cancellationToken)
        {
            var text = new TranslationText(
                originalText,
                (TranslationLanguageCode)sourceLanguage,
                (TranslationLanguageCode)IronworksSettings.Instance.TranslatorSettings.ClientLanguage)
            {
                Author = author,
                OriginalSpeaker = requestKind == MiLMMTTranslationKind.Dialogue ? author : null,
                TranslationKind = requestKind,
            };

            if (!IsTargetLanguageText(originalText, (ClientLanguage)text.TargetLanguage))
            {
                var engine = IronworksSettings.Instance.TranslatorSettings.TranslatorEngine;
                var modelProfile = AnyderModelProfiles.GetEffectiveProfileForEngine(engine);
                var request = new TranslationBatchRequest(originalText, text.SourceLanguage, text.TargetLanguage,
                    requestKind, requestKind == MiLMMTTranslationKind.Dialogue ? author : null);
                var result = await _translationDispatcher.TranslateWithSourceAsync(request, engine, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                ApplyTranslationResult(text, result, engine, modelProfile);
            }

            return text;
        }

        internal static void ApplyTranslationResult(
            TranslationText text, TranslationResult? result, TranslatorEngine engine, LocalModelProfile? profile)
        {
            if (result is not { } translated)
                return;

            text.TranslatedText = translated.Text;
            text.HasKnownSourceLanguage = translated.SourceLanguage.HasValue;
            text.SourceLanguage = translated.SourceLanguage ?? text.SourceLanguage;
            PopulateTranslationMetadata(text, engine, profile);
        }

        internal static void PopulateTranslationMetadata(
            TranslationText text,
            TranslatorEngine engine,
            LocalModelProfile? modelProfile = null)
        {
            text.Engine = engine;
            if (engine == TranslatorEngine.Anyder)
            {
                var profile = modelProfile ?? AnyderModelProfiles.GetEffectiveProfileForEngine(engine)!;
                text.ModelId = profile.FileName;
                text.ModelSha256 = profile.Sha256;
            }
            else
            {
                text.ModelId = null;
                text.ModelSha256 = null;
            }
        }

        private async Task<string> TranslateDialogueSpeakerAsync(
            string? speaker,
            ClientLanguage sourceLanguage,
            CancellationToken cancellationToken)
        {
            var targetLanguage = (TranslationLanguageCode)IronworksSettings.Instance.TranslatorSettings.ClientLanguage;
            var glossaryService = App.GetService<MiLMMTGlossaryService>();
            return await DialogueSpeakerTranslation.TranslateOrOriginalAsync(
                speaker,
                (value, token) => TranslateAsync(
                    value,
                    sourceLanguage,
                    MiLMMTTranslationKind.Dialogue,
                    token),
                cancellationToken,
                ex => Log.Warning(
                    ex,
                    "Failed to translate dialogue speaker; using the original speaker."),
                value => glossaryService != null
                    && glossaryService.TryResolveNpcName(
                        (TranslationLanguageCode)sourceLanguage,
                        targetLanguage,
                        value,
                        out var officialName)
                        ? officialName
                        : null);
        }

        internal static TranslationText CreateResolvedAutoTranslateText(
            string originalText,
            string translatedText,
            ClientLanguage sourceLanguage,
            ClientLanguage targetLanguage,
            string author = "")
        {
            return new TranslationText(
                originalText,
                (TranslationLanguageCode)sourceLanguage,
                (TranslationLanguageCode)targetLanguage)
            {
                Author = author,
                TranslatedText = translatedText,
            };
        }

        internal static DialogueEntry? CreateDialogueEntry(TranslationText translation)
        {
            ArgumentNullException.ThrowIfNull(translation);

            var body = string.IsNullOrWhiteSpace(translation.TranslatedText)
                ? translation.OriginalText
                : translation.TranslatedText;
            return !string.IsNullOrWhiteSpace(body)
                ? new DialogueEntry(DialogueKind.ChatLog, translation.Author, body)
                : null;
        }

        private static void InvokeOnUiThread(Action action)
        {
            var dispatcher = Application.Current.Dispatcher;
            if (dispatcher.CheckAccess())
            {
                action();
                return;
            }

            dispatcher.Invoke(action);
        }

        public void AddDialogue(string dialogue, TranslationText? translationText = null)
        {
            InvokeOnUiThread(() =>
            {
                var settings = IronworksSettings.Instance;
                var paragraph = new Paragraph(new Run(dialogue))
                {
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(settings.ChannelSettings.NpcDialog.Color)),
                    FontFamily = new FontFamily(settings.ChatUiSettings.Font),
                    FontSize = settings.ChatUiSettings.ChatboxFontSize,
                    Margin = new Thickness(0, 0, 0, settings.ChatUiSettings.ChatMargin)
                };

                if (TranslationReportViewModel.CanReport(translationText))
                {
                    var translationParagraph = new TranslationParagraph(paragraph, translationText!);
                    var contextMenu = new ContextMenu();
                    var reportItem = new MenuItem
                    {
                        Header = Localizer.GetString("chat.report"),
                        Tag = translationParagraph,
                    };
                    reportItem.Click += Report_Click;
                    contextMenu.Items.Add(reportItem);
                    paragraph.ContextMenu = contextMenu;
                }

                ChatDocument.Blocks.Add(paragraph);
                Diet();
                ScrollToEnd();
            });
        }

        public void AddMessage(TranslationText text, ChatChannel channel, string author = "")
        {
            if (!Application.Current.Dispatcher.CheckAccess())
            {
                Application.Current.Dispatcher.Invoke(() => AddMessage(text, channel, author));
                return;
            }

            string translated = GenerateTranslationText(text, author);
            var settings = IronworksSettings.Instance;
            var paragraph = new Paragraph(new Run(translated))
            {
                Foreground = new SolidColorBrush
                {
                    Color = (Color)ColorConverter.ConvertFromString(channel.Color)
                },
                FontFamily = new FontFamily(settings.ChatUiSettings.Font),
                FontSize = settings.ChatUiSettings.ChatboxFontSize,
                Margin = new Thickness
                {
                    Bottom = settings.ChatUiSettings.ChatMargin,
                }
            };
            TranslationParagraph translationParagraph = new(paragraph, text);

            // Create and attach a custom context menu to the paragraph
            var contextMenu = new ContextMenu();

            var menuItemReport = new MenuItem
            {
                Header = Localizer.GetString("chat.report"),
                Tag = translationParagraph,
                IsEnabled = TranslationReportViewModel.CanReport(text),
            };
            menuItemReport.Click += Report_Click;
            contextMenu.Opened += (_, _) =>
            {
                menuItemReport.IsEnabled = TranslationReportViewModel.CanReport(translationParagraph.Text);
            };
            contextMenu.Items.Add(menuItemReport);

            var menuItemReTranslate = new MenuItem
            {
                Header = Localizer.GetString("chat.retranslate"),
                IsEnabled = IsRetranslateUiEnabled
            };
            var menuItemPapago = new MenuItem
            {
                Header = "Papago",
                Tag = translationParagraph
            };
            menuItemPapago.Click += PapagoRetranslate_Click;
            var menuItemDeepLAPI = new MenuItem
            {
                Header = "DeepL (API)",
                Tag = translationParagraph
            };
            menuItemDeepLAPI.Click += DeepLRetranslate_Click;
            var menuItemAnyder = new MenuItem
            {
                Header = "Anyder",
                Tag = translationParagraph
            };
            menuItemAnyder.Click += AnyderRetranslate_Click;

            menuItemReTranslate.Items.Add(menuItemPapago);
            menuItemReTranslate.Items.Add(menuItemDeepLAPI);
            menuItemReTranslate.Items.Add(menuItemAnyder);
            contextMenu.Items.Add(menuItemReTranslate);

            paragraph.ContextMenu = contextMenu;

            ChatDocument.Blocks.Add(paragraph);
            ScrollToEnd();
        }

        // from https://stackoverflow.com/a/44604957/4183595
        private static void ScrollToEnd()
        {
            InvokeOnUiThread(() =>
            {
                var fdsv = App.GetService<ChatWindow>().ChatPanel;
                ScrollViewer? sv = fdsv.Template.FindName("PART_ContentHost", fdsv) as ScrollViewer;
                sv?.ScrollToEnd();
            });
        }

        private static string GenerateTranslationText(TranslationText text, string author)
        {
            var result = new StringBuilder();
            if (author != null && !author.Equals(""))
            {
                result.Append($"{author}: ");
            }
            if (text.TranslatedText != null)
            {
                result.Append(text.TranslatedText);
            }
            else
            {
                result.Append(text.OriginalText);
            }
            return result.ToString();
        }

        public void AddRandomMessage(string message)
        {
            if (!Application.Current.Dispatcher.CheckAccess())
            {
                Application.Current.Dispatcher.Invoke(() => AddRandomMessage(message));
                return;
            }

            var paragraph = new Paragraph(new Run(message))
            {
                Foreground = new SolidColorBrush(
                    Color.FromArgb(
                            (byte)200,
                            (byte)random.Next(0, 250),
                            (byte)random.Next(0, 250),
                            (byte)random.Next(0, 250)
                        )
                ),
                FontWeight = fontWeights[random.Next(0, fontWeights.Length)],
                FontFamily = new FontFamily(IronworksSettings.Instance.ChatUiSettings.Font),
                FontSize = IronworksSettings.Instance.ChatUiSettings.ChatboxFontSize
            };
            TranslationParagraph translationParagraph = new(paragraph,
                new TranslationText(message, TranslationLanguageCode.English, TranslationLanguageCode.Korean)
                {
                    TranslatedText = "안녕하세요!",
                }
            );

            // Create and attach a custom context menu to the paragraph
            var contextMenu = new ContextMenu();

            var menuItem = new MenuItem
            {
                Header = Localizer.GetString("chat.report"),
                Tag = translationParagraph,
                IsEnabled = TranslationReportViewModel.CanReport(translationParagraph.Text),
            };
            menuItem.Click += Report_Click;
            contextMenu.Opened += (_, _) =>
            {
                menuItem.IsEnabled = TranslationReportViewModel.CanReport(translationParagraph.Text);
            };
            contextMenu.Items.Add(menuItem);

            var menuItemReTranslate = new MenuItem
            {
                Header = Localizer.GetString("chat.retranslate"),
                IsEnabled = IsRetranslateUiEnabled
            };
            var menuItemPapago = new MenuItem
            {
                Header = "Papago",
                Tag = translationParagraph
            };
            menuItemPapago.Click += PapagoRetranslate_Click;
            var menuItemDeepLAPI = new MenuItem
            {
                Header = "DeepL (API)",
                Tag = translationParagraph
            };
            menuItemDeepLAPI.Click += DeepLRetranslate_Click;
            var menuItemAnyder = new MenuItem
            {
                Header = "Anyder",
                Tag = translationParagraph
            };
            menuItemAnyder.Click += AnyderRetranslate_Click;

            menuItemReTranslate.Items.Add(menuItemPapago);
            menuItemReTranslate.Items.Add(menuItemDeepLAPI);
            menuItemReTranslate.Items.Add(menuItemAnyder);
            contextMenu.Items.Add(menuItemReTranslate);

            paragraph.ContextMenu = contextMenu;

            ChatDocument.Blocks.Add(paragraph);
            ScrollToEnd();
        }

        public void AddBatchTranslationMessage()
        {
            for (int i = 0; i < 10; i++)
            {
                string line = $"これはテストメッセージ{i}です。";
                string playerName = "Python Volca";
                string code = "000A";
                var item = new ChatLogItem
                {
                    TimeStamp = DateTime.Now,
                    PlayerName = playerName,
                    Code = code,
                    Bytes = Encoding.UTF8.GetBytes(line),
                    IsInternational = true,
                    Line = $"{playerName}:{line}",
                    PlayerCharacterName = "UNRESOLVED",
                    Message = line,
                    Combined = $"{code}:{playerName}:{line}",
                    Raw = line
                };
                ChatQueue.q.Add(item);
            }
        }

        internal static TranslationBatchRequest CreateRetranslationRequest(TranslationText text) =>
            new(text.OriginalText, text.SourceLanguage, text.TargetLanguage, MiLMMTTranslationKind.Manual);

        private async Task ReTranslateParagraphAsync(TranslationParagraph tParagraph, TranslatorEngine api)
        {
            var text = tParagraph.Text;
            await RetranslateAsync(text, api,
                request => _translationDispatcher.TranslateWithSourceAsync(request, api),
                update => InvokeOnUiThreadAsync(() =>
                {
                    update();
                    ReplaceTextInParagraph(tParagraph.Paragraph, GenerateTranslationText(text, text.Author ?? string.Empty));
                }));
        }

        internal static async Task RetranslateAsync(TranslationText text, TranslatorEngine engine,
            Func<TranslationBatchRequest, Task<TranslationResult?>> translate, Func<Action, Task> applyOnUi)
        {
            var request = CreateRetranslationRequest(text);
            var modelProfile = AnyderModelProfiles.GetEffectiveProfileForEngine(engine);
            var result = await Task.Run(() => translate(request)).ConfigureAwait(false);
            if (result != null)
                await applyOnUi(() => ApplyTranslationResult(text, result, engine, modelProfile));
        }

        private async void DeepLRetranslate_Click(object sender, RoutedEventArgs e)
        {
            await HandleRetranslateClickAsync(sender, TranslatorEngine.DeepL_API);
        }

        private async void PapagoRetranslate_Click(object sender, RoutedEventArgs e)
        {
            await HandleRetranslateClickAsync(sender, TranslatorEngine.Papago);
        }

        private async void AnyderRetranslate_Click(object sender, RoutedEventArgs e)
        {
            await HandleRetranslateClickAsync(sender, TranslatorEngine.Anyder);
        }

        private async Task HandleRetranslateClickAsync(object sender, TranslatorEngine api)
        {
            if (sender is not MenuItem { Tag: TranslationParagraph tParagraph })
            {
                return;
            }

            try
            {
                await ReTranslateParagraphAsync(tParagraph, api);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to re-translate chat paragraph with {Engine}.", api);
            }
        }

        private Task<string> TranslateAsync(
            string input,
            ClientLanguage channelLanguage,
            MiLMMTTranslationKind requestKind,
            CancellationToken cancellationToken,
            TranslatorEngine? translatorEngine = null,
            string? speakerName = null)
        {
            var targetLanguage = (TranslationLanguageCode)IronworksSettings.Instance.TranslatorSettings.ClientLanguage;
            var sourceLanguage = (TranslationLanguageCode)channelLanguage;
            return _translationDispatcher.TranslateAsync(
                input,
                sourceLanguage,
                targetLanguage,
                translatorEngine,
                requestKind,
                speakerName,
                cancellationToken);
        }

        internal static bool IsTargetLanguageText(string sentence, ClientLanguage target)
        {
            // Latin letters alone cannot distinguish English, French and German.
            if (target is not (ClientLanguage.Japanese or ClientLanguage.Korean))
                return false;

            var hasLetter = false;
            foreach (var ch in sentence)
            {
                if (!char.IsLetter(ch))
                    continue;

                if (target == ClientLanguage.Japanese
                    ? !StringExtension.IsJapaneseLetter(ch)
                    : !StringExtension.IsKoreanLetter(ch))
                    return false;

                hasLetter = true;
            }

            return hasLetter;
        }

        public void ChangeChatFontSize(int fontSize)
        {
            if (!Application.Current.Dispatcher.CheckAccess())
            {
                Application.Current.Dispatcher.Invoke(() => ChangeChatFontSize(fontSize));
                return;
            }

            ChatDocument.FontSize = fontSize;

            // Traverse all elements in the FlowDocument
            foreach (var block in ChatDocument.Blocks)
            {
                if (block is Paragraph paragraph)
                {
                    paragraph.FontSize = fontSize;
                }
            }
        }

        public void ChangeChatMargin(double margin)
        {
            if (!Application.Current.Dispatcher.CheckAccess())
            {
                Application.Current.Dispatcher.Invoke(() => ChangeChatMargin(margin));
                return;
            }

            foreach (var block in ChatDocument.Blocks)
            {
                if (block is Paragraph paragraph)
                {
                    paragraph.Margin = new Thickness
                    {
                        Bottom = margin
                    };
                }
            }
        }

        public void ChangeChatFontFamily(string fontFamily)
        {
            if (!Application.Current.Dispatcher.CheckAccess())
            {
                Application.Current.Dispatcher.Invoke(() => ChangeChatFontFamily(fontFamily));
                return;
            }

            ChatDocument.FontFamily = new FontFamily(fontFamily);

            // Traverse all elements in the FlowDocument
            foreach (var block in ChatDocument.Blocks)
            {
                if (block is Paragraph paragraph)
                {
                    paragraph.FontFamily = new FontFamily(fontFamily);
                }
            }
        }

        public void Diet()
        {
            if (!Application.Current.Dispatcher.CheckAccess())
            {
                Application.Current.Dispatcher.Invoke(Diet);
                return;
            }

            if (ChatDocument.Blocks.Count < 500) return;
            Log.Information("Executing diet");
            var blocks = ChatDocument.Blocks.Take(50).ToFrozenSet();
            foreach (var item in blocks)
            {
                ChatDocument.Blocks.Remove(item);
            }
        }

        private static void ReplaceTextInParagraph(Paragraph paragraph, string newText)
        {
            // Clear existing inlines
            paragraph.Inlines.Clear();

            // Add new text
            paragraph.Inlines.Add(new Run(newText));
        }

        private async void Report_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await DoReport(sender);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to open translation report dialog from chat window.");
            }
        }

        [TraceMethod]
        private async Task DoReport(object sender)
        {
            if (((MenuItem)sender).Tag is TranslationParagraph tParagraph)
            {
                await _reportService.ShowReportDialogAsync(tParagraph.Text);
            }
        }
    }
#pragma warning restore CS8602
}
