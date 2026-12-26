using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using LabelForge.App.Localization;
using LabelForge.Core.Io;

namespace LabelForge.App.ViewModels;

/// <summary>Local inputs of a document or derived format. Capture the list before
/// switching editors or awaiting a render, even if the block picker is closed later.</summary>
public sealed class DocumentSources
{
    private readonly string[] _paths;
    internal IReadOnlyList<string> Paths => _paths;
    private DocumentSources(string[] paths) => _paths = paths;
    public static DocumentSources Empty { get; } = new([]);

    public DocumentSources Including(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || _paths.Any(p => FileIdentity.SamePath(p, path)))
        {
            return this;
        }

        return new DocumentSources([.. _paths, Path.GetFullPath(path)]);
    }

    internal DocumentSources IncludingInputsOf(DocumentSources other) =>
        other._paths.Aggregate(this, (sources, path) => sources.Including(path));

    internal void CheckDestination(string path)
    {
        if (_paths.Any(source => FileIdentity.SameFile(path, source)))
        {
            throw new SaveConflictException("SaveConflict.Source");
        }
    }

    public Task WriteExportAsync(string path, byte[] bytes) =>
        AtomicFile.WriteAllBytesAsync(path, bytes, beforeCommit: () => CheckDestination(path));

    internal Task WriteExportAsync(IStorageFile file, byte[] bytes) =>
        file.TryGetLocalPath() is { } path
            ? WriteExportAsync(path, bytes)
            : ViewerViewModel.WriteStreamAsync(file.OpenWriteAsync, bytes);
}

internal sealed class SaveConflictException(string key, bool allowReload = false)
    : IOException(Localizer.T(key))
{
    public bool AllowReload { get; } = allowReload;
}
