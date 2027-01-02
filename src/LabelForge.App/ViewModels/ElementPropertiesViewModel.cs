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
public sealed record OrientationOption(string Label, Orientation Value)
{
    public static IReadOnlyList<OrientationOption> All { get; } =
    [
        new("0°", Orientation.Normal),
        new("90°", Orientation.Rotated90),
        new("180°", Orientation.Rotated180),
        new("270°", Orientation.Rotated270),
    ];

    public override string ToString() => Label;
}

/// <summary>A friendly label for which point of a field its origin names.</summary>
public sealed record AnchorOption(FieldAnchor Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// A friendly label for what the printer does with a label once it has printed it (^MM).
///
/// The first entry is the absence of a mode rather than a mode, and it is named that way
/// on purpose: picking it emits no ^MM at all, so the printer keeps whatever its operator
/// set. Which of the rest a given machine can do is a hardware question ZPL answers by
/// ignoring an ^MM it cannot honour, so the list is the manual's and the choice is the
/// person's.
/// </summary>
public sealed record MediaHandlingOption(MediaHandling Value, string LabelKey)
{
    public string Label => Localizer.T(LabelKey);

    public static IReadOnlyList<MediaHandlingOption> All { get; } =
    [
        new(MediaHandling.PrinterDefault, "Opt.MediaHandling.Default"),
        new(MediaHandling.TearOff, "Opt.MediaHandling.TearOff"),
        new(MediaHandling.PeelOff, "Opt.MediaHandling.PeelOff"),
        new(MediaHandling.Rewind, "Opt.MediaHandling.Rewind"),
        new(MediaHandling.Applicator, "Opt.MediaHandling.Applicator"),
        new(MediaHandling.Cutter, "Opt.MediaHandling.Cutter"),
        new(MediaHandling.DelayedCutter, "Opt.MediaHandling.DelayedCutter"),
    ];

    public static MediaHandlingOption For(MediaHandling value) =>
        All.First(o => o.Value == value);

    public override string ToString() => Label;
}

/// <summary>One of the printer's built-in fonts, named the way someone picking one would
/// recognise it rather than by its ZPL letter alone.</summary>
public sealed record FontOption(char Value, string LabelKey, bool IsLiteral = false)
{
    public string Label => IsLiteral ? LabelKey : Localizer.T(LabelKey);

    public static IReadOnlyList<FontOption> All { get; } =
    [
        new('0', "Opt.Font.0"),
        new('A', "Opt.Font.A"),
        new('B', "Opt.Font.B"),
        new('C', "C - 18 x 10", IsLiteral: true),
        new('D', "D - 18 x 10", IsLiteral: true),
        new('E', "E - OCR-B", IsLiteral: true),
        new('F', "F - 26 x 13", IsLiteral: true),
        new('G', "Opt.Font.G"),
        new('H', "H - OCR-A", IsLiteral: true),
    ];

    public override string ToString() => Label;
}

/// <summary>
/// Base of the per-type property editors shown in the designer's panel. Each editor
/// wraps the selected element directly (getters read the model, setters write it) and
/// signals every committed change through the edited callback, which records an undo
/// snapshot and re-renders. The concrete subclass is picked by DataTemplate.
/// </summary>
public abstract class ElementPropertiesViewModel : ObservableObject
{
    private readonly Action<string> _edited;
    private readonly LabelDocument _document;

    /// <summary>The unit choice is sticky: it survives selection changes within the
    /// session, so it lives here rather than on each per-selection editor instance.</summary>
    private static bool _useDotsDefault;

    private bool _useDots;

    protected ElementPropertiesViewModel(Element element, LabelDocument document, Action<string> edited)
    {
        Element = element;
        _document = document;
        _edited = edited;
        _useDots = _useDotsDefault;
    }

    protected Element Element { get; }
    internal Guid ElementId => Element.Id;

    /// <summary>The document being edited, for the few editors that need something the
    /// element alone cannot answer (the density for millimetres, the marker syntax).</summary>
    protected LabelDocument Document => _document;

    /// <summary>Supplies the markers and modifiers the data boxes complete from. Assigned
    /// by the designer when it builds the editor, and read through rather than copied, so
    /// importing a catalog while an element is selected takes effect at once.</summary>
    internal Func<IReadOnlyList<FieldSuggestionItem>>? SuggestionSource { get; set; }

    /// <summary>Ready-to-paste markers from the label's field catalog plus common modifiers.</summary>
    public IReadOnlyList<FieldSuggestionItem> FieldSuggestions => SuggestionSource?.Invoke() ?? [];

    public abstract string TypeName { get; }

    /// <summary>The turns this element has. Four for the fields that carry an orientation
    /// letter, and the two-stop types name theirs in their own words, because "90 degrees"
    /// is not what anybody calls a vertical line.</summary>
    public virtual IReadOnlyList<OrientationOption> Orientations => OrientationOption.All;

    /// <summary>Centimeters are the default for measured dimensions. This switch
    /// exposes printer dots when exact device coordinates are needed.</summary>
    public bool UseDots
    {
        get => _useDots;
        set
        {
            if (_useDots == value)
            {
                return;
            }

            _useDots = value;
            _useDotsDefault = value;
            OnPropertyChanged(string.Empty);
        }
    }

    /// <summary>A name of the user's own, shown in the element list. Optional: without
    /// one the list falls back to the type and a glimpse of the content, which is enough
    /// to tell most elements apart and means nothing has to be named to be findable.</summary>
    public string Name
    {
        get => Element.Name;
        set => Edit(Element.Name, (value ?? string.Empty).Trim(), v => Element.Name = v);
    }

    public string UnitSuffix => UseDots ? Localizer.T("Elem.UnitDots") : "cm";

    public string PositionFormat => UseDots ? "0" : "0.###";

    public decimal PositionIncrement => UseDots ? 1m : 0.1m;

    /// <summary>One millimeter per step in centimeter mode; ten dots in dot mode.</summary>
    public decimal SizeIncrement => UseDots ? 10m : 0.1m;

    public decimal FineIncrement => UseDots
        ? 1m
        : decimal.Round(1m / (_document.Dpmm * 10m), 3);

    public decimal MinOneDot => FromDots(1);
    public decimal MinFontHeight => FromDots(Element is TextElement text
        ? Math.Min(text.FontHeightDots, 10) : 10);
    public decimal MinBarcodeHeight => FromDots(10);
    public decimal MaxFontSize => FromDots(32_000);
    public decimal MaxBlockWidth => FromDots(9999);
    public decimal MaxBarcodeHeight => FromDots(2000);
    public decimal MaxThickness => FromDots(200);
    public decimal MaxShapeSize => FromDots(5000);
    public decimal MaxEllipseSize => FromDots(4095);
    public decimal MaxLineSpacing => FromDots(200);
    public decimal MinLineSpacing => -MaxLineSpacing;

    public decimal X
    {
        get => FromDots(Element.X);
        set => Edit(Element.X, ToDots(value), v => Element.X = v);
    }

    public decimal Y
    {
        get => FromDots(Element.Y);
        set => Edit(Element.Y, ToDots(value), v => Element.Y = v);
    }

    /// <summary>Keep three decimal places so a single dot survives the display
    /// round trip at 600 dpi.</summary>
    protected decimal FromDots(int dots) =>
        UseDots ? dots : Centimeters(dots, _document.Dpmm);

    internal static decimal Centimeters(int dots, int dpmm) =>
        decimal.Round((decimal)Units.DotsToMm(dots, dpmm) / 10m, 3);

    /// <summary>Convert the typed physical length once, at the model boundary.
    /// Minimum dot sizes remain enforced by the individual element editors.</summary>
    protected int ToDots(decimal value) =>
        UseDots ? (int)value : Units.MmToDots((double)(value * 10m), _document.Dpmm);

    /// <summary>Whether to offer a rotation at all. A box, an ellipse and an image state a
    /// width and a height and draw them, so the control would be one that cannot do
    /// anything; a line and a diagonal do turn, in another property. See
    /// <see cref="FieldRotation"/>.</summary>
    public bool CanRotate => FieldRotation.CanRotate(Element);

    /// <summary>
    /// The turn, read and written through <see cref="FieldRotation"/> rather than off
    /// <see cref="Element.Orientation"/>: for a line and a diagonal that property is one the
    /// generator never reads, so setting it here would leave the panel showing a rotation the
    /// label does not have. The numeric half of every transform belongs on the panel, which
    /// is why this is here at all rather than the handle being the only way to turn a line.
    /// </summary>
    public OrientationOption SelectedOrientation
    {
        get => Orientations.First(o => o.Value == FieldRotation.Get(Element));
        set
        {
            // Clearing selection clears the ComboBox. That is not a request to
            // rotate the old field back to its default direction.
            if (value is null) return;
            Edit(
                FieldRotation.Get(Element),
                value.Value,
                v => RotationGesture.Apply(Element, v,
                    ElementBoundsCalculator.ForDocument(Document).GetBounds(Element), Document));

            // A turn can also move the origin and swap a diagonal's sides. Refresh
            // the position and size controls after the orientation changes.
            Refresh();
        }
    }

    public IReadOnlyList<AnchorOption> Anchors { get; } =
    [
        new(FieldAnchor.TopLeft, Localizer.T("Opt.Anchor.TopLeft")),
        new(FieldAnchor.Baseline, Localizer.T("Opt.Anchor.Baseline")),
    ];

    /// <summary>Which point of the field X and Y name, and so which command places it.
    /// Worth having on the panel rather than only on import, because the two behave
    /// differently once the content changes width: a baseline-placed field at 180 or 270
    /// degrees grows away from its anchor, which is how a label keeps a value's right
    /// edge fixed when the value itself is filled in elsewhere.</summary>
    public AnchorOption SelectedAnchor
    {
        get => Anchors.First(a => a.Value == Element.Anchor);
        set
        {
            if (value is null) return;
            Edit(Element.Anchor, value.Value, v => AnchorPlacement.Set(Element, v, Document.Dpmm));
            Refresh();
        }
    }

    public string AnchorHint => Element.Anchor == FieldAnchor.Baseline
        ? Localizer.T("Opt.Anchor.HintBaseline")
        : Localizer.T("Opt.Anchor.HintTopLeft");

    /// <summary>Knocks this field out of whatever ink is under it (^FR) instead of
    /// adding to it. Applies to any element, which is why it lives on the base editor;
    /// over blank stock it prints nothing, which is the command working as intended.</summary>
    public bool IsReversed
    {
        get => Element.IsReversed;
        set => Edit(Element.IsReversed, value, v => Element.IsReversed = v);
    }

    /// <summary>Blocks canvas drag, resize and alignment for this element. These editors
    /// keep working, so a lock guards finished layout from the mouse without making the
    /// element read-only.</summary>
    public bool IsLocked
    {
        get => Element.IsLocked;
        set => Edit(Element.IsLocked, value, v => Element.IsLocked = v);
    }

    /// <summary>Keeps the element on the canvas and out of the print.</summary>
    public bool DoNotPrint
    {
        get => Element.DoNotPrint;
        set => Edit(Element.DoNotPrint, value, v => Element.DoNotPrint = v);
    }

    /// <summary>Re-reads every property from the model (e.g. after a canvas drag).</summary>
    public void Refresh() => OnPropertyChanged(string.Empty);

    /// <summary>Applies a change only when the value really differs, then notifies and
    /// reports the edit so the owner records undo and re-renders.</summary>
    protected void Edit<T>(T current, T next, Action<T> apply,
        [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(current, next))
        {
            return;
        }

        apply(next);
        OnPropertyChanged(propertyName);
        _edited(propertyName ?? string.Empty);
    }
}
