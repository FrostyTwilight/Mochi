namespace Mochi.Frontend.Core;

public enum ToolPolicyPreset
{
    ReadOnly,
    ReadWrite,
    FullAccess,
    Custom
}

public enum AgentThinkingLevel
{
    Low,
    High,
    Max,
    None
}

public enum AppThemeMode
{
    Light,
    Dark,
    System
}

public enum AppAccent
{
    Blue,
    Teal,
    Amber,
    Purple,
    Rose
}

public sealed record WorkbenchToolInfo(string Name, string Title, string Description);

/// <summary>
/// The tools the workbench lets an Agent use, plus the named presets exposed by
/// the settings dialog. Unsafe "*_danger" tools are intentionally not selectable.
/// </summary>
public static class WorkbenchTools
{
    public static readonly IReadOnlyList<WorkbenchToolInfo> Available =
    [
        new("read", "读取文件", "读取工作区中的 UTF-8 文本文件。"),
        new("listdir", "列出目录", "列出工作区目录的直接子项。"),
        new("grep", "搜索内容", "用正则表达式搜索工作区文件。"),
        new("write", "写入文件", "在工作区创建或覆盖文件。"),
        new("edit", "编辑文件", "精确替换工作区文件中的文本。"),
        new("shell", "PowerShell", "在工作区运行 PowerShell 7 命令。"),
        new("js", "JavaScript", "在受限沙箱中运行 JavaScript。"),
        new("deepseek_web_search", "DeepSeek 联网搜索", "由 DeepSeek 服务端执行联网搜索。"),
        new("deepseek_read_url", "DeepSeek 阅读链接", "由 DeepSeek 服务端阅读消息中的链接。"),
        new("deepseek_web_search_local", "本地联网搜索", "通过 DeepSeek Search API 搜索网页。"),
        new("deepseek_read_url_local", "本地阅读链接", "通过 DeepSeek Fetch API 读取网页正文。"),
        new("webfetch", "抓取网页", "直接抓取 URL 并返回响应体。")
    ];

    public static readonly IReadOnlyList<string> ReadOnlyTools = ["read", "listdir", "grep"];
    public static readonly IReadOnlyList<string> ReadWriteTools =
        ["read", "listdir", "grep", "write", "edit"];
    public static readonly IReadOnlyList<string> FullAccessTools =
        [.. Available.Select(tool => tool.Name)];

    public static IReadOnlyList<string> Resolve(WorkbenchSettings settings) => settings.ToolPolicy switch
    {
        ToolPolicyPreset.ReadOnly => ReadOnlyTools,
        ToolPolicyPreset.ReadWrite => ReadWriteTools,
        ToolPolicyPreset.FullAccess => FullAccessTools,
        ToolPolicyPreset.Custom => ResolveCustom(settings.CustomAllowedTools),
        _ => throw new ArgumentOutOfRangeException(nameof(settings.ToolPolicy))
    };

    public static string DisplayName(ToolPolicyPreset policy) => policy switch
    {
        ToolPolicyPreset.ReadOnly => "只读",
        ToolPolicyPreset.ReadWrite => "工作区读写",
        ToolPolicyPreset.FullAccess => "完整工具",
        ToolPolicyPreset.Custom => "自定义",
        _ => throw new ArgumentOutOfRangeException(nameof(policy))
    };

    public static string DisplayName(AgentThinkingLevel level) => level switch
    {
        AgentThinkingLevel.Low => "低",
        AgentThinkingLevel.High => "高",
        AgentThinkingLevel.Max => "最高",
        AgentThinkingLevel.None => "关闭",
        _ => throw new ArgumentOutOfRangeException(nameof(level))
    };

    public static string ThinkingValue(AgentThinkingLevel level) => level switch
    {
        AgentThinkingLevel.Low => "low",
        AgentThinkingLevel.High => "high",
        AgentThinkingLevel.Max => "max",
        AgentThinkingLevel.None => "none",
        _ => throw new ArgumentOutOfRangeException(nameof(level))
    };

    public static string DisplayName(AppThemeMode mode) => mode switch
    {
        AppThemeMode.Light => "浅色",
        AppThemeMode.Dark => "深色",
        AppThemeMode.System => "跟随系统",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    public static string DisplayName(AppAccent accent) => accent switch
    {
        AppAccent.Blue => "Fluent 蓝",
        AppAccent.Teal => "薄荷青",
        AppAccent.Amber => "琥珀橙",
        AppAccent.Purple => "紫藤",
        AppAccent.Rose => "樱粉",
        _ => throw new ArgumentOutOfRangeException(nameof(accent))
    };

    private static IReadOnlyList<string> ResolveCustom(IReadOnlyList<string> allowedTools)
    {
        var known = Available.Select(tool => tool.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var tool in allowedTools)
        {
            if (!known.Contains(tool))
            {
                throw new InvalidOperationException($"未知的工具策略项：{tool}");
            }
        }

        return allowedTools.Distinct(StringComparer.Ordinal).ToArray();
    }
}

public static class WorkbenchWorkspace
{
    public static string Resolve(WorkbenchSettings settings) =>
        string.IsNullOrWhiteSpace(settings.WorkspacePath)
            ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            : settings.WorkspacePath;
}
