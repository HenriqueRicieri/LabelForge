using System;
using System.Collections.Generic;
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
        FindingSeverity.Error => "ERR",
        FindingSeverity.Warning => "WARN",
        _ => "INFO",
    };

    public string BadgeBackground => Finding.Severity switch
    {
        FindingSeverity.Error => "#DC2626",
        FindingSeverity.Warning => "#D97706",
        _ => "#2563EB",
    };
}
