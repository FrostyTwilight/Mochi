using System.Collections.ObjectModel;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Mochi.Frontend.Core;
using Mochi.Frontend.Services;
using Mochi.Frontend.ViewModels;

namespace Mochi.Frontend.Views;

public partial class SettingsDialog : Window
{
    private readonly WorkbenchStore _store;
    private readonly HashSet<string> _customSelection = new(StringComparer.Ordinal);
    private ToolPolicyPreset _currentPolicy;
    private bool _changingPolicy;

    public SettingsDialog(WorkbenchStore store)
    {
        _store = store;
        InitializeComponent();
        DataContext = this;

        PolicyCombo.ItemsSource = new[]
        {
            WorkbenchTools.DisplayName(ToolPolicyPreset.ReadOnly),
            WorkbenchTools.DisplayName(ToolPolicyPreset.ReadWrite),
            WorkbenchTools.DisplayName(ToolPolicyPreset.FullAccess),
            WorkbenchTools.DisplayName(ToolPolicyPreset.Custom)
        };
        ThinkingCombo.ItemsSource = new[]
        {
            WorkbenchTools.DisplayName(AgentThinkingLevel.Low),
            WorkbenchTools.DisplayName(AgentThinkingLevel.High),
            WorkbenchTools.DisplayName(AgentThinkingLevel.Max),
            WorkbenchTools.DisplayName(AgentThinkingLevel.None)
        };
        ThemeCombo.ItemsSource = new[]
        {
            WorkbenchTools.DisplayName(AppThemeMode.Light),
            WorkbenchTools.DisplayName(AppThemeMode.Dark),
            WorkbenchTools.DisplayName(AppThemeMode.System)
        };
        AccentCombo.ItemsSource = new[]
        {
            WorkbenchTools.DisplayName(AppAccent.Blue),
            WorkbenchTools.DisplayName(AppAccent.Teal),
            WorkbenchTools.DisplayName(AppAccent.Amber),
            WorkbenchTools.DisplayName(AppAccent.Purple),
            WorkbenchTools.DisplayName(AppAccent.Rose)
        };
        foreach (var tool in WorkbenchTools.Available)
        {
            ToolOptions.Add(new ToolOptionViewModel(tool.Name, tool.Title, tool.Description, OnToolToggled));
        }

        var settings = store.Data.Settings;
        _currentPolicy = settings.ToolPolicy;
        WorkspaceField.Text = Path.GetFullPath(WorkbenchWorkspace.Resolve(settings));
        var initialTools = settings.ToolPolicy == ToolPolicyPreset.Custom
            ? settings.CustomAllowedTools
            : WorkbenchTools.Resolve(settings);
        _customSelection.UnionWith(initialTools);

        _changingPolicy = true;
        PolicyCombo.SelectedIndex = (int)settings.ToolPolicy;
        ApplyPolicy(settings.ToolPolicy);
        _changingPolicy = false;
        ThinkingCombo.SelectedIndex = (int)settings.Thinking;
        MaxStepsInput.Value = settings.AgentMaxSteps;
        ShowReasoningCheck.IsChecked = settings.ShowReasoning;
        ShowToolCallsCheck.IsChecked = settings.ShowToolCalls;
        CtrlEnterCheck.IsChecked = settings.SendWithCtrlEnter;
        ThemeCombo.SelectedIndex = (int)settings.Theme;
        AccentCombo.SelectedIndex = (int)settings.Accent;
        try
        {
            ApiKeyField.Text = ApiKeyProtector.Unprotect(settings.ProtectedApiKey);
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException)
        {
            ShowError("无法解密已保存的 API Key，请重新输入。");
        }

        ShowApiKeyCheck.IsCheckedChanged += (_, _) =>
            ApiKeyField.RevealPassword = ShowApiKeyCheck.IsChecked == true;

        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        Opened += (_, _) => WorkspaceField.Focus();
    }

    public ObservableCollection<ToolOptionViewModel> ToolOptions { get; } = [];

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close(false);
            e.Handled = true;
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private async void OnBrowseClick(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择工作区",
            AllowMultiple = false
        });
        if (folders.Count == 0)
        {
            return;
        }

        var path = folders[0].TryGetLocalPath();
        if (path is null)
        {
            ShowError("只能选择本机文件夹。");
            return;
        }

        WorkspaceField.Text = path;
        ErrorText.IsVisible = false;
    }

    private void OnPolicyChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_changingPolicy || PolicyCombo.SelectedIndex < 0)
        {
            return;
        }

        var policy = (ToolPolicyPreset)PolicyCombo.SelectedIndex;
        _customSelection.Clear();
        _customSelection.UnionWith(ToolOptions.Where(tool => tool.IsSelected).Select(tool => tool.Name));
        _currentPolicy = policy;
        _changingPolicy = true;
        ApplyPolicy(policy);
        _changingPolicy = false;
    }

    private void ApplyPolicy(ToolPolicyPreset policy)
    {
        IEnumerable<string> selected = policy == ToolPolicyPreset.Custom
            ? _customSelection
            : WorkbenchTools.Resolve(new WorkbenchSettings { ToolPolicy = policy });
        foreach (var option in ToolOptions)
        {
            option.IsEnabled = policy == ToolPolicyPreset.Custom;
            option.IsSelected = selected.Contains(option.Name);
        }

        PolicyDescription.Text = policy switch
        {
            ToolPolicyPreset.ReadOnly => "只允许读取、列目录和搜索工作区；不会写入文件或执行 Shell。",
            ToolPolicyPreset.ReadWrite => "在只读基础上允许写入和精确编辑工作区文件。",
            ToolPolicyPreset.FullAccess => "包含工作区读写、Shell、JavaScript 和联网工具；Shell 可在当前用户权限下执行命令，请只在受信任的任务中启用。",
            ToolPolicyPreset.Custom => "下面勾选的工具会被允许；未勾选的工具会被禁用。",
            _ => throw new ArgumentOutOfRangeException(nameof(policy))
        };
    }

    private void OnToolToggled(ToolOptionViewModel option, bool selected)
    {
        if (_changingPolicy || _currentPolicy != ToolPolicyPreset.Custom)
        {
            return;
        }

        if (selected)
        {
            _customSelection.Add(option.Name);
        }
        else
        {
            _customSelection.Remove(option.Name);
        }
    }

    private void OnSaveClick(object? sender, RoutedEventArgs e) => Save();

    private void Save()
    {
        var text = WorkspaceField.Text?.Trim() ?? "";
        if (text.Length == 0 || !Path.IsPathFullyQualified(text))
        {
            ShowError("请输入完整的文件夹路径。");
            return;
        }

        var workspace = Path.GetFullPath(text);
        if (!Directory.Exists(workspace))
        {
            ShowError("工作区文件夹不存在，请重新选择。");
            return;
        }

        var maxSteps = (int)(MaxStepsInput.Value ?? 0);
        if (maxSteps is < WorkbenchSettings.MinAgentMaxSteps or > WorkbenchSettings.MaxAgentMaxSteps)
        {
            ShowError("最大步数必须在 1 到 64 之间。");
            return;
        }

        if (ThinkingCombo.SelectedIndex < 0)
        {
            ShowError("请选择思考强度。");
            return;
        }

        if (ThemeCombo.SelectedIndex < 0 || AccentCombo.SelectedIndex < 0)
        {
            ShowError("请选择界面主题和强调色。");
            return;
        }

        _customSelection.Clear();
        _customSelection.UnionWith(ToolOptions.Where(tool => tool.IsSelected).Select(tool => tool.Name));
        var update = new WorkbenchSettingsUpdate(
            workspace,
            _currentPolicy,
            [.. _customSelection],
            (AgentThinkingLevel)ThinkingCombo.SelectedIndex,
            maxSteps,
            ShowReasoningCheck.IsChecked == true,
            ShowToolCallsCheck.IsChecked == true,
            CtrlEnterCheck.IsChecked == true,
            (AppThemeMode)ThemeCombo.SelectedIndex,
            (AppAccent)AccentCombo.SelectedIndex,
            ApiKeyProtector.Protect(ApiKeyField.Text?.Trim() ?? ""));

        try
        {
            _store.UpdateSettings(update);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException)
        {
            ShowError(exception.Message);
            return;
        }

        Close(true);
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }
}
