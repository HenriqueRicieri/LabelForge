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
public sealed class TextPropertiesViewModel : ElementPropertiesViewModel
{
    private readonly TextElement _text;

    public TextPropertiesViewModel(TextElement element, LabelDocument document, Action<string> edited)
        : base(element, document, edited) => _text = element;

    public override string TypeName => Localizer.T("Elem.Text");

    public string Text
    {
        get => _text.Text;
        set => Edit(_text.Text, value ?? string.Empty, v => _text.Text = v);
    }

    public IReadOnlyList<FontOption> Fonts { get; } = FontOption.All;

    /// <summary>Which of the printer's built-in fonts draws this field.</summary>
    public FontOption SelectedFont
    {
        get => Fonts.FirstOrDefault(f => f.Value == char.ToUpperInvariant(_text.Font)) ?? Fonts[0];
        set
        {
            if (value is null) return;
            Edit(_text.Font, value.Value, v =>
            {
                _text.Font = v;

                // A bitmapped font only prints whole multiples of its cell, so landing on one
                // is not a preference: an in-between size is a size the printer will not use.
                if (ZplFont.Cell(v, Document.Dpmm) is { } cell)
                {
                    int magnification = ZplFont.Magnification(
                        v, _text.FontHeightDots, vertical: true, Document.Dpmm);
                    _text.FontHeightDots = cell.HeightDots * magnification;
                    if (_text.FontWidthDots != 0)
                        _text.FontWidthDots = cell.WidthDots * magnification;
                }

                OnPropertyChanged(nameof(FontHeight));
                OnPropertyChanged(nameof(FontHeightInDots));
                OnPropertyChanged(nameof(FontWidth));
                OnPropertyChanged(nameof(IsFontWidthAutomatic));
                OnPropertyChanged(nameof(MinFontHeight));
                OnPropertyChanged(nameof(MinFontWidth));
                OnPropertyChanged(nameof(BitmapWidthMagnification));
                OnPropertyChanged(nameof(IsScalableFont));
                OnPropertyChanged(nameof(Magnification));
                OnPropertyChanged(nameof(FontNote));
            });
        }
    }

    /// <summary>Drives which size editor the panel shows: free dots for the scalable
    /// font, whole multiples of the cell for a bitmapped one.</summary>
    public bool IsScalableFont => ZplFont.IsScalable(char.ToUpperInvariant(_text.Font));

    /// <summary>The bitmap font height as a whole multiple of its native cell.</summary>
    public decimal Magnification
    {
        get => ZplFont.Magnification(_text.Font, _text.FontHeightDots, vertical: true, Document.Dpmm);
        set
        {
            if (ZplFont.Cell(_text.Font, Document.Dpmm) is not { } cell)
            {
                return;
            }

            int times = Math.Clamp((int)value, 1, ZplFont.MaxMagnification);
            Edit(_text.FontHeightDots, cell.HeightDots * times, v =>
            {
                _text.FontHeightDots = v;
                OnPropertyChanged(nameof(FontHeight));
                OnPropertyChanged(nameof(FontHeightInDots));
                OnPropertyChanged(nameof(MinFontHeight));
                if (IsFontWidthAutomatic)
                {
                    OnPropertyChanged(nameof(FontWidth));
                    OnPropertyChanged(nameof(BitmapWidthMagnification));
                }
            });
        }
    }

    public decimal BitmapWidthMagnification
    {
        get
        {
            if (ZplFont.Cell(_text.Font, Document.Dpmm) is not { } cell) return 1;
            int width = _text.FontWidthDots > 0
                ? _text.FontWidthDots
                : cell.WidthDots * ZplFont.Magnification(
                    _text.Font, _text.FontHeightDots, vertical: true, Document.Dpmm);
            return ZplFont.Magnification(_text.Font, width, vertical: false, Document.Dpmm);
        }
        set
        {
            if (ZplFont.Cell(_text.Font, Document.Dpmm) is not { } cell) return;
            int times = Math.Clamp((int)value, 1, ZplFont.MaxMagnification);
            Edit(_text.FontWidthDots, cell.WidthDots * times, v => _text.FontWidthDots = v);
            OnPropertyChanged(nameof(IsFontWidthAutomatic));
            OnPropertyChanged(nameof(FontWidth));
            OnPropertyChanged(nameof(MinFontWidth));
            OnPropertyChanged(nameof(FontNote));
        }
    }

    /// <summary>What the panel says under the font picker. The renderer half is not a
    /// disclaimer for its own sake: the canvas is that render, and a designer that let it
    /// pretend would be worse than one that says which fonts it can show truly.</summary>
    public string FontNote
    {
        get
        {
            char font = char.ToUpperInvariant(_text.Font);
            if (ZplFont.Cell(font, Document.Dpmm) is not { } cell)
            {
                return IsFontWidthAutomatic
                    ? Localizer.T("Font.Note.ScalableAuto")
                    : Localizer.T("Font.Note.ScalableFixed");
            }

            string size = Localizer.F("Font.Note.BitmapSize", cell.HeightDots, cell.WidthDots, ZplFont.MaxMagnification);
            if (IsFontWidthAutomatic)
                size += Localizer.T("Font.Note.BitmapAutoSuffix");
            return ZplFont.RendersFaithfully(font)
                ? size
                : size + Localizer.T("Font.Note.BitmapApproxSuffix");
        }
    }

    public decimal MinFontWidth => FromDots(Math.Min(
        _text.FontWidthDots > 0 ? _text.FontWidthDots : _text.FontHeightDots, 10));

    // Keep device font sizes beside physical positions without changing the inspector's units.
    public decimal FontHeightInDots
    {
        get => _text.FontHeightDots;
        set => FontHeight = FromDots((int)value);
    }

    public decimal FontHeight
    {
        get => FromDots(_text.FontHeightDots);
        set => Edit(_text.FontHeightDots, Math.Max(ToDots(value), 10), v =>
        {
            _text.FontHeightDots = v;
            OnPropertyChanged(nameof(FontHeightInDots));
            OnPropertyChanged(nameof(MinFontHeight));
            if (IsFontWidthAutomatic)
            {
                OnPropertyChanged(nameof(FontWidth));
                OnPropertyChanged(nameof(MinFontWidth));
            }
        });
    }

    /// <summary>The panel estimates width from height when ZPL omits it.</summary>
    public decimal FontWidth
    {
        get => FromDots(_text.FontWidthDots > 0 ? _text.FontWidthDots : _text.FontHeightDots);
        set
        {
            Edit(_text.FontWidthDots, Math.Max(ToDots(value), 10), v => _text.FontWidthDots = v);
            OnPropertyChanged(nameof(IsFontWidthAutomatic));
            OnPropertyChanged(nameof(MinFontWidth));
            OnPropertyChanged(nameof(FontNote));
        }
    }

    public bool IsFontWidthAutomatic
    {
        get => _text.FontWidthDots == 0;
        set
        {
            if (value == IsFontWidthAutomatic) return;
            int width = 0;
            if (!value)
            {
                width = ZplFont.Cell(_text.Font, Document.Dpmm) is { } cell
                    ? cell.WidthDots * ZplFont.Magnification(
                        _text.Font, _text.FontHeightDots, vertical: true, Document.Dpmm)
                    : Math.Max(_text.FontHeightDots, 10);
            }
            Edit(_text.FontWidthDots, width, v => _text.FontWidthDots = v);
            OnPropertyChanged(nameof(FontWidth));
            OnPropertyChanged(nameof(BitmapWidthMagnification));
            OnPropertyChanged(nameof(MinFontWidth));
            OnPropertyChanged(nameof(FontNote));
        }
    }

    /// <summary>0 keeps the field a plain single line and emits no ^FB at all.</summary>
    public decimal BlockWidth
    {
        get => FromDots(_text.BlockWidthDots);
        set => Edit(_text.BlockWidthDots, Math.Max(ToDots(value), 0), v =>
        {
            _text.BlockWidthDots = v;
            OnPropertyChanged(nameof(IsBlock));
        });
    }

    /// <summary>Drives whether the rest of the block editors are enabled: without a
    /// width there is no block for them to describe.</summary>
    public bool IsBlock => _text.IsBlock;

    public decimal BlockMaxLines
    {
        get => _text.BlockMaxLines;
        set => Edit(_text.BlockMaxLines, Math.Clamp((int)value, 1, 9999), v => _text.BlockMaxLines = v);
    }

    public decimal BlockLineSpacing
    {
        get => FromDots(_text.BlockLineSpacingDots);
        set => Edit(_text.BlockLineSpacingDots, ToDots(value), v => _text.BlockLineSpacingDots = v);
    }

    public decimal BlockHangingIndent
    {
        get => FromDots(_text.BlockHangingIndentDots);
        set => Edit(_text.BlockHangingIndentDots, Math.Max(ToDots(value), 0), v => _text.BlockHangingIndentDots = v);
    }

    public IReadOnlyList<TextJustification> Justifications { get; } =
        Enum.GetValues<TextJustification>();

    public TextJustification Justification
    {
        get => _text.Justification;
        set => Edit(_text.Justification, value, v => _text.Justification = v);
    }
}
