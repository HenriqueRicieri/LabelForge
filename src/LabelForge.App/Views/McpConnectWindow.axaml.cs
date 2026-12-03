using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;

namespace LabelForge.App.Views;

public partial class McpConnectWindow : Window
{
    public McpConnectWindow()
    {
        InitializeComponent();

        string mcpExe = ResolveMcpExecutablePath();
        string defaultRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "Labels");

        var config = new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                ["labelforge"] = new JsonObject
                {
                    ["command"] = mcpExe,
                    ["args"] = new JsonArray("--root", defaultRoot),
                },
            },
        };

        JsonSnippetBox.Text = config.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        CliSnippetBox.Text = $"claude mcp add labelforge -- \"{mcpExe}\" --root \"{defaultRoot}\"";
    }

    private static string ResolveMcpExecutablePath()
    {
        string sibling = Path.Combine(AppContext.BaseDirectory, "LabelForge.Mcp.exe");
        return File.Exists(sibling) ? sibling : "LabelForge.Mcp.exe";
    }

    private async void OnCopyJson(object? sender, RoutedEventArgs e)
    {
        if (Clipboard is null || string.IsNullOrEmpty(JsonSnippetBox.Text))
            return;

        try
        {
            await Clipboard.SetTextAsync(JsonSnippetBox.Text);
            CopyStatusLabel.Text = "Copied MCP JSON snippet to clipboard.";
        }
        catch
        {
            CopyStatusLabel.Text = "Could not access the clipboard.";
        }
    }

    private async void OnCopyCli(object? sender, RoutedEventArgs e)
    {
        if (Clipboard is null || string.IsNullOrEmpty(CliSnippetBox.Text))
            return;

        try
        {
            await Clipboard.SetTextAsync(CliSnippetBox.Text);
            CopyStatusLabel.Text = "Copied Claude Code command to clipboard.";
        }
        catch
        {
            CopyStatusLabel.Text = "Could not access the clipboard.";
        }
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
