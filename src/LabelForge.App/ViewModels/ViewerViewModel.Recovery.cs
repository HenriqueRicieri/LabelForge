using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LabelForge.App.Localization;
using LabelForge.Core.Io;

namespace LabelForge.App.ViewModels;

/// <summary>Crash snapshots of unsaved ZPL, offered on the next start as the Designer's are.</summary>
public partial class ViewerViewModel
{
    // Null for a viewer on its own, which must not write to the user's profile.
    private readonly RecoveryStore? _recovery;
    private RecoverySnapshot? _pendingRecovery;
    private (string Text, string? Path, string Inputs, bool Latin1, byte[]? Baseline)? _lastSnapshot;
    private bool _discardAccepted;

    public bool HasRecoveryOffer => _pendingRecovery is not null;

    public string RecoveryOffer => _pendingRecovery is not { } snapshot
        ? string.Empty
        : Localizer.F(
            "Recovery.Offer",
            snapshot.OriginalPath is { } path ? Path.GetFileName(path) : Localizer.T("Recovery.NeverSavedZpl"),
            snapshot.SavedAtUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture));

    /// <summary>Why there is no safety net right now. Kept apart from the status line, which
    /// the next render replaces.</summary>
    [ObservableProperty]
    public partial string RecoveryNote { get; private set; } = string.Empty;

    /// <summary>The user chose not to save, so the next shutdown leaves nothing to recover.
    /// Another edit takes the answer back.</summary>
    public void AcceptDiscard() => _discardAccepted = true;

    private void OfferRecovery()
    {
        _pendingRecovery = _recovery?.ClaimLatest();
        if (_recovery?.LastReadError is { Length: > 0 } error)
        {
            RecoveryNote = Localizer.F("Recovery.ReadError", error);
        }
    }

    /// <summary>Puts the recovered ZPL in the editor, still unsaved.</summary>
    /// <returns>False when the user kept the current ZPL or the work could not be moved to
    /// this session; the offer then stays.</returns>
    internal async Task<bool> RecoverAsync()
    {
        if (_pendingRecovery is null || !await CanReplaceAsync() || _pendingRecovery is not { } snapshot)
        {
            return false;
        }

        LoadZpl(snapshot.Lfl, snapshot.Latin1);
        foreach (string input in snapshot.ProtectedInputs ?? [])
        {
            _derivedFrom = _derivedFrom.Including(input);
        }

        _savedText = null;
        if (snapshot.OriginalPath is { } path)
        {
            _openedFilePath = path;
            DocumentName = Path.GetFileName(path);
            RestoreBaseline(path, snapshot.BaselineHash);
        }

        OnPropertyChanged(nameof(IsDirty));
        SnapshotForRecovery();
        if (IsDirty && _lastSnapshot is null)
        {
            return false;
        }

        DismissRecovery();
        return true;
    }

    /// <summary>A file that is still the one the work started from can be saved over as
    /// usual. Any other leaves no baseline, and saving then asks.</summary>
    private void RestoreBaseline(string path, string? hash)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (Hash(bytes) != hash)
            {
                return;
            }

            ZplTextRead read = ZplTextFile.Read(bytes);
            _savedText = read.Text;
            _savedBytes = bytes;
            _convertsOnSave = !ZplTextFile.ToBytes(read.Text, read.Recovered).AsSpan().SequenceEqual(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or System.Security.SecurityException or ArgumentException or NotSupportedException)
        {
        }
    }

    [RelayCommand]
    private void DismissRecovery()
    {
        if (_pendingRecovery is { } snapshot)
        {
            _recovery?.Discard(snapshot.SnapshotPath);
        }

        _pendingRecovery = null;
        OnPropertyChanged(nameof(RecoveryOffer));
        OnPropertyChanged(nameof(HasRecoveryOffer));
    }

    /// <summary>Brings this session's snapshot in line with the editor: written while there
    /// is unsaved ZPL, gone once there is none.</summary>
    private void SnapshotForRecovery()
    {
        if (_recovery is null)
        {
            return;
        }

        if (!IsDirty || string.IsNullOrWhiteSpace(ZplText))
        {
            if (_lastSnapshot is not null)
            {
                _lastSnapshot = null;
                _recovery.Clear();
            }

            return;
        }

        // The open file itself is not listed: saving back to it is allowed.
        DocumentSources inputs = _derivedFrom.Including(_csvPath);
        var current = (ZplText, _openedFilePath, string.Join('\n', inputs.Paths), _recovered, _savedBytes);
        if (_lastSnapshot == current)
        {
            return;
        }

        string? error = _recovery.Save(ZplText, _openedFilePath, inputs.Paths,
            latin1: _recovered, baselineHash: _savedBytes is null ? null : Hash(_savedBytes));
        if (error is null)
        {
            _lastSnapshot = current;
            RecoveryNote = string.Empty;
        }
        else
        {
            RecoveryNote = Localizer.F("Recovery.WriteError", error);
        }
    }

    private void EndRecovery()
    {
        if (_discardAccepted || !IsDirty)
        {
            _recovery?.Dispose();
            return;
        }

        SnapshotForRecovery();
        _recovery?.Release();
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}
