using LabelForge.Core.Fields;
using LabelForge.Core.Printers;

namespace LabelForge.Core.Checks;

/// <summary>External context that <see cref="LabelChecks.Run"/> needs beyond the document
/// itself (field catalog, target printer profile, and whether advisory review checks run).</summary>
public sealed record LabelCheckOptions(
    FieldCatalog? FieldCatalog = null,
    PrinterProfile? PrinterProfile = null,
    bool IncludeAdvisoryChecks = true);
