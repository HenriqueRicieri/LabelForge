using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LabelForge.App.ViewModels;

namespace LabelForge.App.Views;

public partial class DesignerSource : UserControl
{
    public DesignerSource()
    {
        InitializeComponent();
        ZplText.AddHandler(KeyDownEvent, OnSourceKey, RoutingStrategies.Tunnel);
        ZplText.AddHandler(PointerReleasedEvent, OnSourceClick, RoutingStrategies.Bubble, true);
        ZplText.AddHandler(ScrollViewer.ScrollChangedEvent, (_, _) => RefreshHighlights());
        ZplText.SizeChanged += (_, _) => RefreshHighlights(revealPrimary: true);
        DataContextChanged += (_, _) => WireZplSelectionSync();
        ZplPanel.Expanded += (_, _) => SyncSelectedElementZplHighlight();
    }

    private DesignerViewModel? ViewModel => DataContext as DesignerViewModel;
    private DesignerViewModel? _zplSyncVm;

    private void WireZplSelectionSync()
    {
        if (_zplSyncVm is not null)
        {
            _zplSyncVm.Selection.Changed -= OnSelectionChangedForZpl;
            _zplSyncVm.PropertyChanged -= OnDesignerPropertyChangedForZpl;
            _zplSyncVm = null;
        }

        if (ViewModel is not { } vm)
        {
            return;
        }

        _zplSyncVm = vm;
        vm.Selection.Changed += OnSelectionChangedForZpl;
        vm.PropertyChanged += OnDesignerPropertyChangedForZpl;
        SyncSelectedElementZplHighlight();
    }

    private void OnSelectionChangedForZpl(object? sender, EventArgs e) =>
        SyncSelectedElementZplHighlight();

    private void OnDesignerPropertyChangedForZpl(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DesignerViewModel.GeneratedZplSpans))
        {
            SyncSelectedElementZplHighlight();
        }
    }

    private void OnSourceKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Control)) return;
        FollowCaret(e.KeyModifiers);
        e.Handled = true;
    }

    private void OnSourceClick(object? sender, PointerReleasedEventArgs e)
    {
        // Preserve dragging, double-click word selection and scrollbar interaction.
        if (e.InitialPressMouseButton != MouseButton.Left || e.Source is not TextPresenter presenter ||
            e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Control)) return;
        if (e.KeyModifiers == KeyModifiers.Control)
        {
            var hit = presenter.TextLayout.HitTestPoint(e.GetPosition(presenter));
            if (ViewModel is { } vm && ZplText.Text == vm.GeneratedZpl)
                vm.FollowGeneratedZpl(hit.TextPosition, toggle: true);
        }
        else if (ZplText.SelectionStart == ZplText.SelectionEnd)
            FollowCaret(e.KeyModifiers);
    }

    private void FollowCaret(KeyModifiers modifiers)
    {
        if (ViewModel is { } vm && ZplText.Text == vm.GeneratedZpl)
            vm.FollowGeneratedZpl(ZplText.CaretIndex, modifiers.HasFlag(KeyModifiers.Control));
    }

    private void SyncSelectedElementZplHighlight()
    {
        if (!ZplPanel.IsExpanded || ViewModel is not { } vm) return;
        if (vm.SelectedElement is { } selected && vm.GeneratedZplSpans.TryGetValue(selected.Id, out var span))
        {
            ZplText.CaretIndex = span.StartOffset;
            ZplText.SelectionStart = span.StartOffset;
            ZplText.SelectionEnd = span.EndOffset;
        }
        else
        {
            ZplText.SelectionStart = ZplText.SelectionEnd = ZplText.CaretIndex;
        }
        RefreshHighlights(revealPrimary: true);
    }

    private void RefreshHighlights(bool revealPrimary = false) => Dispatcher.UIThread.Post(() =>
    {
        Highlights.Children.Clear();
        if (!ZplPanel.IsExpanded || ViewModel is not { SelectedElement: { } primary } vm ||
            ZplText.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault() is not { } presenter) return;

        // Resizing the viewport can hide a stationary caret. Leave manual scrolling alone.
        if (revealPrimary && vm.GeneratedZplSpans.TryGetValue(primary.Id, out var range) &&
            ZplText.SelectionStart == range.StartOffset && ZplText.SelectionEnd == range.EndOffset)
            presenter.BringIntoView(presenter.TextLayout.HitTestTextPosition(range.StartOffset));
        if (!vm.HasMultiSelection || presenter.TranslatePoint(default, Highlights) is not { } origin) return;

        // TextBox owns the primary range for copy. Paint disjoint ranges without
        // selecting intervening commands or changing the generated text.
        foreach (var element in vm.Selection.Items)
        {
            if (element == vm.SelectedElement || !vm.GeneratedZplSpans.TryGetValue(element.Id, out var span)) continue;
            foreach (var rect in presenter.TextLayout.HitTestTextRange(span.StartOffset, span.EndOffset - span.StartOffset))
            {
                var bounds = rect.Translate(new Vector(origin.X, origin.Y)).Intersect(new Rect(Highlights.Bounds.Size));
                if (bounds.Width <= 0 || bounds.Height <= 0) continue;
                var mark = new Rectangle { Width = bounds.Width, Height = bounds.Height,
                    Fill = ZplText.SelectionBrush ?? Brushes.DodgerBlue, Opacity = 0.42 };
                Canvas.SetLeft(mark, bounds.X);
                Canvas.SetTop(mark, bounds.Y);
                Highlights.Children.Add(mark);
            }
        }
    }, DispatcherPriority.Background);
}
