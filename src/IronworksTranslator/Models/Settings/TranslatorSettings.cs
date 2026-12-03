using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.Mvvm.Messaging.Messages;
using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Translator;
using Serilog;
using YamlDotNet.Serialization;
using IronworksTranslator.Utils;
using IronworksTranslator.ViewModels.Pages;
using ObservableCollections;
using IronworksTranslator.Utils.Aspect;

namespace IronworksTranslator.Models.Settings
{
    public partial class TranslatorSettings : ObservableRecipient
    {
        public TranslatorSettings()
        {
            Messenger.Register<PropertyChangedMessage<ClientLanguage>>(this, OnClientLanguageMessage);
            Messenger.Register<PropertyChangedMessage<TranslatorEngine>>(this, OnTranslatorEngineMessage);
            Messenger.Register<PropertyChangedMessage<AnyderModelTier>>(this, OnAnyderModelTierMessage);
            Messenger.Register<PropertyChangedMessage<LocalModelDevicePriority>>(this, OnLocalModelDevicePriorityMessage);
            Messenger.Register<PropertyChangedMessage<DialogueTranslationMethod>>(this, OnDialogueTranslationMethodMessage);
            Messenger.Register<PropertyChangedMessage<bool>>(this, OnBoolMessage);
        }

        [ObservableProperty]
        [property: YamlMember(Alias = "compose_source_language")]
        private TranslationLanguageCode _composeSourceLanguage = TranslationLanguageCode.Korean;

        [ObservableProperty]
        [property: YamlMember(Alias = "compose_target_language")]
        private TranslationLanguageCode _composeTargetLanguage = TranslationLanguageCode.Japanese;

        [ObservableProperty]
        [property: YamlMember(Alias = "compose_show_details")]
        private bool _composeShowDetails;

        [SaveSettingsOnChange]
        partial void OnComposeSourceLanguageChanged(TranslationLanguageCode value) { }
        [SaveSettingsOnChange]
        partial void OnComposeTargetLanguageChanged(TranslationLanguageCode value) { }
        [SaveSettingsOnChange]
        partial void OnComposeShowDetailsChanged(bool value) { }

        [TraceMethod]
        public void InitializeCollectionListeners()
        {
            DeeplApiKeys ??= [];
            DeeplApiKeys.CollectionChanged -= DeeplApiKeys_CollectionChanged;
            DeeplApiKeys.CollectionChanged += DeeplApiKeys_CollectionChanged;
        }

        private void DeeplApiKeys_CollectionChanged(in NotifyCollectionChangedEventArgs<string> e)
        {
            if (!IronworksSettings.IsAutoSaveSuppressed && IronworksSettings.Instance != null)
            {
                IronworksSettings.RequestDeferredSave(IronworksSettings.Instance);
            }
        }

        [ObservableProperty]
        [property: YamlMember(Alias = "client_language")]
        private ClientLanguage _clientLanguage;

        [ObservableProperty]
        [property: YamlMember(Alias = "translator_engine")]
        private TranslatorEngine _translatorEngine;

        [ObservableProperty]
        [property: YamlMember(Alias = "anyder_model_tier")]
        private AnyderModelTier _anyderModelTier = AnyderModelProfiles.DefaultTier;

        // Read-only migration hook for v6 and earlier settings files; omitted when null in v7+.
        [YamlMember(Alias = "milmmt_model_size", DefaultValuesHandling = DefaultValuesHandling.OmitNull)]
        public MiLMMTModelSize? LegacyMiLMMTModelSize { get; set; }

        [YamlIgnore]
        internal bool HasExplicitAnyderModelTier { get; set; }

        [ObservableProperty]
        [property: YamlMember(Alias = "local_model_device_priority")]
        private LocalModelDevicePriority _localModelDevicePriority;

        [ObservableProperty]
        [property: YamlMember(Alias = "local_model_device_priority_user_selected")]
        private bool _localModelDevicePriorityUserSelected;

        [ObservableProperty]
        [property: YamlMember(Alias = "dialogue_translation_method")]
        private DialogueTranslationMethod _dialogueTranslationMethod;

        [ObservableProperty]
        [property: YamlMember(Alias = "deepl_api_keys")]
        private ObservableList<string>? _deeplApiKeys = [];

        [ObservableProperty]
        [property: YamlMember(Alias = "deepl_auto_source_language")]
        private bool _deeplAutoSourceLanguage;

        [SaveSettingsOnChange]
        partial void OnClientLanguageChanged(ClientLanguage value)
        {
            Log.Information($"ClientLanguage changed to {value}");
        }

        private void OnClientLanguageMessage(object s, PropertyChangedMessage<ClientLanguage> m)
        {
            switch (m.PropertyName)
            {
                case nameof(SettingsViewModel.ClientLanguage):
                    ClientLanguage = m.NewValue;
                    break;
            }
        }

        [SaveSettingsOnChange]
        partial void OnTranslatorEngineChanged(TranslatorEngine value)
        {
            Log.Information($"TranslatorEngine changed to {value}");
        }

        private void OnTranslatorEngineMessage(object s, PropertyChangedMessage<TranslatorEngine> m)
        {
            switch (m.PropertyName)
            {
                case nameof(SettingsViewModel.TranslatorEngine):
                    TranslatorEngine = m.NewValue;
                    break;
            }
        }

        [SaveSettingsOnChange]
        partial void OnAnyderModelTierChanged(AnyderModelTier value)
        {
            HasExplicitAnyderModelTier = true;
            Log.Information("AnyderModelTier changed to {Value}", value);
        }

        private void OnAnyderModelTierMessage(object s, PropertyChangedMessage<AnyderModelTier> m)
        {
            switch (m.PropertyName)
            {
                case nameof(SettingsViewModel.AnyderModelTier):
                    AnyderModelTier = m.NewValue;
                    break;
            }
        }

        [SaveSettingsOnChange]
        partial void OnLocalModelDevicePriorityChanged(LocalModelDevicePriority value)
        {
            Log.Information("LocalModelDevicePriority changed to {Value}", value);
        }

        [SaveSettingsOnChange]
        partial void OnLocalModelDevicePriorityUserSelectedChanged(bool value)
        {
            Log.Information("LocalModelDevicePriorityUserSelected changed to {Value}", value);
        }

        private void OnLocalModelDevicePriorityMessage(object s, PropertyChangedMessage<LocalModelDevicePriority> m)
        {
            switch (m.PropertyName)
            {
                case nameof(SettingsViewModel.LocalModelDevicePriority):
                    LocalModelDevicePriorityUserSelected = true;
                    LocalModelDevicePriority = m.NewValue;
                    break;
            }
        }

        [SaveSettingsOnChange]
        partial void OnDialogueTranslationMethodChanged(DialogueTranslationMethod value)
        {
            Log.Information($"DialogueTranslationMethod changed to {value}");
        }

        private void OnDialogueTranslationMethodMessage(object s, PropertyChangedMessage<DialogueTranslationMethod> m)
        {
            switch (m.PropertyName)
            {
                case nameof(SettingsViewModel.DialogueTranslationMethod):
                    DialogueTranslationMethod = m.NewValue;
                    break;
            }
        }

        [SaveSettingsOnChange]
        partial void OnDeeplAutoSourceLanguageChanged(bool value)
        {
            Log.Information($"DeeplAutoSourceLanguage changed to {value}");
        }

        private void OnBoolMessage(object recipient, PropertyChangedMessage<bool> message)
        {
            switch (message.PropertyName)
            {
                case nameof(SettingsViewModel.DeeplAutoSourceLanguage):
                    DeeplAutoSourceLanguage = message.NewValue;
                    break;
            }
        }
    }
}
