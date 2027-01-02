using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LabelForge.App.Localization;
using LabelForge.App.ViewModels;

namespace LabelForge.App.Views;

public partial class MainWindow : Window
{
    /// <summary>Set once the unsaved-changes question has been answered, so the Close
    /// that follows goes through instead of asking again.</summary>
    private bool _closeConfirmed;

    private bool _askingToClose;
    private MainViewModel? _shell;

    private Window PromptOwner => OwnedWindows.FirstOrDefault(w => w is PrintLogWindow && w.IsVisible) ?? this;

    private void BindPrompts(MainViewModel? shell)
    {
        if (_shell is not null)
        {
            _shell.ConfirmDesignerReplacement = null;
            _shell.Designer.ReviewCode128 = null;
            _shell.Viewer.ConfirmReplacement = null;
        }

        _shell = shell;
        if (shell is not null)
        {
            shell.ConfirmDesignerReplacement = () => DesignerView.ConfirmSessionAsync(shell.Designer, PromptOwner);
            shell.Designer.ReviewCode128 = (name, count) =>
                new Code128ReviewWindow(name, count).ShowDialog<bool?>(PromptOwner);
            shell.Viewer.ConfirmReplacement = () => ViewerView.ConfirmDiscardAsync(shell.Viewer, PromptOwner);
        }
    }

    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => BindPrompts(DataContext as MainViewModel);
        Closed += (_, _) => BindPrompts(null);
        Localizer.Instance.LanguageChanged += OnUiLanguageChanged;
        Closed += (_, _) => Localizer.Instance.LanguageChanged -= OnUiLanguageChanged;
    }

    private void OnUiLanguageChanged(string _)
    {
        Dispatcher.UIThread.Post(() =>
        {
            foreach (Visual child in MainTabs.GetVisualDescendants())
            {
                if (child is Avalonia.Layout.Layoutable layoutable)
                {
                    layoutable.InvalidateMeasure();
                    layoutable.InvalidateArrange();
                }
            }

            MainTabs.InvalidateMeasure();
            MainTabs.UpdateLayout();
        }, DispatcherPriority.Render);
    }

    /// <summary>
    /// Asks about unsaved changes before the window goes. Closing is cancelled while the
    /// question is open, then repeated once it is answered, because the answer (and a
    /// Save As picker behind it) cannot be awaited inside the event.
    ///
    /// Windows ending the session is let through without asking: there is nobody to
    /// answer, and each editor keeps its recovery snapshot for the next start instead.
    /// </summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _closeConfirmed
            || e.CloseReason is WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown
            || DataContext is not MainViewModel vm || (!vm.Designer.HasUnsavedChanges && !vm.Viewer.IsDirty))
        {
            return;
        }

        e.Cancel = true;
        _ = ConfirmCloseAsync(vm);
    }

    /// <summary>
    /// Shows the start screen as the app opens, when there is nothing else to show: the
    /// setting is on and no recovered work is on offer, which would be the more important
    /// thing to decide first. The caller skips it when a file was handed to the app.
    /// </summary>
    /// <returns>True when the screen was shown.</returns>
    public async Task<bool> ShowStartScreenAtLaunchAsync()
    {
        if (DataContext is not MainViewModel vm || !vm.Designer.ShowStartScreen || vm.Designer.HasRecoveryOffer
            || vm.Viewer.HasRecoveryOffer)
        {
            return false;
        }

        await DesignerPane.ShowStartScreenAsync(this);
        return true;
    }

    internal sealed record ReviewedEdits(string Label, string? LabelPath, string? Zpl, string? ZplPath)
    {
        internal static ReviewedEdits Capture(MainViewModel vm) =>
            new(vm.Designer.SerializeDocument(), vm.Designer.CurrentFilePath,
                vm.Viewer.IsDirty ? vm.Viewer.ZplText : null, vm.Viewer.OpenedFilePath);
    }

    /// <summary>Both close and update need answers for the current contents of both panes.
    /// A decision before a download is valid only for the version that was reviewed.</summary>
    internal async Task<bool> ConfirmEditorsAsync(MainViewModel vm, ReviewedEdits? approved = null)
    {
        int originalTab = vm.SelectedTab;
        try
        {
            if (vm.Designer.HasUnsavedChanges && (approved is null ||
                approved.Label != vm.Designer.SerializeDocument() || approved.LabelPath != vm.Designer.CurrentFilePath))
            {
                vm.SelectedTab = MainViewModel.DesignerTab;
                if (!await DesignerView.ConfirmSessionAsync(vm.Designer, this)) return false;
            }

            string label = vm.Designer.SerializeDocument();
            if (vm.Viewer.IsDirty && (approved is null ||
                approved.Zpl != vm.Viewer.ZplText || approved.ZplPath != vm.Viewer.OpenedFilePath))
            {
                vm.SelectedTab = MainViewModel.ViewerTab;
                if (!await ViewerView.ConfirmDiscardAsync(vm.Viewer, this)) return false;
            }
            return label == vm.Designer.SerializeDocument();
        }
        finally
        {
            vm.SelectedTab = originalTab;
        }
    }

    private async Task ConfirmCloseAsync(MainViewModel vm)
    {
        if (_askingToClose)
        {
            return;
        }

        _askingToClose = true;
        try
        {
            if (!await ConfirmEditorsAsync(vm)) return;

            // Only commit the discard after both answers. A second Cancel must
            // leave both recovery snapshots eligible for shutdown.
            vm.Designer.AcceptDiscard();
            vm.Viewer.AcceptDiscard();
            _closeConfirmed = true;
            Close();
        }
        finally
        {
            _askingToClose = false;
        }
    }
}
