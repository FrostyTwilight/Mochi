namespace Mochi.Frontend.Core;

public sealed class RecordItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Content { get; set; } = "";
    public string Category { get; set; } = "灵感";
    public string Source { get; set; } = "速记";
    public List<string> Tags { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class Conversation
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "新对话";
    public string Category { get; set; } = "";
    public bool IsPinned { get; set; }
    public string? BackendSessionId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

/// <summary>Display-only message projection loaded from a Backend session on demand.</summary>
public sealed class ChatMessage
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Role { get; set; } = "user";
    public string Content { get; set; } = "";
    public string Origin { get; set; } = "local";
    public string Reasoning { get; set; } = "";
    public List<ChatToolCall> ToolCalls { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class ChatToolCall
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Arguments { get; set; } = "";
    public string Status { get; set; } = "running";
    public string? Result { get; set; }
}

public sealed class WorkbenchSettings
{
    public const double DefaultSidebarWidth = 270;
    public const double MinSidebarWidth = 220;
    public const double MaxSidebarWidth = 480;
    public const int DefaultAgentMaxSteps = 16;
    public const int MinAgentMaxSteps = 1;
    public const int MaxAgentMaxSteps = 64;

    public bool SendWithCtrlEnter { get; set; }
    public double SidebarWidth { get; set; } = DefaultSidebarWidth;
    public string WorkspacePath { get; set; } = "";
    public ToolPolicyPreset ToolPolicy { get; set; } = ToolPolicyPreset.ReadOnly;
    public List<string> CustomAllowedTools { get; set; } = [];
    public AgentThinkingLevel Thinking { get; set; } = AgentThinkingLevel.Low;
    public int AgentMaxSteps { get; set; } = DefaultAgentMaxSteps;
    public bool ShowReasoning { get; set; } = true;
    public bool ShowToolCalls { get; set; } = true;
    public AppThemeMode Theme { get; set; } = AppThemeMode.Light;
    public AppAccent Accent { get; set; } = AppAccent.Blue;
    public string ProtectedApiKey { get; set; } = "";
}

public sealed record WorkbenchSettingsUpdate(
    string WorkspacePath,
    ToolPolicyPreset ToolPolicy,
    IReadOnlyList<string> CustomAllowedTools,
    AgentThinkingLevel Thinking,
    int AgentMaxSteps,
    bool ShowReasoning,
    bool ShowToolCalls,
    bool SendWithCtrlEnter,
    AppThemeMode Theme = AppThemeMode.Light,
    AppAccent Accent = AppAccent.Blue,
    string ProtectedApiKey = "");

public sealed class WorkbenchData
{
    public int Version { get; set; } = 1;
    public List<RecordItem> Records { get; set; } = [];
    public List<Conversation> Conversations { get; set; } = [];
    public List<string> Categories { get; set; } = ["灵感", "工作", "学习", "生活", "未分类"];
    public WorkbenchSettings Settings { get; set; } = new();
}
