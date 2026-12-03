using System;
using CommunityToolkit.Mvvm.Input;
using LabelForge.Core.Printers;

namespace LabelForge.App.ViewModels;

/// <summary>One saved user printer row in Label setup &gt; My printers.</summary>
public sealed class UserPrinterEntryViewModel(PrinterProfile profile, Action<PrinterProfile> remove)
{
    public PrinterProfile Profile { get; } = profile;

    public string Display => Profile.ToString();

    public IRelayCommand RemoveCommand { get; } = new RelayCommand(() => remove(profile));
}
