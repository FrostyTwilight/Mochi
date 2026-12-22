namespace Mochi.Frontend.Core;

public enum ArtifactKind
{
    Review,
    Checklist,
    Note
}

public static class ArtifactKindExtensions
{
    public static string ToDisplayName(this ArtifactKind kind) => kind switch
    {
        ArtifactKind.Review => "主题复盘",
        ArtifactKind.Checklist => "行动清单",
        ArtifactKind.Note => "结构化笔记",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };
}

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
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
    public List<ChatMessage> Messages { get; set; } = [];
}

public sealed class ChatMessage
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Role { get; set; } = "user";
    public string Content { get; set; } = "";
    public string Origin { get; set; } = "local";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class Artifact
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public ArtifactKind Kind { get; set; } = ArtifactKind.Review;
    public string Content { get; set; } = "";
    public string? SourceConversationId { get; set; }
    public List<string> SourceRecordIds { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class WorkbenchSettings
{
    public bool SendWithCtrlEnter { get; set; }
}

public sealed class WorkbenchData
{
    public int Version { get; set; } = 1;
    public List<RecordItem> Records { get; set; } = [];
    public List<Conversation> Conversations { get; set; } = [];
    public List<Artifact> Artifacts { get; set; } = [];
    public List<string> Categories { get; set; } = ["灵感", "工作", "学习", "生活", "未分类"];
    public WorkbenchSettings Settings { get; set; } = new();
}
