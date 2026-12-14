using System;
using Avalonia.Controls;
using LabelForge.App.ViewModels;

namespace LabelForge.App.Views;

public partial class DesignerSource : UserControl
{
    public DesignerSource()
    {
        InitializeComponent();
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
        if (e.PropertyName == nameof(DesignerViewModel.GeneratedZpl))
        {
            SyncSelectedElementZplHighlight();
        }
    }

    private void SyncSelectedElementZplHighlight()
    {
        if (!ZplPanel.IsExpanded || ViewModel?.SelectedElement is not { } selected)
        {
            return;
        }

        if (!ViewModel.GeneratedZplSpans.TryGetValue(selected.Id, out LabelForge.Core.Zpl.ZplLineRange span))
        {
            return;
        }

        string text = ZplText.Text ?? string.Empty;
        if (text.Length == 0)
        {
            return;
        }

        int start = Math.Clamp(span.StartOffset, 0, text.Length);
        int end = Math.Clamp(span.EndOffset, start, text.Length);
        // Moving the caret after setting the range collapses a new selection.
        ZplText.CaretIndex = start;
        ZplText.SelectionStart = start;
        ZplText.SelectionEnd = end;
    }
}
