using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LabelForge.Ai;
using LabelForge.Ai.Assistant;
using LabelForge.App.Localization;
using LabelForge.Core.Checks;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Rendering;
using LabelForge.Core.Settings;

namespace LabelForge.App.ViewModels;

public sealed record AiProviderOption(AiProviderKind Kind, string LabelKey)
{
    public string DisplayName => Localizer.T(LabelKey);

    public override string ToString() => DisplayName;
}

public sealed record AssistantChatEntry(string RoleLabel, string Text, string? Meta = null, bool IsError = false);

/// <summary>
/// Opt-in in-app AI assistant view model (AI20).
/// Stays completely offline until the user supplies an API key (stored encrypted via Windows
/// DPAPI) and explicitly clicks Send. All label changes are proposed with before/after preview
/// and applied in a single undo step only when the user clicks Apply.
/// </summary>
public sealed partial class AiAssistantViewModel : ViewModelBase, IDisposable
{
    private readonly Func<LabelDocument> _getDocument;
    private readonly Func<long> _getEpoch;
    private readonly Func<LabelCheckOptions> _getCheckOptions;
    private readonly Func<AssistantProposal, string?> _applyProposal;
    private readonly Func<UserSettings> _getSettings;
    private readonly Func<UserSettings, string?> _saveSettings;
    private readonly Action<string> _notify;
    private readonly IAiSecretStore _secretStore;
    private readonly IAiChatClientFactory _clientFactory;
    private readonly LabelAssistantEngine _engine;

    private CancellationTokenSource? _activeTurnCts;
    private AssistantProposal? _pendingProposal;
    private bool _initializing;

    public IReadOnlyList<AiProviderOption> Providers { get; } =
    [
        new(AiProviderKind.Anthropic, "Ai.Provider.Anthropic"),
        new(AiProviderKind.OpenAiCompatible, "Ai.Provider.OpenAi"),
    ];

    public ObservableCollection<AiModelOption> AvailableModels { get; } = [];

    public ObservableCollection<AssistantChatEntry> Messages { get; } = [];

    public ObservableCollection<string> ProposalOps { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCustomEndpoint))]
    [NotifyPropertyChangedFor(nameof(ApiKeyStatusText))]
    public partial AiProviderOption SelectedProvider { get; set; }

    [ObservableProperty]
    public partial AiModelOption? SelectedModel { get; set; }

    [ObservableProperty]
    public partial string CustomEndpoint { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ApiKeyInput { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ApiKeyStatusText))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    [NotifyCanExecuteChangedFor(nameof(ClearApiKeyCommand))]
    public partial bool HasApiKey { get; set; }

    [ObservableProperty]
    public partial bool IsSettingsExpanded { get; set; }

    [ObservableProperty]
    public partial bool IncludeSampleValues { get; set; }

    [ObservableProperty]
    public partial bool IncludeLabelImage { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendPromptCommand))]
    public partial string PromptText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendPromptCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelTurnCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplyProposalCommand))]
    [NotifyCanExecuteChangedFor(nameof(DiscardProposalCommand))]
    public partial bool IsBusy { get; set; }

    private string? _disclosureText;
    private bool _isDisclosureShown;

    /// <summary>What the next Send transmits. Measured when read, so a label edited with the
    /// assistant out of sight does not serialize the document again for a line nobody sees.</summary>
    public string DisclosureText => _disclosureText ??= DescribeDisclosure();

    /// <summary>Set by the view while the disclosure line is on screen.</summary>
    public bool IsDisclosureShown
    {
        get => _isDisclosureShown;
        set
        {
            if (SetProperty(ref _isDisclosureShown, value) && value)
            {
                RefreshDisclosure();
            }
        }
    }

    [ObservableProperty]
    public partial string StatusNote { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyProposalCommand))]
    [NotifyCanExecuteChangedFor(nameof(DiscardProposalCommand))]
    public partial bool HasPendingProposal { get; set; }

    [ObservableProperty]
    public partial string ProposalSummary { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ProposalFindingsSummary { get; set; } = string.Empty;

    [ObservableProperty]
    public partial Bitmap? BeforePreview { get; set; }

    [ObservableProperty]
    public partial Bitmap? AfterPreview { get; set; }

    public bool ShowEmptyState => !HasApiKey && Messages.Count == 0 && !HasPendingProposal;

    public bool ShowCustomEndpoint => SelectedProvider.Kind == AiProviderKind.OpenAiCompatible;

    public string ApiKeyStatusText => HasApiKey
        ? Localizer.F("Ai.KeySaved", AiModelCatalog.DisplayName(SelectedProvider.Kind))
        : Localizer.F("Ai.KeyNotSaved", AiModelCatalog.DisplayName(SelectedProvider.Kind));

    public AssistantProposal? PendingProposal => _pendingProposal;

    public AiAssistantViewModel(
        Func<LabelDocument> getDocument,
        Func<long> getEpoch,
        Func<LabelCheckOptions> getCheckOptions,
        Func<AssistantProposal, string?> applyProposal,
        Func<UserSettings> getSettings,
        Func<UserSettings, string?> saveSettings,
        Action<string> notify,
        IZplRenderer renderer,
        Core.Media.UserMediaStore? userMediaStore = null,
        IAiSecretStore? secretStore = null,
        IAiChatClientFactory? clientFactory = null)
    {
        _getDocument = getDocument;
        _getEpoch = getEpoch;
        _getCheckOptions = getCheckOptions;
        _applyProposal = applyProposal;
        _getSettings = getSettings;
        _saveSettings = saveSettings;
        _notify = notify;
        _secretStore = secretStore ?? new DpapiAiSecretStore();
        _clientFactory = clientFactory ?? new DefaultAiChatClientFactory();
        _engine = new LabelAssistantEngine(new AiToolContext(renderer: renderer, userMediaStore: userMediaStore));

        _initializing = true;
        try
        {
            UserSettings settings = _getSettings();
            AiProviderKind providerKind = AiModelCatalog.ParseProvider(settings.AiAssistantProvider);
            SelectedProvider = Providers.First(p => p.Kind == providerKind);
            PopulateModels(providerKind, settings.AiAssistantModel);
            CustomEndpoint = settings.AiAssistantCustomEndpoint ?? string.Empty;
            IncludeSampleValues = settings.AiAssistantIncludeSampleValues;
            HasApiKey = _secretStore.HasSecret(AiModelCatalog.SecretKeyName(providerKind));
            IsSettingsExpanded = !HasApiKey;
        }
        finally
        {
            _initializing = false;
        }

        Localizer.Instance.LanguageChanged += OnLanguageChanged;
        RefreshDisclosure();
    }

    private void OnLanguageChanged(string _)
    {
        OnPropertyChanged(nameof(ApiKeyStatusText));
        OnPropertyChanged(nameof(Providers));
        OnPropertyChanged(nameof(SelectedProvider));
    }

    partial void OnSelectedProviderChanged(AiProviderOption value)
    {
        if (_initializing)
        {
            return;
        }

        PopulateModels(value.Kind, preferredModelId: null);
        HasApiKey = _secretStore.HasSecret(AiModelCatalog.SecretKeyName(value.Kind));
        ApiKeyInput = string.Empty;
        PersistSettings();
        RefreshDisclosure();
    }

    partial void OnSelectedModelChanged(AiModelOption? value)
    {
        if (_initializing || value is null)
        {
            return;
        }

        PersistSettings();
        RefreshDisclosure();
    }

    partial void OnCustomEndpointChanged(string value)
    {
        if (_initializing)
        {
            return;
        }

        PersistSettings();
    }

    partial void OnIncludeSampleValuesChanged(bool value)
    {
        if (_initializing)
        {
            return;
        }

        PersistSettings();
        RefreshDisclosure();
    }

    partial void OnIncludeLabelImageChanged(bool value)
    {
        if (_initializing)
        {
            return;
        }

        RefreshDisclosure();
    }

    public void RefreshDisclosure()
    {
        _disclosureText = null;
        // A bound control reads the text as soon as it is told of a change.
        if (IsDisclosureShown)
        {
            OnPropertyChanged(nameof(DisclosureText));
        }
    }

    private string DescribeDisclosure()
    {
        string modelId = SelectedModel?.Id ?? AiModelCatalog.DefaultModelFor(SelectedProvider.Kind);
        return AssistantDisclosure.Describe(
            _getDocument(),
            IncludeSampleValues,
            IncludeLabelImage,
            SelectedProvider.Kind,
            modelId).Summary;
    }

    public void OnDocumentReplaced()
    {
        if (_pendingProposal is not null)
        {
            ClearProposal();
            StatusNote = Localizer.T("Ai.ProposalCleared");
        }

        RefreshDisclosure();
    }

    [RelayCommand]
    private void SaveApiKey()
    {
        string key = ApiKeyInput.Trim();
        if (string.IsNullOrEmpty(key))
        {
            StatusNote = Localizer.T("Ai.PasteKeyFirst");
            return;
        }

        string secretName = AiModelCatalog.SecretKeyName(SelectedProvider.Kind);
        string? error = _secretStore.SaveSecret(secretName, key);
        ApiKeyInput = string.Empty;
        if (error is not null)
        {
            StatusNote = Localizer.F("Ai.SaveKeyError", error);
            return;
        }

        HasApiKey = _secretStore.HasSecret(secretName);
        IsSettingsExpanded = false;
        StatusNote = Localizer.F("Ai.SaveKeySuccess", AiModelCatalog.DisplayName(SelectedProvider.Kind));
        OnPropertyChanged(nameof(ShowEmptyState));
        _notify(StatusNote);
    }

    [RelayCommand(CanExecute = nameof(CanClearApiKey))]
    private void ClearApiKey()
    {
        string secretName = AiModelCatalog.SecretKeyName(SelectedProvider.Kind);
        string? error = _secretStore.DeleteSecret(secretName);
        ApiKeyInput = string.Empty;
        if (error is not null)
        {
            StatusNote = Localizer.F("Ai.ClearKeyError", error);
            return;
        }

        HasApiKey = false;
        IsSettingsExpanded = true;
        StatusNote = Localizer.F("Ai.ClearKeySuccess", AiModelCatalog.DisplayName(SelectedProvider.Kind));
        OnPropertyChanged(nameof(ShowEmptyState));
        _notify(StatusNote);
    }

    private bool CanClearApiKey() => HasApiKey;

    private bool CanSendPrompt() => !IsBusy && !string.IsNullOrWhiteSpace(PromptText);

    [RelayCommand(CanExecute = nameof(CanSendPrompt))]
    public async Task SendPromptAsync()
    {
        string prompt = PromptText.Trim();
        if (string.IsNullOrEmpty(prompt) || IsBusy)
        {
            return;
        }

        string secretName = AiModelCatalog.SecretKeyName(SelectedProvider.Kind);
        string? apiKey = _secretStore.LoadSecret(secretName);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            HasApiKey = false;
            IsSettingsExpanded = true;
            StatusNote = Localizer.F("Ai.MissingKey", AiModelCatalog.DisplayName(SelectedProvider.Kind));
            Messages.Add(new AssistantChatEntry(Localizer.T("Ai.RoleError"), StatusNote, IsError: true));
            OnPropertyChanged(nameof(ShowEmptyState));
            return;
        }

        string modelId = SelectedModel?.Id ?? AiModelCatalog.DefaultModelFor(SelectedProvider.Kind);
        // The worker may still be rendering while the operator edits the canvas.
        LabelDocument snapshot = LabelDocumentJson.Deserialize(LabelDocumentJson.Serialize(_getDocument()));
        long epoch = _getEpoch();
        LabelCheckOptions checkOptions = _getCheckOptions();
        bool includeSamples = IncludeSampleValues;
        bool includeImage = IncludeLabelImage;
        string? endpoint = string.IsNullOrWhiteSpace(CustomEndpoint) ? null : CustomEndpoint.Trim();

        Messages.Add(new AssistantChatEntry(Localizer.T("Ai.RoleYou"), prompt));
        PromptText = string.Empty;
        StatusNote = Localizer.F("Ai.Thinking", modelId);
        ClearProposal();
        IsBusy = true;
        OnPropertyChanged(nameof(ShowEmptyState));

        _activeTurnCts?.Dispose();
        _activeTurnCts = new CancellationTokenSource();
        CancellationToken ct = _activeTurnCts.Token;

        try
        {
            IAiChatClient client = _clientFactory.Create(SelectedProvider.Kind, apiKey, endpoint);
            AssistantTurnResult result = await Task.Run(
                () => _engine.RunTurnAsync(
                    client,
                    modelId,
                    snapshot,
                    prompt,
                    includeSampleValues: includeSamples,
                    includeLabelImage: includeImage,
                    sourceEpoch: epoch,
                    checkOptions: checkOptions,
                    cancellationToken: ct),
                ct).ConfigureAwait(true);

            if (epoch != _getEpoch())
            {
                StatusNote = Localizer.T("Ai.ProposalCleared");
                return;
            }
            if (result.WasCancelled)
            {
                StatusNote = Localizer.T("Ai.Cancelled");
                Messages.Add(new AssistantChatEntry(Localizer.T("Ai.RoleAssistant"), StatusNote));
                return;
            }

            if (!result.Success)
            {
                StatusNote = result.ErrorMessage ?? Localizer.T("Ai.Failed");
                Messages.Add(new AssistantChatEntry(Localizer.T("Ai.RoleError"), StatusNote, IsError: true));
                return;
            }

            string meta = BuildTurnMeta(result);
            Messages.Add(new AssistantChatEntry(Localizer.T("Ai.RoleAssistant"), result.ReplyText, meta));

            if (result.Proposal is { } proposal)
            {
                SetPendingProposal(proposal);
                StatusNote = Localizer.F("Ai.ProposedEditsNote", proposal.Ops.Count);
            }
            else
            {
                StatusNote = Localizer.T("Ai.Ready");
            }
        }
        catch (OperationCanceledException)
        {
            StatusNote = Localizer.T("Ai.Cancelled");
            Messages.Add(new AssistantChatEntry(Localizer.T("Ai.RoleAssistant"), StatusNote));
        }
        catch (Exception ex)
        {
            StatusNote = ex.Message;
            Messages.Add(new AssistantChatEntry(Localizer.T("Ai.RoleError"), ex.Message, IsError: true));
        }
        finally
        {
            IsBusy = false;
            _activeTurnCts?.Dispose();
            _activeTurnCts = null;
            OnPropertyChanged(nameof(ShowEmptyState));
        }
    }

    private bool CanCancelTurn() => IsBusy;

    [RelayCommand(CanExecute = nameof(CanCancelTurn))]
    public void CancelTurn() => CancelActiveTurn();

    public void CancelActiveTurn()
    {
        try
        {
            _activeTurnCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private bool CanActOnProposal() => HasPendingProposal && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanActOnProposal))]
    public void ApplyProposal()
    {
        if (_pendingProposal is not { } proposal)
        {
            return;
        }

        string? error = _applyProposal(proposal);
        if (error is not null)
        {
            StatusNote = error;
            Messages.Add(new AssistantChatEntry(Localizer.T("Ai.RoleError"), error, IsError: true));
            return;
        }

        int count = proposal.Ops.Count;
        ClearProposal();
        StatusNote = Localizer.F("Ai.AppliedEdits", count);
        RefreshDisclosure();
        _notify(StatusNote);
    }

    [RelayCommand(CanExecute = nameof(CanActOnProposal))]
    public void DiscardProposal()
    {
        if (_pendingProposal is null)
        {
            return;
        }

        ClearProposal();
        StatusNote = Localizer.T("Ai.DiscardedEdits");
        _notify(StatusNote);
    }

    [RelayCommand]
    private void ClearChat()
    {
        Messages.Clear();
        StatusNote = string.Empty;
        OnPropertyChanged(nameof(ShowEmptyState));
    }

    private void SetPendingProposal(AssistantProposal proposal)
    {
        ClearProposal();
        _pendingProposal = proposal;
        ProposalSummary = Localizer.F("Ai.ProposalSummary", proposal.Ops.Count);
        int errors = proposal.Findings.Count(f => f.Severity == FindingSeverity.Error);
        int warnings = proposal.Findings.Count(f => f.Severity == FindingSeverity.Warning);
        ProposalFindingsSummary = errors == 0 && warnings == 0
            ? Localizer.T("Ai.ChecksClean")
            : Localizer.F("Ai.ChecksCounts", errors, warnings);

        foreach (string summary in proposal.OpSummaries)
        {
            ProposalOps.Add(summary);
        }

        BeforePreview = DecodeBitmap(proposal.BeforePng);
        AfterPreview = DecodeBitmap(proposal.AfterPng);
        HasPendingProposal = true;
        OnPropertyChanged(nameof(ShowEmptyState));
    }

    private void ClearProposal()
    {
        _pendingProposal = null;
        HasPendingProposal = false;
        ProposalSummary = string.Empty;
        ProposalFindingsSummary = string.Empty;
        ProposalOps.Clear();
        BeforePreview?.Dispose();
        BeforePreview = null;
        AfterPreview?.Dispose();
        AfterPreview = null;
    }

    private void PopulateModels(AiProviderKind provider, string? preferredModelId)
    {
        AvailableModels.Clear();
        foreach (AiModelOption model in AiModelCatalog.ModelsFor(provider))
        {
            AvailableModels.Add(model);
        }

        SelectedModel = AvailableModels.FirstOrDefault(m =>
                string.Equals(m.Id, preferredModelId, StringComparison.OrdinalIgnoreCase))
            ?? AvailableModels.FirstOrDefault(m => m.IsDefault)
            ?? AvailableModels.FirstOrDefault();
    }

    private void PersistSettings()
    {
        UserSettings updated = _getSettings() with
        {
            AiAssistantProvider = AiModelCatalog.ToId(SelectedProvider.Kind),
            AiAssistantModel = SelectedModel?.Id ?? AiModelCatalog.DefaultModelFor(SelectedProvider.Kind),
            AiAssistantCustomEndpoint = string.IsNullOrWhiteSpace(CustomEndpoint) ? null : CustomEndpoint.Trim(),
            AiAssistantIncludeSampleValues = IncludeSampleValues,
        };
        if (_saveSettings(updated) is { } error)
        {
            _notify(Localizer.F("Status.CouldNotSaveSettings", error));
        }
    }

    private static string BuildTurnMeta(AssistantTurnResult result)
    {
        var parts = new List<string>();
        if (result.ToolCallsExecuted > 0)
        {
            parts.Add(Localizer.F("Ai.MetaToolCalls", result.ToolCallsExecuted));
        }

        if (result.InputTokens > 0 || result.OutputTokens > 0)
        {
            parts.Add(Localizer.F("Ai.MetaTokens", result.InputTokens, result.OutputTokens));
        }

        return string.Join(" · ", parts);
    }

    private static Bitmap? DecodeBitmap(byte[] png)
    {
        if (png.Length == 0)
        {
            return null;
        }

        using var ms = new MemoryStream(png);
        return new Bitmap(ms);
    }

    public void Dispose()
    {
        Localizer.Instance.LanguageChanged -= OnLanguageChanged;
        CancelActiveTurn();
        _activeTurnCts?.Dispose();
        _activeTurnCts = null;
        ClearProposal();
    }
}
