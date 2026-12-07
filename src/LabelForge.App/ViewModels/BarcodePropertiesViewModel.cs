using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LabelForge.App.Localization;
using LabelForge.Core.Editing;
using LabelForge.Core.Model;

namespace LabelForge.App.ViewModels;

/// <summary>A friendly label for a ZPL field orientation.</summary>
public sealed partial class BarcodePropertiesViewModel : ElementPropertiesViewModel
{
    private readonly BarcodeElement _barcode;

    public BarcodePropertiesViewModel(BarcodeElement element, LabelDocument document, Action<string> edited)
        : base(element, document, edited) => _barcode = element;

    public override string TypeName => Localizer.T("Elem.Barcode");

    public IReadOnlyList<BarcodeSymbology> Symbologies { get; } = Enum.GetValues<BarcodeSymbology>();

    public BarcodeSymbology Symbology
    {
        get => _barcode.Symbology;
        set
        {
            Edit(_barcode.Symbology, value, v => _barcode.Symbology = v);
            OnPropertyChanged(nameof(UsesRatio));
            OnPropertyChanged(nameof(IsInterleaved));
            NotifyDataChanged();
        }
    }

    public bool IsInterleaved => _barcode.Symbology == BarcodeSymbology.Interleaved2of5;

    /// <summary>The two symbologies whose bars come in two widths, so ^BY's ratio means
    /// something to them.</summary>
    public bool UsesRatio =>
        _barcode.Symbology is BarcodeSymbology.Code39 or BarcodeSymbology.Interleaved2of5;

    public string Data
    {
        get => _barcode.Data;
        set
        {
            Edit(_barcode.Data, value ?? string.Empty, v => _barcode.Data = v);
            NotifyDataChanged();
        }
    }

    /// <summary>A design-time message when the data cannot be encoded, else empty.</summary>
    public string Warning =>
        Core.Zpl.BarcodeValidator.Validate(_barcode, Document.Markers) ?? string.Empty;

    public bool HasWarning => Warning.Length > 0;

    /// <summary>
    /// ^B2's check-digit parameter. Only Interleaved 2 of 5 has the choice, which is why
    /// the row is hidden for everything else rather than shown and ignored.
    /// </summary>
    public bool AddCheckDigit
    {
        get => _barcode.AddCheckDigit;
        set
        {
            Edit(_barcode.AddCheckDigit, value, v => _barcode.AddCheckDigit = v);
            NotifyDataChanged();
        }
    }

    /// <summary>
    /// What the label will scan as and where its check digit comes from. Not a warning:
    /// a printer-side check digit is normal and correct, it is just invisible, and the
    /// number a person checks against a purchase order is never the string in the data
    /// box for EAN-13 or UPC-A.
    /// </summary>
    public string CheckDigitInfo => Core.Zpl.BarcodeCheckDigit.Describe(_barcode);

    public bool HasCheckDigitInfo => CheckDigitInfo.Length > 0;

    /// <summary>True when the check digit can be written into the data, which is the one
    /// place the designer, the preview and a scanner all agree about it.</summary>
    public bool CanAddCheckDigit => Core.Zpl.BarcodeCheckDigit.Complete(_barcode) is not null;

    [RelayCommand]
    private void AppendCheckDigit()
    {
        if (Core.Zpl.BarcodeCheckDigit.Complete(_barcode) is { } completed)
        {
            Data = completed;
            OnPropertyChanged(nameof(Data));
        }
    }

    private void NotifyDataChanged()
    {
        OnPropertyChanged(nameof(Warning));
        OnPropertyChanged(nameof(HasWarning));
        OnPropertyChanged(nameof(CheckDigitInfo));
        OnPropertyChanged(nameof(HasCheckDigitInfo));
        OnPropertyChanged(nameof(CanAddCheckDigit));
        NotifyGs1Changed();
    }

    public decimal Height
    {
        get => FromDots(_barcode.HeightDots);
        set => Edit(_barcode.HeightDots, Math.Max(ToDots(value), 10), v => _barcode.HeightDots = v);
    }

    public decimal ModuleWidth
    {
        get => _barcode.ModuleWidthDots;
        set => Edit(_barcode.ModuleWidthDots, Math.Clamp((int)value, 1, 10), v => _barcode.ModuleWidthDots = v);
    }

    /// <summary>Wide-to-narrow ratio, used by Code 39 and Interleaved 2 of 5.</summary>
    public decimal Ratio
    {
        get => (decimal)_barcode.WideBarRatio;
        set => Edit(_barcode.WideBarRatio, Math.Clamp((double)value, 2.0, 3.0), v => _barcode.WideBarRatio = v);
    }

    public bool Interpretation
    {
        get => _barcode.PrintInterpretationLine;
        set => Edit(_barcode.PrintInterpretationLine, value, v => _barcode.PrintInterpretationLine = v);
    }

    /// <summary>
    /// True when the data is a GS1-128 payload rather than plain content, which is what
    /// the opening FNC1 says. Only Code 128 carries one.
    /// </summary>
    public bool IsGs1 =>
        _barcode.Symbology == BarcodeSymbology.Code128 &&
        Core.Zpl.Gs1Payload.IsGs1(_barcode.Data);

    /// <summary>
    /// The payload broken into its application identifiers.
    ///
    /// Worth showing even when something upstream assembled the data, because that is
    /// exactly when nobody has read it: a run of digits with no separators in it is not
    /// something a person can check by eye, and the bracketed form is.
    /// </summary>
    public string Gs1Breakdown => IsGs1
        ? string.Join(" ", Core.Zpl.Gs1Payload.Read(_barcode.Data).Fields
            .Select(f => $"({f.Code}){f.Value}"))
        : string.Empty;

    /// <summary>
    /// What is structurally wrong with the payload.
    ///
    /// The one that matters is a variable-length value with nothing after it to say where
    /// it stops, because that does not fail: the scanner reads it and whatever follows as
    /// one value, and the label looks perfect while carrying the wrong data.
    /// </summary>
    public string Gs1Warning => IsGs1
        ? string.Join(" ", Core.Zpl.Gs1Payload.Read(_barcode.Data).Problems)
        : string.Empty;

    public bool HasGs1Warning => Gs1Warning.Length > 0;

    private void NotifyGs1Changed()
    {
        OnPropertyChanged(nameof(IsGs1));
        OnPropertyChanged(nameof(Gs1Breakdown));
        OnPropertyChanged(nameof(Gs1Warning));
        OnPropertyChanged(nameof(HasGs1Warning));
    }
}

public sealed partial class QrPropertiesViewModel : ElementPropertiesViewModel
{
    private readonly QrCodeElement _qr;
    private string _dlDomain = Core.Zpl.Gs1DigitalLink.DefaultDomain;
    private string _dlGtin = string.Empty;
    private string _dlLot = string.Empty;
    private string _dlSerial = string.Empty;
    private string _dlExpiry = string.Empty;
    private string _dlExtraAis = string.Empty;

    public QrPropertiesViewModel(QrCodeElement element, LabelDocument document, Action<string> edited)
        : base(element, document, edited)
    {
        _qr = element;
        SyncBuilderFromData();
    }

    public override string TypeName => Localizer.T("Elem.QrCode");

    public IReadOnlyList<QrErrorCorrection> ErrorCorrections { get; } = Enum.GetValues<QrErrorCorrection>();

    public string Data
    {
        get => _qr.Data;
        set
        {
            Edit(_qr.Data, value ?? string.Empty, v => _qr.Data = v);
            SyncBuilderFromData();
            NotifyDigitalLinkChanged();
        }
    }

    public decimal Magnification
    {
        get => _qr.Magnification;
        set => Edit(_qr.Magnification, Math.Clamp((int)value, 1, 10), v => _qr.Magnification = v);
    }

    public QrErrorCorrection ErrorCorrection
    {
        get => _qr.ErrorCorrection;
        set => Edit(_qr.ErrorCorrection, value, v => _qr.ErrorCorrection = v);
    }

    public bool IsDigitalLink =>
        Core.Zpl.Gs1DigitalLink.TryParse(_qr.Data, out _, Document.Markers);

    public string DigitalLinkBreakdown =>
        Core.Zpl.Gs1DigitalLink.TryParse(_qr.Data, out Core.Zpl.Gs1DigitalLinkReading? dl, Document.Markers) && dl is not null
            ? string.Join(" ", dl.Fields.Select(f => $"({f.Code}){f.Value}"))
            : string.Empty;

    public string DigitalLinkWarning =>
        Core.Zpl.Gs1DigitalLink.TryParse(_qr.Data, out Core.Zpl.Gs1DigitalLinkReading? dl, Document.Markers) && dl is not null
            ? string.Join(" ", dl.Problems)
            : string.Empty;

    public bool HasDigitalLinkWarning => DigitalLinkWarning.Length > 0;

    public string DigitalLinkDomain
    {
        get => _dlDomain;
        set => SetProperty(ref _dlDomain, value ?? string.Empty);
    }

    public string DigitalLinkGtin
    {
        get => _dlGtin;
        set => SetProperty(ref _dlGtin, value ?? string.Empty);
    }

    public string DigitalLinkLot
    {
        get => _dlLot;
        set => SetProperty(ref _dlLot, value ?? string.Empty);
    }

    public string DigitalLinkSerial
    {
        get => _dlSerial;
        set => SetProperty(ref _dlSerial, value ?? string.Empty);
    }

    public string DigitalLinkExpiry
    {
        get => _dlExpiry;
        set => SetProperty(ref _dlExpiry, value ?? string.Empty);
    }

    public string DigitalLinkExtraAis
    {
        get => _dlExtraAis;
        set => SetProperty(ref _dlExtraAis, value ?? string.Empty);
    }

    [RelayCommand]
    private void ApplyDigitalLink()
    {
        var fields = new List<Core.Zpl.Gs1Field>();
        if (!string.IsNullOrWhiteSpace(_dlGtin))
        {
            fields.Add(new Core.Zpl.Gs1Field("01", _dlGtin.Trim()));
        }

        if (!string.IsNullOrWhiteSpace(_dlLot))
        {
            fields.Add(new Core.Zpl.Gs1Field("10", _dlLot.Trim()));
        }

        if (!string.IsNullOrWhiteSpace(_dlSerial))
        {
            fields.Add(new Core.Zpl.Gs1Field("21", _dlSerial.Trim()));
        }

        if (!string.IsNullOrWhiteSpace(_dlExpiry))
        {
            fields.Add(new Core.Zpl.Gs1Field("17", _dlExpiry.Trim()));
        }

        if (!string.IsNullOrWhiteSpace(_dlExtraAis) &&
            Core.Zpl.Gs1Payload.TryParseBracketed(_dlExtraAis, out IReadOnlyList<Core.Zpl.Gs1Field> extra))
        {
            fields.AddRange(extra);
        }

        if (!fields.Any(f => Core.Zpl.Gs1DigitalLink.IsPrimaryKey(f.Code)))
        {
            return;
        }

        string uri = Core.Zpl.Gs1DigitalLink.Build(fields, _dlDomain, Document.Markers);
        Edit(_qr.Data, uri, v => _qr.Data = v);
        OnPropertyChanged(nameof(Data));
        NotifyDigitalLinkChanged();
    }

    private void SyncBuilderFromData()
    {
        if (!Core.Zpl.Gs1DigitalLink.TryParse(_qr.Data, out Core.Zpl.Gs1DigitalLinkReading? dl, Document.Markers) || dl is null)
        {
            return;
        }

        string domain = dl.BaseUrl;
        if (domain.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            domain = domain["https://".Length..];
        }

        _dlDomain = domain;
        _dlGtin = dl.Fields.FirstOrDefault(f => f.Code == "01")?.Value ?? string.Empty;
        _dlLot = dl.Fields.FirstOrDefault(f => f.Code == "10")?.Value ?? string.Empty;
        _dlSerial = dl.Fields.FirstOrDefault(f => f.Code == "21")?.Value ?? string.Empty;
        _dlExpiry = dl.Fields.FirstOrDefault(f => f.Code == "17")?.Value ?? string.Empty;
        var extra = dl.Fields.Where(f => f.Code is not ("01" or "10" or "21" or "17")).ToList();
        _dlExtraAis = extra.Count > 0
            ? string.Concat(extra.Select(f => $"({f.Code}){f.Value}"))
            : string.Empty;

        OnPropertyChanged(nameof(DigitalLinkDomain));
        OnPropertyChanged(nameof(DigitalLinkGtin));
        OnPropertyChanged(nameof(DigitalLinkLot));
        OnPropertyChanged(nameof(DigitalLinkSerial));
        OnPropertyChanged(nameof(DigitalLinkExpiry));
        OnPropertyChanged(nameof(DigitalLinkExtraAis));
    }

    private void NotifyDigitalLinkChanged()
    {
        OnPropertyChanged(nameof(IsDigitalLink));
        OnPropertyChanged(nameof(DigitalLinkBreakdown));
        OnPropertyChanged(nameof(DigitalLinkWarning));
        OnPropertyChanged(nameof(HasDigitalLinkWarning));
    }
}

public sealed class DataMatrixPropertiesViewModel : ElementPropertiesViewModel
{
    private readonly DataMatrixElement _dm;

    public DataMatrixPropertiesViewModel(DataMatrixElement element, LabelDocument document, Action<string> edited)
        : base(element, document, edited) => _dm = element;

    public override string TypeName => Localizer.T("Elem.DataMatrix");

    public string Data
    {
        get => _dm.Data;
        set
        {
            Edit(_dm.Data, value ?? string.Empty, v => _dm.Data = v);
            NotifyGs1Changed();
        }
    }

    public decimal ModuleSize
    {
        get => _dm.ModuleSizeDots;
        set => Edit(_dm.ModuleSizeDots, Math.Clamp((int)value, 1, 20), v => _dm.ModuleSizeDots = v);
    }

    public IReadOnlyList<DataMatrixAspectRatio> AspectRatios { get; } = Enum.GetValues<DataMatrixAspectRatio>();

    public DataMatrixAspectRatio AspectRatio
    {
        get => _dm.AspectRatio;
        set
        {
            Edit(_dm.AspectRatio, value, v => _dm.AspectRatio = v);
            OnPropertyChanged(nameof(IsRectangular));
        }
    }

    public bool IsRectangular => _dm.AspectRatio == DataMatrixAspectRatio.Rectangular;

    public bool IsGs1
    {
        get => _dm.IsGs1;
        set
        {
            Edit(_dm.IsGs1, value, v => _dm.IsGs1 = v);
            NotifyGs1Changed();
        }
    }

    public string Gs1Breakdown => IsGs1
        ? string.Join(" ", Core.Zpl.Gs1Payload.ReadDataMatrix(_dm.Data, Core.Zpl.Gs1Payload.DataMatrixEscape, Document.Markers)
            .Fields.Select(f => $"({f.Code}){f.Value}"))
        : string.Empty;

    public string Gs1Warning => IsGs1
        ? string.Join(" ", Core.Zpl.Gs1Payload.ReadDataMatrix(_dm.Data, Core.Zpl.Gs1Payload.DataMatrixEscape, Document.Markers).Problems)
        : string.Empty;

    public bool HasGs1Warning => Gs1Warning.Length > 0;

    private void NotifyGs1Changed()
    {
        OnPropertyChanged(nameof(Gs1Breakdown));
        OnPropertyChanged(nameof(Gs1Warning));
        OnPropertyChanged(nameof(HasGs1Warning));
    }
}

public sealed class Pdf417PropertiesViewModel : ElementPropertiesViewModel
{
    private readonly Pdf417Element _pdf;

    public Pdf417PropertiesViewModel(Pdf417Element element, LabelDocument document, Action<string> edited)
        : base(element, document, edited) => _pdf = element;

    public override string TypeName => Localizer.T("Elem.Pdf417");

    public string Data
    {
        get => _pdf.Data;
        set
        {
            Edit(_pdf.Data, value ?? string.Empty, v => _pdf.Data = v);
            OnShapeChanged();
        }
    }

    public decimal ModuleWidth
    {
        get => _pdf.ModuleWidthDots;
        set
        {
            Edit(_pdf.ModuleWidthDots, Math.Clamp((int)value, 1, 10), v => _pdf.ModuleWidthDots = v);
            OnShapeChanged();
        }
    }

    public decimal RowHeight
    {
        get => FromDots(_pdf.RowHeightDots);
        set
        {
            Edit(_pdf.RowHeightDots, Math.Max(ToDots(value), 1), v => _pdf.RowHeightDots = v);
            OnShapeChanged();
        }
    }

    public decimal SecurityLevel
    {
        get => _pdf.SecurityLevel;
        set
        {
            Edit(_pdf.SecurityLevel, Math.Clamp((int)value, 0, 8), v => _pdf.SecurityLevel = v);
            OnShapeChanged();
        }
    }

    /// <summary>Data columns, with 0 shown as "Automatic" by the view's minimum-zero
    /// spinner. Kept as a number rather than a checkbox plus a number, because that is
    /// what the ZPL parameter is.</summary>
    public decimal Columns
    {
        get => _pdf.DataColumns;
        set
        {
            Edit(
                _pdf.DataColumns,
                Math.Clamp((int)value, 0, Pdf417Metrics.MaxColumns),
                v => _pdf.DataColumns = v);
            OnShapeChanged();
        }
    }

    public bool Truncate
    {
        get => _pdf.Truncate;
        set
        {
            Edit(_pdf.Truncate, value, v => _pdf.Truncate = v);
            OnShapeChanged();
        }
    }

    /// <summary>The shape the symbol is expected to take, so the numbers above are not
    /// the only feedback for a parameter whose effect is a whole layout.</summary>
    public string ShapeInfo
    {
        get
        {
            Pdf417Shape shape = Pdf417Metrics.Measure(_pdf);
            string columns = shape.Columns == 1
                ? Localizer.T("Pdf417.ColSingle")
                : Localizer.F("Pdf417.ColPlural", shape.Columns);
            string rows = shape.Rows == 1
                ? Localizer.T("Pdf417.RowSingle")
                : Localizer.F("Pdf417.RowPlural", shape.Rows);
            return shape.ColumnsAreAutomatic
                ? Localizer.F("Pdf417.ShapeAuto", columns, rows, FromDots(shape.WidthDots), FromDots(shape.HeightDots), UnitSuffix)
                : Localizer.F("Pdf417.ShapeFixed", columns, rows, FromDots(shape.WidthDots), FromDots(shape.HeightDots), UnitSuffix);
        }
    }

    /// <summary>
    /// What the preview cannot promise. Automatic columns are the printer's own
    /// aspect-ratio choice, so the offline render is one plausible shape rather than
    /// the shape; over capacity, there is no symbol at all to draw.
    /// </summary>
    public string Warning
    {
        get
        {
            Pdf417Shape shape = Pdf417Metrics.Measure(_pdf);
            if (shape.OverCapacity)
            {
                return Localizer.T("Pdf417.OverCapacity");
            }

            return shape.ColumnsAreAutomatic
                ? Localizer.T("Pdf417.AutoColWarn")
                : string.Empty;
        }
    }

    public bool HasWarning => Warning.Length > 0;

    private void OnShapeChanged()
    {
        OnPropertyChanged(nameof(ShapeInfo));
        OnPropertyChanged(nameof(Warning));
        OnPropertyChanged(nameof(HasWarning));
    }
}
