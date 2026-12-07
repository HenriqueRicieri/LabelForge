namespace LabelForge.App.ViewModels;

/// <summary>One autocomplete or catalog-palette entry representing a field, a script macro,
/// or a marker modifier (such as <c>@dd/MM/yyyy</c> or <c>@0,000</c>).</summary>
public sealed record FieldSuggestionItem(
    string InsertText,
    string DisplayName,
    string Detail,
    bool IsModifier = false,
    bool IsFunction = false)
{
    public bool HasDetail => !string.IsNullOrEmpty(Detail);

    public string KindBadge => IsModifier ? "MOD" : IsFunction ? "FN" : "FLD";

    public string BadgeBackground => IsModifier ? "#0F766E" : IsFunction ? "#7C3AED" : "#2563EB";

    public override string ToString() => InsertText;
}
