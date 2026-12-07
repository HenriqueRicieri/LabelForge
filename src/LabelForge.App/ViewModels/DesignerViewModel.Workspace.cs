using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using LabelForge.App.Localization;

namespace LabelForge.App.ViewModels;

public partial class DesignerViewModel
{
    private string _languagePreference = SupportedLanguages.Auto;

    public string LanguagePreference => _languagePreference;

    public bool IsLanguageAuto => string.Equals(_languagePreference, SupportedLanguages.Auto, StringComparison.Ordinal);

    public bool IsLanguageEnglish => string.Equals(_languagePreference, SupportedLanguages.English, StringComparison.Ordinal);

    public bool IsLanguagePortuguese => string.Equals(_languagePreference, SupportedLanguages.PortugueseBrazil, StringComparison.Ordinal);

    public bool IsLanguageSpanish => string.Equals(_languagePreference, SupportedLanguages.Spanish, StringComparison.Ordinal);

    public void SetLanguagePreference(string? preference, CultureInfo? systemCulture = null)
    {
        string normalized = SupportedLanguages.Normalize(preference);
        _languagePreference = normalized;
        _settings = _settings with { Language = normalized };
        string? error = _settingsStore.Save(_settings);
        if (error is not null)
        {
            StatusText = Localizer.F("Status.CouldNotSaveSettings", error);
        }

        NotifyLanguagePreferenceChanged();
        Localizer.Instance.SetLanguage(normalized, systemCulture);
    }

    private void NotifyLanguagePreferenceChanged()
    {
        OnPropertyChanged(nameof(LanguagePreference));
        OnPropertyChanged(nameof(IsLanguageAuto));
        OnPropertyChanged(nameof(IsLanguageEnglish));
        OnPropertyChanged(nameof(IsLanguagePortuguese));
        OnPropertyChanged(nameof(IsLanguageSpanish));
    }

    private void OnLanguageChanged(string _)
    {
        NotifyLanguagePreferenceChanged();
        OnPropertyChanged(nameof(DocumentName));
        OnPropertyChanged(nameof(SetupSummary));
        OnPropertyChanged(nameof(WorkspaceMessages));
        OnPropertyChanged(nameof(WorkspaceStatus));
        OnPropertyChanged(nameof(HasWorkspaceMessages));
        OnPropertyChanged(nameof(AlignTargetName));
        OnPropertyChanged(nameof(SnapSummary));
        OnPropertyChanged(nameof(OutlineHeader));
        OnPropertyChanged(nameof(PreflightSummary));
        OnPropertyChanged(nameof(BarcodeDecodeScopeNote));
        OnPropertyChanged(nameof(LengthHint));
        OnPropertyChanged(nameof(AcrossHint));
        OnPropertyChanged(nameof(CutHint));
        OnPropertyChanged(nameof(MirrorHint));
        OnPropertyChanged(nameof(NewMediaSizeText));
        OnPropertyChanged(nameof(CsvRecordLabel));
        OnPropertyChanged(nameof(CatalogItemsSummary));
        OnPropertyChanged(nameof(MediaHandlingOptions));
        OnPropertyChanged(nameof(SelectedMediaHandling));
        OnPropertyChanged(nameof(TextEncodings));
        OnPropertyChanged(nameof(SelectedTextEncoding));
        RefreshReadout();
        _outlineSignature = null;
        RefreshOutline();
        _variablesDocument = null;
        RefreshVariables();
        RebuildFindingsList();
        if (Selection.Count == 1)
        {
            SelectionProperties = CreatePropertiesEditor(Selection.Primary);
        }
    }

    [ObservableProperty] private bool _showCanvasPerformance;
    [ObservableProperty] private bool _showElementOutlines;
    [ObservableProperty] private bool _showPrinterDotGrid = true;

    public string SetupSummary =>
        System.FormattableString.Invariant($"{WidthCm:0.###} x {HeightCm:0.###} cm  |  {SelectedDensity}")
        + (Document.IsContinuous ? Localizer.T("SetupSummary.Continuous") : "")
        + (IsMultiAcross ? Localizer.F("SetupSummary.Across", Document.LabelsAcross) : "")
        + (SelectedPrinter is { IsAny: false } p ? $"  |  {p.ModelName}" : "")
        + (Document.TextEncoding == Core.Model.TextEncodingMode.Legacy850 ? "  |  CP850" : "");

    /// <summary>What the bar under the canvas reports, first one shown. A message a
    /// command just held (a failed save, an export) comes before the standing warnings,
    /// which would otherwise hide it for as long as they stand; a render diagnosis or
    /// a released message goes last, as before.</summary>
    public IReadOnlyList<string> WorkspaceMessages => (_statusHeld
        ? new[]
        {
            StatusText, PrinterWarning, ValidationWarning, PlacementWarning,
            UnknownFieldWarning, VariableWarning,
        }
        : new[]
        {
            PrinterWarning, ValidationWarning, PlacementWarning,
            UnknownFieldWarning, VariableWarning, StatusText,
        }).Where(message => !string.IsNullOrWhiteSpace(message)).Distinct().ToArray();

    public bool HasWorkspaceMessages => WorkspaceMessages.Count > 0;

    /// <summary>The one line the bar shows. A held message leads, and the first standing
    /// warning rides beside it: opening a label is exactly when its warnings are news, and
    /// "Opened ..." alone hid them behind Details until the next edit.</summary>
    public string WorkspaceStatus
    {
        get
        {
            IReadOnlyList<string> messages = WorkspaceMessages;
            return messages.Count switch
            {
                0 => Localizer.T("Common.Ready"),
                > 1 when _statusHeld => $"{messages[0]} | {messages[1]}",
                _ => messages[0],
            };
        }
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        string? centimeters = e.PropertyName switch
        {
            nameof(WidthMm) => nameof(WidthCm),
            nameof(HeightMm) => nameof(HeightCm),
            nameof(ContinuousMarginMm) => nameof(ContinuousMarginCm),
            nameof(CornerRadiusMm) => nameof(CornerRadiusCm),
            nameof(AcrossGapMm) => nameof(AcrossGapCm),
            nameof(NewMediaRadiusMm) => nameof(NewMediaRadiusCm),
            nameof(GridPitchMm) => nameof(GridPitchCm),
            _ => null,
        };
        if (centimeters is not null)
        {
            base.OnPropertyChanged(new PropertyChangedEventArgs(centimeters));
        }

        if (e.PropertyName is nameof(Document) or nameof(WidthMm) or nameof(HeightMm)
            or nameof(SelectedDensity) or nameof(IsContinuous) or nameof(LabelsAcross)
            or nameof(SelectedPrinter) or nameof(SelectedTextEncoding) or nameof(CanvasRevision))
        {
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(SetupSummary)));
        }

        if (e.PropertyName is nameof(PrinterWarning) or nameof(ValidationWarning)
            or nameof(PlacementWarning) or nameof(UnknownFieldWarning)
            or nameof(VariableWarning) or nameof(StatusText))
        {
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(WorkspaceMessages)));
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(WorkspaceStatus)));
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(HasWorkspaceMessages)));
        }
    }
}
