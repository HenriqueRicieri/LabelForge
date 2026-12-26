using System.Globalization;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using LabelForge.App.Localization;
using LabelForge.App.Services;
using LabelForge.App.ViewModels;
using LabelForge.App.Views;
using LabelForge.Core.Io;
using LabelForge.Core.Settings;

namespace LabelForge.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Dispatcher.UIThread.UnhandledException += (_, args) =>
            {
                CrashLogStore.Default.WriteException("UIThread", args.Exception, AppVersion.Display);
            };

            string languagePreference = new UserSettingsStore().Load().Language;
            Localizer.Instance.SetLanguage(languagePreference, CultureInfo.CurrentUICulture);

            var window = new MainWindow();
            var main = new MainViewModel(clipboard: new Services.ElementClipboard(() => window.Clipboard));
            window.DataContext = main;
            desktop.MainWindow = window;

            // A path on the command line is how the shell opens a double-clicked label,
            // and how "Open with" and a file dropped on the executable arrive too. Done
            // after the window exists so the status line and the tab it selects have
            // somewhere to show.
            if (StartupFile.FromArguments(desktop.Args) is { } file)
            {
                window.Opened += async (_, _) =>
                {
                    _ = main.Designer.CheckForUpdatesSilentlyAsync();
                    await main.OpenStartupFileAsync(file);
                };
            }
            else
            {
                // Nothing was handed to the app, so offer the start screen once it is up.
                window.Opened += async (_, _) =>
                {
                    _ = main.Designer.CheckForUpdatesSilentlyAsync();
                    await window.ShowStartScreenAtLaunchAsync();
                };
            }

            // Ending the session removes its crash snapshot, which is the only thing that
            // distinguishes a shutdown from a crash on the next start.
            desktop.ShutdownRequested += (_, _) =>
            {
                main.Viewer.ShutDown();
                main.Designer.ShutDown();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
