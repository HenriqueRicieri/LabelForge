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
public sealed class ImagePropertiesViewModel : ElementPropertiesViewModel
{
    private readonly ImageElement _image;

    public ImagePropertiesViewModel(ImageElement element, LabelDocument document, Action<string> edited)
        : base(element, document, edited)
    {
        _image = element;
        RestoreAspectCommand = new RelayCommand(RestoreAspect);
    }

    public override string TypeName => Localizer.T("Elem.Image");

    public IRelayCommand RestoreAspectCommand { get; }

    public string SourceInfo => _image.SourcePixelWidth > 0
        ? Localizer.F("Image.SourceInfo", _image.SourcePixelWidth, _image.SourcePixelHeight)
        : Localizer.T("Image.SourceUnknown");

    public IReadOnlyList<DitherMode> DitherModes { get; } = Enum.GetValues<DitherMode>();

    public DitherMode Dithering
    {
        get => _image.Dithering;
        set => Edit(_image.Dithering, value, v => _image.Dithering = v);
    }

    /// <summary>The gray level below which a pixel prints black. Back at the default it
    /// is stored as unset, so a label nudged and returned keeps its saved bytes.</summary>
    public double ImageThreshold
    {
        get => _image.Threshold ?? Core.Imaging.ImageDitherer.DefaultThreshold;
        set
        {
            int level = (int)Math.Clamp(Math.Round(value), 1, 254);
            Edit(_image.Threshold, level == Core.Imaging.ImageDitherer.DefaultThreshold ? null : level,
                v => _image.Threshold = v);
            OnPropertyChanged(nameof(ThresholdText));
        }
    }

    public string ThresholdText => _image.Threshold is null
        ? Localizer.T("Image.ThresholdDefault")
        : Localizer.F("Image.ThresholdValue", _image.Threshold);

    public bool InvertImage
    {
        get => _image.Invert;
        set => Edit(_image.Invert, value, v => _image.Invert = v);
    }

    public decimal ImageWidth
    {
        get => FromDots(_image.WidthDots);
        set => Edit(_image.WidthDots, Math.Max(ToDots(value), 8), v => _image.WidthDots = v);
    }

    public decimal ImageHeight
    {
        get => FromDots(_image.HeightDots);
        set => Edit(_image.HeightDots, Math.Max(ToDots(value), 8), v => _image.HeightDots = v);
    }

    /// <summary>Re-derives the height from the width using the source pixel aspect.</summary>
    private void RestoreAspect()
    {
        if (_image.SourcePixelWidth <= 0 || _image.SourcePixelHeight <= 0)
        {
            return;
        }

        int height = Math.Max((int)Math.Round(
            (double)_image.WidthDots * _image.SourcePixelHeight / _image.SourcePixelWidth), 8);
        Edit(_image.HeightDots, height, v => _image.HeightDots = v, nameof(ImageHeight));
    }
}

public sealed class LinePropertiesViewModel : ElementPropertiesViewModel
{
    private readonly LineElement _line;

    public LinePropertiesViewModel(LineElement element, LabelDocument document, Action<string> edited)
        : base(element, document, edited) => _line = element;

    public override string TypeName => Localizer.T("Elem.Line");

    public decimal Length
    {
        get => FromDots(_line.LengthDots);
        set => Edit(_line.LengthDots, Math.Max(ToDots(value), 1), v => _line.LengthDots = v);
    }

    public decimal Thickness
    {
        get => FromDots(_line.ThicknessDots);
        set => Edit(_line.ThicknessDots, Math.Max(ToDots(value), 1), v => _line.ThicknessDots = v);
    }

    /// <summary>A bar has no direction, so it has two turns rather than four, and they are
    /// called what a person calls them. The property behind them is still `IsVertical`, set
    /// through <see cref="FieldRotation"/> like the handle and Ctrl + R set it.</summary>
    public override IReadOnlyList<OrientationOption> Orientations { get; } =
    [
        new(Localizer.T("Opt.Orientation.Horizontal"), Orientation.Normal),
        new(Localizer.T("Opt.Orientation.Vertical"), Orientation.Rotated90),
    ];

    /// <summary>Draws the bar in white, which on monochrome stock erases what is under
    /// it. Invisible over blank stock, because that is exactly what it prints.</summary>
    public bool IsWhite
    {
        get => _line.IsWhite;
        set => Edit(_line.IsWhite, value, v => _line.IsWhite = v);
    }
}

public sealed class BoxPropertiesViewModel : ElementPropertiesViewModel
{
    private readonly BoxElement _box;

    public BoxPropertiesViewModel(BoxElement element, LabelDocument document, Action<string> edited)
        : base(element, document, edited) => _box = element;

    public override string TypeName => Localizer.T("Elem.Box");

    public decimal BoxWidth
    {
        get => FromDots(_box.WidthDots);
        set => Edit(_box.WidthDots, Math.Max(ToDots(value), 4), v => _box.WidthDots = v);
    }

    public decimal BoxHeight
    {
        get => FromDots(_box.HeightDots);
        set => Edit(_box.HeightDots, Math.Max(ToDots(value), 4), v => _box.HeightDots = v);
    }

    public decimal Thickness
    {
        get => FromDots(_box.ThicknessDots);
        set => Edit(_box.ThicknessDots, Math.Max(ToDots(value), 1), v => _box.ThicknessDots = v);
    }

    /// <inheritdoc cref="LinePropertiesViewModel.IsWhite"/>
    public bool IsWhite
    {
        get => _box.IsWhite;
        set => Edit(_box.IsWhite, value, v => _box.IsWhite = v);
    }

    /// <summary>^GB's rounding index, 0 to 8. An index rather than a radius because that
    /// is what the command takes, and because it keeps its proportion as the box is
    /// resized: the radius is the index eighths of half the shorter side.</summary>
    public decimal CornerRoundness
    {
        get => _box.CornerRoundness;
        set => Edit(
            _box.CornerRoundness, Math.Clamp((int)value, 0, 8), v => _box.CornerRoundness = v);
    }
}

public sealed partial class EllipsePropertiesViewModel : ElementPropertiesViewModel
{
    private readonly EllipseElement _ellipse;

    public EllipsePropertiesViewModel(
        EllipseElement element, LabelDocument document, Action<string> edited)
        : base(element, document, edited) => _ellipse = element;

    public override string TypeName => IsCircle ? Localizer.T("Elem.Circle") : Localizer.T("Elem.Ellipse");

    public decimal EllipseWidth
    {
        get => FromDots(_ellipse.WidthDots);
        set
        {
            Edit(_ellipse.WidthDots, Clamp(value), v => _ellipse.WidthDots = v);
            NotifyShape();
        }
    }

    public decimal EllipseHeight
    {
        get => FromDots(_ellipse.HeightDots);
        set
        {
            Edit(_ellipse.HeightDots, Clamp(value), v => _ellipse.HeightDots = v);
            NotifyShape();
        }
    }

    public decimal Thickness
    {
        get => FromDots(_ellipse.ThicknessDots);
        set => Edit(_ellipse.ThicknessDots, Math.Max(ToDots(value), 1), v => _ellipse.ThicknessDots = v);
    }

    /// <summary>True when the two sides match, which is all a circle is: ZPL's own ^GC
    /// draws exactly this shape and nothing more.</summary>
    public bool IsCircle => _ellipse.WidthDots == _ellipse.HeightDots;

    /// <inheritdoc cref="LinePropertiesViewModel.IsWhite"/>
    public bool IsWhite
    {
        get => _ellipse.IsWhite;
        set
        {
            Edit(_ellipse.IsWhite, value, v => _ellipse.IsWhite = v);
            OnPropertyChanged(nameof(WhiteNote));
            OnPropertyChanged(nameof(HasWhiteNote));
        }
    }

    /// <summary>LabelForge.ZplEngine now renders white ^GE ellipses directly, so no
    /// preview-gap warning is needed.</summary>
    public string WhiteNote => string.Empty;

    public bool HasWhiteNote => false;

    /// <summary>Makes the height match the width, since dragging two boxes to the same
    /// number by hand is the fiddliest way to ask for a circle.</summary>
    [RelayCommand]
    private void MakeCircle() => EllipseHeight = EllipseWidth;

    private void NotifyShape()
    {
        OnPropertyChanged(nameof(IsCircle));
        OnPropertyChanged(nameof(TypeName));
    }

    private int Clamp(decimal value) => Math.Clamp(
        ToDots(value), ElementResizer.MinShapeSideDots, ElementResizer.MaxEllipseSideDots);
}

public sealed class DiagonalPropertiesViewModel : ElementPropertiesViewModel
{
    private readonly DiagonalLineElement _diagonal;

    public DiagonalPropertiesViewModel(
        DiagonalLineElement element, LabelDocument document, Action<string> edited)
        : base(element, document, edited) => _diagonal = element;

    public override string TypeName => Localizer.T("Elem.Diagonal");

    public decimal DiagonalWidth
    {
        get => FromDots(_diagonal.WidthDots);
        set => Edit(
            _diagonal.WidthDots,
            Math.Max(ToDots(value), ElementResizer.MinShapeSideDots),
            v => _diagonal.WidthDots = v);
    }

    public decimal DiagonalHeight
    {
        get => FromDots(_diagonal.HeightDots);
        set => Edit(
            _diagonal.HeightDots,
            Math.Max(ToDots(value), ElementResizer.MinShapeSideDots),
            v => _diagonal.HeightDots = v);
    }

    public decimal Thickness
    {
        get => FromDots(_diagonal.ThicknessDots);
        set
        {
            Edit(_diagonal.ThicknessDots, Math.Max(ToDots(value), 1), v => _diagonal.ThicknessDots = v);
            OnPropertyChanged(nameof(ThicknessNote));
            OnPropertyChanged(nameof(HasThicknessNote));
        }
    }

    /// <summary>The same two turns a line has, in the diagonal's own words. "/" is ^GD's "R"
    /// and the zero here, running bottom-left up to top-right; the quarter turn is "\" in a
    /// box on its side, which <see cref="FieldRotation"/> does in one move so the line cannot
    /// end up crossing a box it no longer fits.</summary>
    public override IReadOnlyList<OrientationOption> Orientations { get; } =
    [
        new(Localizer.T("Opt.Orientation.LeansRight"), Orientation.Normal),
        new(Localizer.T("Opt.Orientation.LeansLeft"), Orientation.Rotated90),
    ];

    /// <inheritdoc cref="LinePropertiesViewModel.IsWhite"/>
    public bool IsWhite
    {
        get => _diagonal.IsWhite;
        set => Edit(_diagonal.IsWhite, value, v => _diagonal.IsWhite = v);
    }

    /// <summary>LabelForge.ZplEngine now renders one-dot ^GD diagonals directly, so no
    /// preview-gap warning is needed.</summary>
    public string ThicknessNote => string.Empty;

    public bool HasThicknessNote => false;
}
