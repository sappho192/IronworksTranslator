using IronworksTranslator.Models.Cloudflare;
using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Settings;
using IronworksTranslator.Models.Translator;
using IronworksTranslator.Utils.Translator;
using IronworksTranslator.ViewModels.Dialogs;
using IronworksTranslator.ViewModels.Windows;
using IronworksTranslator.Services;

namespace IronworksTranslator.Tests.ViewModels;

public class TranslationReportViewModelTests
{
    [Theory]
    [InlineData("FR", TranslationLanguageCode.French)]
    [InlineData("de", TranslationLanguageCode.German)]
    [InlineData("JA", TranslationLanguageCode.Japanese)]
    [InlineData("KO", TranslationLanguageCode.Korean)]
    [InlineData("EN-US", TranslationLanguageCode.English)]
    public void DeepLAutoDetect_ReportsDetectedSourceEvenWhenTextIsUnchanged(
        string code, TranslationLanguageCode expected)
    {
        var text = new TranslationText("Sample", TranslationLanguageCode.English, TranslationLanguageCode.English);
        var result = DeepLAPITranslator.FromDetectedLanguage(text.OriginalText, code);
        ChatWindowViewModel.ApplyTranslationResult(text, result, TranslatorEngine.DeepL_API, null);

        Assert.True(TranslationReportViewModel.CanReport(text));
        var payload = CreateViewModel(text).BuildRequest("1.0.0");
        Assert.Equal(expected.ToString(), payload.SourceLanguage);
        Assert.Equal("English", payload.TargetLanguage);
        Assert.Equal(expected, ChatWindowViewModel.CreateRetranslationRequest(text).SourceLanguage);
    }

    [Theory]
    [InlineData("ES")]
    [InlineData(null)]
    [InlineData("")]
    public void DeepLAutoDetect_UnknownLanguageDisplaysResultWithoutEnablingReport(string? code)
    {
        var text = new TranslationText("Sample", TranslationLanguageCode.French, TranslationLanguageCode.English);
        var result = DeepLAPITranslator.FromDetectedLanguage("Translated", code);
        ChatWindowViewModel.ApplyTranslationResult(text, result, TranslatorEngine.DeepL_API, null);

        Assert.Equal("Translated", text.TranslatedText);
        Assert.False(TranslationReportViewModel.CanReport(text));
    }

    [Theory]
    [InlineData(TranslatorEngine.Papago)]
    [InlineData(TranslatorEngine.Anyder)]
    public async Task SameLanguage_SkipsSingleWithoutRecordingEngine(TranslatorEngine engine)
    {
        var text = new TranslationText("Sample", TranslationLanguageCode.English, TranslationLanguageCode.English);
        var dispatcher = new TranslationDispatcher(null!, null!, null!);
        var request = new TranslationBatchRequest(text.OriginalText, text.SourceLanguage, text.TargetLanguage);
        var result = await dispatcher.TranslateWithSourceAsync(request, engine, TestContext.Current.CancellationToken);
        ChatWindowViewModel.ApplyTranslationResult(text, result, engine, null);

        Assert.Null(text.TranslatedText);
        Assert.Null(text.Engine);
        Assert.False(TranslationReportViewModel.CanReport(text));
    }

    [Fact]
    public async Task AnyderBatch_SkipsEqualLanguagesAndPreservesResultAlignment()
    {
        var first = new TranslationText("Bonjour", TranslationLanguageCode.French, TranslationLanguageCode.English);
        var skipped = new TranslationText("Hello", TranslationLanguageCode.English, TranslationLanguageCode.English);
        var last = new TranslationText("Danke", TranslationLanguageCode.German, TranslationLanguageCode.English);
        IReadOnlyList<TranslationBatchRequest>? sent = null;
        await ChatWindowViewModel.TranslatePendingBatchAsync([first, skipped, last], TranslatorEngine.Anyder,
            requests =>
            {
                sent = requests;
                return Task.FromResult<IReadOnlyList<string>>(["Hello", "Thanks"]);
            });

        Assert.NotNull(sent);
        Assert.Equal(["Bonjour", "Danke"], sent.Select(request => request.Input));
        Assert.Equal("Hello", first.TranslatedText);
        Assert.Equal("Thanks", last.TranslatedText);
        Assert.All(new[] { first, last }, item =>
        {
            Assert.Equal(TranslatorEngine.Anyder, item.Engine);
            Assert.True(TranslationReportViewModel.CanReport(item));
        });
        Assert.Null(skipped.TranslatedText);
        Assert.Null(skipped.Engine);
        Assert.Null(skipped.ModelId);
        Assert.False(TranslationReportViewModel.CanReport(skipped));
    }

    [Fact]
    public async Task Retranslation_PreservesReportedLanguagePairAfterTargetChange()
    {
        using var scope = IronworksSettings.SuppressAutoSave();
        var previous = IronworksSettings.Instance;
        try
        {
            IronworksSettings.Instance = IronworksSettings.CreateDefault();
            var text = new TranslationText("テスト", TranslationLanguageCode.Japanese, TranslationLanguageCode.Korean)
            {
                TranslatedText = "이전 결과",
                Engine = TranslatorEngine.Anyder,
                ModelId = "old-model"
            };
            IronworksSettings.Instance.TranslatorSettings!.ClientLanguage = ClientLanguage.English;
            await ChatWindowViewModel.RetranslateAsync(text, TranslatorEngine.Papago, request =>
            {
                Assert.Equal("テスト", request.Input);
                Assert.Equal(TranslationLanguageCode.Japanese, request.SourceLanguage);
                Assert.Equal(TranslationLanguageCode.Korean, request.TargetLanguage);
                return Task.FromResult<TranslationResult?>(new("테스트", TranslationLanguageCode.Japanese));
            }, apply =>
            {
                apply();
                return Task.CompletedTask;
            });

            var payload = CreateViewModel(text).BuildRequest("1.0.0");
            Assert.Equal("Japanese", payload.SourceLanguage);
            Assert.Equal("Korean", payload.TargetLanguage);
            Assert.Equal("테스트", payload.OriginalTranslation);
            Assert.Equal("Papago", payload.Engine);
            Assert.Null(payload.ModelId);
        }
        finally
        {
            IronworksSettings.Instance = previous;
        }
    }

    [Fact]
    public void InitialState_StartsWithCurrentTranslationAndCannotSubmitUntilChanged()
    {
        var text = CreateChatText();
        var vm = CreateViewModel(text);

        Assert.Equal("새벽의 혈맹 모두", vm.SuggestedTranslation);
        Assert.Equal(TranslationReportViewModel.DraftSourceCurrent, vm.DraftSource);
        Assert.False(vm.IsDraftEdited);
        Assert.False(vm.CanSubmit);
        Assert.False(vm.HasNpcSpeaker);
        Assert.Null(vm.OriginalNpcSpeaker);

        vm.SuggestedTranslation = "   ";
        Assert.False(vm.CanSubmit);
    }

    [Fact]
    public async Task LoadDraft_TracksSourceAndEditedState()
    {
        var text = CreateChatText();
        var vm = CreateViewModel(
            text,
            translateDraft: (engine, _, _, _, _) => Task.FromResult(
                engine == TranslatorEngine.Papago ? "새벽의 혈맹 여러분" : "새벽의 혈맹 모두들"));

        await vm.LoadPapagoDraftCommand.ExecuteAsync(null);

        Assert.Equal("새벽의 혈맹 여러분", vm.SuggestedTranslation);
        Assert.Equal(TranslationReportViewModel.DraftSourcePapago, vm.DraftSource);
        Assert.False(vm.IsDraftEdited);
        Assert.True(vm.CanSubmit);

        vm.SuggestedTranslation = "새벽의 혈맹 동료들";
        Assert.True(vm.IsDraftEdited);

        vm.ResetToCurrentDraftCommand.Execute(null);
        Assert.Equal(TranslationReportViewModel.DraftSourceCurrent, vm.DraftSource);
        Assert.Equal("새벽의 혈맹 모두", vm.SuggestedTranslation);
        Assert.False(vm.IsDraftEdited);
        Assert.False(vm.CanSubmit);
    }

    [Fact]
    public void DraftCommands_RespectCurrentEngineAndDeepLAvailability()
    {
        var papagoText = CreateChatText(TranslatorEngine.Papago);
        var vmNoDeepL = CreateViewModel(papagoText, isDeepLAvailable: false);

        Assert.False(vmNoDeepL.LoadPapagoDraftCommand.CanExecute(null));
        Assert.False(vmNoDeepL.LoadDeepLDraftCommand.CanExecute(null));
        Assert.Equal("chat.report.draft.deepl_unavailable", vmNoDeepL.DeepLDraftToolTip);

        var anyderText = CreateChatText(TranslatorEngine.Anyder);
        var vmWithDeepL = CreateViewModel(anyderText, isDeepLAvailable: true);

        Assert.True(vmWithDeepL.LoadPapagoDraftCommand.CanExecute(null));
        Assert.True(vmWithDeepL.LoadDeepLDraftCommand.CanExecute(null));
        Assert.Null(vmWithDeepL.DeepLDraftToolTip);
    }

    [Fact]
    public void BuildRequest_StripsSpeakerForChatAndPreservesNpcSpeakerForDialogue()
    {
        var chatText = CreateChatText();
        chatText.OriginalSpeaker = "ShouldNeverBeSent";
        var chatVm = CreateViewModel(chatText);
        chatVm.Comment = "어투가 부자연스러움";

        Assert.True(chatVm.CanSubmit);
        Assert.Equal("Anyder (anyder-e2b-v0.1.Q5_K_M.gguf)", chatVm.EngineDisplayLabel);

        var chatPayload = chatVm.BuildRequest("1.2.3", new DateTime(2026, 11, 25, 13, 0, 0, DateTimeKind.Utc));

        Assert.Equal(BiggsReportRequest.CurrentSchemaVersion, chatPayload.SchemaVersion);
        Assert.Equal("chat", chatPayload.TranslationKind);
        Assert.Null(chatPayload.NpcSpeaker);
        Assert.Equal("Anyder", chatPayload.Engine);
        Assert.Equal("anyder-e2b-v0.1.Q5_K_M.gguf", chatPayload.ModelId);
        Assert.Equal("abc123", chatPayload.ModelSha256);
        Assert.Equal("어투가 부자연스러움", chatPayload.Comment);

        var dialogueText = new TranslationText("暁の血盟の皆", TranslationLanguageCode.Japanese, TranslationLanguageCode.Korean)
        {
            TranslatedText = "새벽의 혈맹 모두",
            Author = "야슈톨라",
            OriginalSpeaker = "Y'shtola",
            Engine = TranslatorEngine.Papago,
            ModelId = "ignored-for-non-milmmt",
            TranslationKind = MiLMMTTranslationKind.Dialogue,
        };
        var dialogueVm = CreateViewModel(dialogueText);
        dialogueVm.GlossaryHintText = "暁の血盟 -> 새벽의 혈맹";

        Assert.True(dialogueVm.CanSubmit);

        var dialoguePayload = dialogueVm.BuildRequest("1.2.3");

        Assert.True(dialogueVm.HasNpcSpeaker);
        Assert.Equal("dialogue", dialoguePayload.TranslationKind);
        Assert.Equal("Y'shtola", dialoguePayload.NpcSpeaker);
        Assert.Null(dialoguePayload.ModelId);
        Assert.Null(dialoguePayload.ModelSha256);
        Assert.Single(dialoguePayload.GlossaryTerms);
        Assert.Equal("暁の血盟", dialoguePayload.GlossaryTerms[0].Source);
        Assert.Equal("새벽의 혈맹", dialoguePayload.GlossaryTerms[0].Target);
    }

    [Theory]
    [InlineData("throw")]
    [InlineData("same_as_source")]
    [InlineData("whitespace")]
    public async Task LoadDraft_FailureShowsStatusAndKeepsExistingDraft(string failureMode)
    {
        var text = CreateChatText();
        var vm = CreateViewModel(
            text,
            translateDraft: (_, input, _, _, _) => failureMode switch
            {
                "throw" => throw new InvalidOperationException("boom"),
                "same_as_source" => Task.FromResult(input),
                _ => Task.FromResult("   "),
            });

        await vm.LoadPapagoDraftCommand.ExecuteAsync(null);

        Assert.Equal("새벽의 혈맹 모두", vm.SuggestedTranslation);
        Assert.Equal(TranslationReportViewModel.DraftSourceCurrent, vm.DraftSource);
        Assert.Equal("chat.report.draft.failed", vm.DraftStatusMessage);
        Assert.True(vm.HasDraftStatusMessage);
        Assert.False(vm.IsLoadingDraft);
    }

    [Fact]
    public void CanReportAndCanSubmit_RejectMissingTranslationAndOverlongText()
    {
        var untranslated = new TranslationText("暁の血盟の皆", TranslationLanguageCode.Japanese, TranslationLanguageCode.Korean);
        Assert.False(TranslationReportViewModel.CanReport(untranslated));

        untranslated.TranslatedText = "새벽의 혈맹 모두";
        Assert.True(TranslationReportViewModel.CanReport(untranslated));

        untranslated.TranslatedText = new string('가', 2001);
        Assert.False(TranslationReportViewModel.CanReport(untranslated));

        var untranslatedVm = CreateViewModel(new TranslationText("暁の血盟の皆", TranslationLanguageCode.Japanese, TranslationLanguageCode.Korean));
        untranslatedVm.SuggestedTranslation = "새벽의 혈맹 모두";
        Assert.False(untranslatedVm.CanSubmit);

        var overlongText = new TranslationText(new string('a', 2001), TranslationLanguageCode.English, TranslationLanguageCode.Korean)
        {
            TranslatedText = "번역됨",
        };
        Assert.False(TranslationReportViewModel.CanReport(overlongText));

        var validVm = CreateViewModel(CreateChatText());
        validVm.Comment = new string('c', 1001);
        Assert.False(validVm.CanSubmit);
        validVm.Comment = new string('c', 1000);
        Assert.True(validVm.CanSubmit);
    }

    [Fact]
    public void OverlongGlossaryHint_BlocksSubmitWithoutDuplicatingIntoDraftStatusAndClearsAfterEdit()
    {
        var vm = new TranslationReportViewModel(
            CreateChatText(),
            (_, input, _, _, _) => Task.FromResult(input),
            isDeepLAvailable: false,
            key => key == "chat.report.glossary.too_long" ? "max={0},line={1}" : key);

        vm.ApplyBlockedSubmitFeedback();
        Assert.Equal("chat.report.empty_change", vm.DraftStatusMessage);
        Assert.True(vm.HasDraftStatusMessage);

        vm.Comment = "Valid context note";
        vm.GlossaryHintText = $"暁の血盟 -> 새벽의 혈맹\n{new string('a', 121)} -> 번역";

        Assert.False(vm.CanSubmit);
        Assert.True(vm.HasGlossaryValidationMessage);
        Assert.Equal("max=120,line=2", vm.GlossaryValidationMessage);
        Assert.False(vm.HasDraftStatusMessage);
        Assert.Equal(string.Empty, vm.DraftStatusMessage);

        vm.ApplyBlockedSubmitFeedback();
        Assert.False(vm.HasDraftStatusMessage);
        Assert.Equal(string.Empty, vm.DraftStatusMessage);
        Assert.Equal("max=120,line=2", vm.GlossaryValidationMessage);

        vm.GlossaryHintText = $"暁の血盟 -> 새벽의 혈맹\n{new string('a', 120)} -> 번역";
        Assert.True(vm.CanSubmit);
        Assert.False(vm.HasGlossaryValidationMessage);
        Assert.Equal(string.Empty, vm.GlossaryValidationMessage);
        Assert.False(vm.HasDraftStatusMessage);
        Assert.Equal(string.Empty, vm.DraftStatusMessage);
    }

    private static TranslationText CreateChatText(TranslatorEngine engine = TranslatorEngine.Anyder)
    {
        return new TranslationText("暁の血盟の皆", TranslationLanguageCode.Japanese, TranslationLanguageCode.Korean)
        {
            TranslatedText = "새벽의 혈맹 모두",
            Author = "PlayerOne",
            Engine = engine,
            ModelId = engine == TranslatorEngine.Anyder ? "anyder-e2b-v0.1.Q5_K_M.gguf" : null,
            ModelSha256 = engine == TranslatorEngine.Anyder ? "abc123" : null,
            TranslationKind = MiLMMTTranslationKind.Chat,
        };
    }

    [Fact]
    public void EngineDisplayLabel_LocalizesMissingEngineMetadata()
    {
        var text = new TranslationText("暁の血盟の皆", TranslationLanguageCode.Japanese, TranslationLanguageCode.Korean)
        {
            TranslatedText = "새벽의 혈맹 모두",
        };

        var vm = CreateViewModel(text);

        Assert.Null(vm.Engine);
        Assert.Equal("chat.report.engine.unknown", vm.EngineDisplayLabel);
    }

    private static TranslationReportViewModel CreateViewModel(
        TranslationText text,
        Func<TranslatorEngine, string, TranslationLanguageCode, TranslationLanguageCode, CancellationToken, Task<string>>? translateDraft = null,
        bool isDeepLAvailable = true)
    {
        return new TranslationReportViewModel(
            text,
            translateDraft ?? ((_, input, _, _, _) => Task.FromResult(input)),
            isDeepLAvailable,
            key => key);
    }
}
