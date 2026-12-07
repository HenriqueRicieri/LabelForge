using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LabelForge.App.Localization;
using LabelForge.App.ViewModels;
using LabelForge.App.Views;
using LabelForge.Core.Settings;

internal static class LocalizationChecks
{
    public static int Run(MainWindow window, MainViewModel main, string settingsPath)
    {
        int checks = 0, failures = 0;
        var designerView = window.GetVisualDescendants().OfType<DesignerView>().Single();
        var designer = main.Designer;
        var store = new UserSettingsStore(settingsPath);

        // 1. SupportedLanguages resolution rules
        Check("auto resolves pt-BR on pt-BR OS",
            SupportedLanguages.ResolveEffectiveCode("auto", CultureInfo.GetCultureInfo("pt-BR")) == "pt-BR");
        Check("auto resolves pt-BR on pt-PT OS",
            SupportedLanguages.ResolveEffectiveCode("auto", CultureInfo.GetCultureInfo("pt-PT")) == "pt-BR");
        Check("auto resolves es on es-ES OS",
            SupportedLanguages.ResolveEffectiveCode("auto", CultureInfo.GetCultureInfo("es-ES")) == "es");
        Check("auto resolves es on es-MX OS",
            SupportedLanguages.ResolveEffectiveCode("auto", CultureInfo.GetCultureInfo("es-MX")) == "es");
        Check("auto resolves en on en-US OS",
            SupportedLanguages.ResolveEffectiveCode("auto", CultureInfo.GetCultureInfo("en-US")) == "en");
        Check("auto falls back to en on fr-FR OS",
            SupportedLanguages.ResolveEffectiveCode("auto", CultureInfo.GetCultureInfo("fr-FR")) == "en");
        Check("explicit override ignores OS culture",
            SupportedLanguages.ResolveEffectiveCode("es", CultureInfo.GetCultureInfo("pt-BR")) == "es");

        CultureInfo cultureBefore = CultureInfo.CurrentCulture;

        // 2. Live switching across en -> pt-BR -> es -> en without mutating CurrentCulture
        var mainTabs = window.FindControl<TabControl>("MainTabs")!;
        var inspectorTabs = designerView.FindControl<TabControl>("InspectorTabs")!;
        var repeatCaption = designerView.FindControl<TextBlock>("RepeatToolCaption")!;
        var setupButton = designerView.FindControl<Button>("LabelSetupButton")!;
        var fileMenu = designerView.GetVisualDescendants().OfType<Menu>().First()
            .Items.OfType<MenuItem>().First();

        designer.SetLanguagePreference(SupportedLanguages.PortugueseBrazil);
        Pump(150);
        Check("pt-BR persists to user-settings.json", store.Load().Language == "pt-BR");
        Check("pt-BR marks IsLanguagePortuguese", designer.IsLanguagePortuguese && !designer.IsLanguageEnglish && !designer.IsLanguageAuto);
        Check("pt-BR updates Viewer tab header", Equals(((TabItem)mainTabs.Items[1]!).Header, "Visualizador ZPL"));
        Check("pt-BR updates File menu header", Equals(fileMenu.Header, "_Arquivo"));
        Check("pt-BR updates Repeat rail caption", repeatCaption.Text == "Repetir");
        Check("pt-BR updates Label setup button", Equals(setupButton.Content, "Configurar etiqueta..."));
        Check("pt-BR updates WorkspaceStatus", designer.WorkspaceStatus == "Pronto");
        Check("pt-BR updates DocumentName", designer.DocumentName == "Sem título");
        Check("pt-BR updates ShortcutsViewModel", new ShortcutsViewModel().Groups[0].Title == "Arquivo");
        Check("pt-BR does not mutate CurrentCulture", CultureInfo.CurrentCulture.Equals(cultureBefore));

        // Verify a fresh DesignerViewModel restores persisted pt-BR setting
        Localizer.Instance.SetLanguage(SupportedLanguages.English);
        var reloaded = new DesignerViewModel(userSettingsStore: store);
        Check("fresh DesignerViewModel restores persisted pt-BR",
            reloaded.IsLanguagePortuguese && Localizer.Instance.CurrentLanguage == "pt-BR");
        reloaded.ShutDown();

        designer.SetLanguagePreference(SupportedLanguages.Spanish);
        Pump(150);
        Check("es persists to user-settings.json", store.Load().Language == "es");
        Check("es marks IsLanguageSpanish", designer.IsLanguageSpanish && !designer.IsLanguagePortuguese);
        Check("es updates Designer tab header", Equals(((TabItem)mainTabs.Items[0]!).Header, "Diseñador"));
        Check("es updates Viewer tab header", Equals(((TabItem)mainTabs.Items[1]!).Header, "Visor ZPL"));
        Check("es updates File menu header", Equals(fileMenu.Header, "_Archivo"));
        Check("es updates WorkspaceStatus", designer.WorkspaceStatus == "Listo");
        Check("es updates DocumentName", designer.DocumentName == "Sin título");
        Check("es updates ShortcutsViewModel", new ShortcutsViewModel().Groups[0].Title == "Archivo");
        Check("es does not mutate CurrentCulture", CultureInfo.CurrentCulture.Equals(cultureBefore));

        // 3. Layout & bounds check across all 3 languages at 1024x640 and 1440x900
        string outDir = Path.Combine(AppContext.BaseDirectory, "localization-screens");
        Directory.CreateDirectory(outDir);
        foreach (string lang in SupportedLanguages.ExplicitCodes)
        {
            designer.SetLanguagePreference(lang);
            Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
            foreach (var size in new[] { (1024, 640), (1440, 900) })
            {
                main.SelectedTab = MainViewModel.DesignerTab;
                window.Width = size.Item1;
                window.Height = size.Item2;
                Pump(200);

                var rail = designerView.FindControl<Border>("CreationRail")!;
                var railButtons = rail.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).ToArray();
                bool railFits = railButtons.All(t =>
                    t.TranslatePoint(default, rail) is { } p &&
                    p.X >= -1 && p.X + t.Bounds.Width <= rail.Bounds.Width + 1);
                Check($"{lang} {size.Item1}x{size.Item2}: all rail captions fit inside CreationRail", railFits);

                var inspectorPanel = designerView.FindControl<Border>("InspectorPanel")!;
                var tabItems = inspectorTabs.Items.OfType<TabItem>().ToArray();
                double? firstTabY = tabItems[0].TranslatePoint(default, inspectorPanel)?.Y;
                bool tabsFit = firstTabY is { } rowY && tabItems.All(ti =>
                    ti.TranslatePoint(default, inspectorPanel) is { } p &&
                    Math.Abs(p.Y - rowY) <= 1 &&
                    p.X >= -1 && p.X + ti.Bounds.Width <= inspectorPanel.Bounds.Width + 1 &&
                    ti.Bounds.Width + 0.5 >= ti.DesiredSize.Width);
                Check($"{lang} {size.Item1}x{size.Item2}: all 5 inspector tabs fit on one row without clipping", tabsFit);

                var setupBar = designerView.FindControl<Border>("LabelSetupBar")!;
                var setupButtons = setupBar.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToArray();
                bool barFits = setupButtons.All(b =>
                    b.TranslatePoint(default, setupBar) is { } p &&
                    p.X >= -1 && p.X + b.Bounds.Width <= setupBar.Bounds.Width + 1);
                Check($"{lang} {size.Item1}x{size.Item2}: top setup bar buttons fit", barFits);

                if (size.Item1 == 1440)
                {
                    using var frame = window.CaptureRenderedFrame();
                    frame?.Save(Path.Combine(outDir, $"designer-{lang}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);

                    main.SelectedTab = MainViewModel.ViewerTab;
                    Pump(200);
                    var viewerView = window.GetVisualDescendants().OfType<ViewerView>().Single();
                    var preview = viewerView.FindControl<ScrollViewer>("PreviewScroll")!;
                    Check($"{lang} {size.Item1}x{size.Item2}: viewer preview stays usable", preview.Bounds.Height >= 220);
                    using var vFrame = window.CaptureRenderedFrame();
                    vFrame?.Save(Path.Combine(outDir, $"viewer-{lang}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                }
            }
        }

        // Reset back to English
        designer.SetLanguagePreference(SupportedLanguages.English);
        Pump(100);
        Check("reset back to en restores Designer tab", Equals(((TabItem)mainTabs.Items[0]!).Header, "Designer"));

        Console.WriteLine($"{checks} localization checks graded, {failures} disagreed");
        designer.ShutDown();
        window.Close();
        return failures == 0 ? 0 : 1;

        void Check(string label, bool held)
        {
            checks++;
            if (!held) failures++;
            Console.WriteLine($"{(held ? "OK" : "FAIL")}  {label}");
        }
    }

    private static void Pump(int milliseconds)
    {
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < milliseconds)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(20);
        }
    }
}
