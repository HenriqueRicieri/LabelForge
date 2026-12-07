using System;
using System.Collections.Generic;
using LabelForge.App.Localization;
using LabelForge.Core.Checks;

namespace LabelForge.App.ViewModels;

/// <summary>Display row for one finding in the Designer's Preflight tab.</summary>
public sealed class PreflightItemViewModel(LabelFinding finding)
{
    public LabelFinding Finding { get; } = finding;

    public string Code => Finding.Code;

    public string Message => Finding.Message;

    public IReadOnlyList<Guid> ElementIds => Finding.ElementIds;

    public bool CanLocate => Finding.ElementIds.Count > 0;

    public string SeverityBadge => Finding.Severity switch
    {
        FindingSeverity.Error => Localizer.T("Preflight.BadgeErr"),
        FindingSeverity.Warning => Localizer.T("Preflight.BadgeWarn"),
        _ => Localizer.T("Preflight.BadgeInfo"),
    };

    public string BadgeBackground => Finding.Severity switch
    {
        FindingSeverity.Error => "#DC2626",
        FindingSeverity.Warning => "#D97706",
        _ => "#2563EB",
    };
}
