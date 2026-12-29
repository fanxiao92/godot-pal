#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using Godot;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Tab 1 view ("静态校验与诊断" / Validation &amp; Diagnostics) of <see cref="GasBottomPanel"/>.
/// Renders structured diagnostics from <see cref="GasResourceValidationReport"/> and emits
/// click-to-jump navigation requests when a diagnostic row is selected or activated.
/// </summary>
[Tool]
public partial class GasValidationPanelView : VBoxContainer
{
    private readonly List<GasResourceValidationDiagnostic> _diagnostics = new();
    private readonly List<TreeItem> _rowItems = new();
    private readonly ReadOnlyCollection<GasResourceValidationDiagnostic> _readOnlyDiagnostics;

    private Label _summaryLabel = null!;
    private Tree _diagnosticsTree = null!;
    private bool _isRefreshing;
    private bool _isCleanedUp;

    public GasValidationPanelView()
    {
        Name = "ValidationView";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        _readOnlyDiagnostics = _diagnostics.AsReadOnly();

        BuildUi();
    }

    public event Action<GasResourceValidationDiagnostic>? DiagnosticNavigationRequested;

    public IReadOnlyList<GasResourceValidationDiagnostic> DisplayedDiagnostics => _readOnlyDiagnostics;

    public Tree DiagnosticsTree => _diagnosticsTree;

    public Label SummaryLabel => _summaryLabel;

    public void Refresh(GasResourceValidationReport? report)
    {
        if (_isCleanedUp)
        {
            return;
        }

        _isRefreshing = true;
        try
        {
            _diagnostics.Clear();
            _rowItems.Clear();
            _diagnosticsTree.Clear();
            TreeItem root = _diagnosticsTree.CreateItem();

            if (report is null)
            {
                _summaryLabel.Text = "Select a GAS Config Directory and click Validate / Load to inspect diagnostics.";
                return;
            }

            string statusNote = report.Status switch
            {
                GasValidationStatus.Valid => "Valid — All static validation checks passed.",
                GasValidationStatus.Unverified => "Unverified — tag_catalog.tres not found; structural & schema checks passed.",
                _ => "Invalid — Fix the errors below to unlock GAS Playground.",
            };

            _summaryLabel.Text =
                $"{statusNote} (Errors: {report.ErrorCount}, Warnings: {report.WarningCount}, Info: {report.InfoCount}) " +
                "— Click any row to select & inspect its .tres resource.";

            IReadOnlyList<GasResourceValidationDiagnostic> items = report.Diagnostics;
            for (int i = 0; i < items.Count; i++)
            {
                GasResourceValidationDiagnostic diag = items[i];
                _diagnostics.Add(diag);

                TreeItem row = _diagnosticsTree.CreateItem(root);
                row.SetMetadata(0, i);

                string resourceDisplay = FormatResourceDisplay(diag.ResourcePath);
                row.SetText(0, diag.Severity.ToString());
                row.SetText(1, diag.Code);
                row.SetText(2, resourceDisplay);
                row.SetText(3, diag.TargetId);
                row.SetText(4, diag.FieldPath);
                row.SetText(5, diag.Message);

                row.SetTooltipText(2, diag.ResourcePath);
                row.SetTooltipText(5, diag.Message);
                ApplySeverityTint(row, diag.Severity);

                _rowItems.Add(row);
            }
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    /// <summary>
    /// Programmatically selects a diagnostic row by index and runs the same navigation dispatch
    /// triggered by clicking a row in the Godot Editor.
    /// </summary>
    public bool SelectDiagnosticRow(int index)
    {
        if (_isCleanedUp || index < 0 || index >= _diagnostics.Count || index >= _rowItems.Count)
        {
            return false;
        }

        _isRefreshing = true;
        try
        {
            _rowItems[index].Select(0);
        }
        finally
        {
            _isRefreshing = false;
        }

        DispatchNavigation(_diagnostics[index]);
        return true;
    }

    public void Cleanup()
    {
        if (_isCleanedUp)
        {
            return;
        }

        _isCleanedUp = true;
        DiagnosticNavigationRequested = null;
        _diagnostics.Clear();
        _rowItems.Clear();

        if (_diagnosticsTree is not null && GodotObject.IsInstanceValid(_diagnosticsTree))
        {
            _diagnosticsTree.ItemSelected -= OnTreeItemSelected;
            _diagnosticsTree.ItemActivated -= OnTreeItemActivated;
        }
    }

    public override void _ExitTree()
    {
        Cleanup();
    }

    private void BuildUi()
    {
        _summaryLabel = new Label
        {
            Name = "ValidationSummaryLabel",
            Text = "Select a GAS Config Directory and click Validate / Load to inspect diagnostics.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        AddChild(_summaryLabel);

        _diagnosticsTree = new Tree
        {
            Name = "DiagnosticsTree",
            Columns = 6,
            ColumnTitlesVisible = true,
            HideRoot = true,
            SelectMode = Tree.SelectModeEnum.Row,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 140),
        };
        _diagnosticsTree.SetColumnTitle(0, "Severity");
        _diagnosticsTree.SetColumnTitle(1, "Code");
        _diagnosticsTree.SetColumnTitle(2, "Resource");
        _diagnosticsTree.SetColumnTitle(3, "TargetId");
        _diagnosticsTree.SetColumnTitle(4, "FieldPath");
        _diagnosticsTree.SetColumnTitle(5, "Message");

        _diagnosticsTree.SetColumnExpand(0, false);
        _diagnosticsTree.SetColumnCustomMinimumWidth(0, 80);
        _diagnosticsTree.SetColumnExpand(1, false);
        _diagnosticsTree.SetColumnCustomMinimumWidth(1, 160);
        _diagnosticsTree.SetColumnExpand(2, true);
        _diagnosticsTree.SetColumnExpandRatio(2, 2);
        _diagnosticsTree.SetColumnExpand(3, true);
        _diagnosticsTree.SetColumnExpandRatio(3, 1);
        _diagnosticsTree.SetColumnExpand(4, true);
        _diagnosticsTree.SetColumnExpandRatio(4, 1);
        _diagnosticsTree.SetColumnExpand(5, true);
        _diagnosticsTree.SetColumnExpandRatio(5, 3);

        _diagnosticsTree.ItemSelected += OnTreeItemSelected;
        _diagnosticsTree.ItemActivated += OnTreeItemActivated;
        AddChild(_diagnosticsTree);
    }

    private void OnTreeItemSelected()
    {
        if (_isRefreshing || _isCleanedUp)
        {
            return;
        }

        DispatchSelectedTreeItem();
    }

    private void OnTreeItemActivated()
    {
        if (_isRefreshing || _isCleanedUp)
        {
            return;
        }

        DispatchSelectedTreeItem();
    }

    private void DispatchSelectedTreeItem()
    {
        TreeItem? selected = _diagnosticsTree.GetSelected();
        if (selected is null)
        {
            return;
        }

        Variant meta = selected.GetMetadata(0);
        if (meta.VariantType != Variant.Type.Int)
        {
            return;
        }

        int index = meta.AsInt32();
        if (index < 0 || index >= _diagnostics.Count)
        {
            return;
        }

        DispatchNavigation(_diagnostics[index]);
    }

    private void DispatchNavigation(GasResourceValidationDiagnostic diagnostic)
    {
        DiagnosticNavigationRequested?.Invoke(diagnostic);
    }

    private static string FormatResourceDisplay(string resourcePath)
    {
        if (string.IsNullOrWhiteSpace(resourcePath))
        {
            return "-";
        }

        string fileName = Path.GetFileName(resourcePath);
        return string.IsNullOrWhiteSpace(fileName)
            ? resourcePath
            : $"{fileName} ({resourcePath})";
    }

    private static void ApplySeverityTint(TreeItem row, GasValidationSeverity severity)
    {
        Color tint = severity switch
        {
            GasValidationSeverity.Error => new Color(1.0f, 0.45f, 0.45f),
            GasValidationSeverity.Warning => new Color(1.0f, 0.82f, 0.35f),
            _ => new Color(0.65f, 0.85f, 1.0f),
        };
        row.SetCustomColor(0, tint);
    }
}
