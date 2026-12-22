using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Mochi.Frontend.Core;

/// <summary>
/// The frontend's structured local store. All mutations are persisted with an
/// atomic replace so a crash cannot leave a half-written workbench behind.
/// </summary>
public sealed class WorkbenchStore
{
    public const string Uncategorized = "未分类";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private readonly TimeProvider _time;

    private WorkbenchStore(string filePath, WorkbenchData data, TimeProvider time)
    {
        FilePath = filePath;
        Data = data;
        _time = time;
    }

    public string FilePath { get; }
    public WorkbenchData Data { get; }

    public static WorkbenchStore Open(string filePath, bool seedOnFirstRun = true,
        TimeProvider? time = null, DateTimeOffset? now = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        time ??= TimeProvider.System;
        if (File.Exists(filePath))
        {
            var json = File.ReadAllText(filePath, Encoding.UTF8);
            var existing = JsonSerializer.Deserialize<WorkbenchData>(json, JsonOptions)
                ?? throw new InvalidDataException($"工作台数据文件为空：{filePath}");
            return new WorkbenchStore(filePath, existing, time);
        }

        var data = new WorkbenchData();
        if (seedOnFirstRun)
        {
            SeedData.Populate(data, now ?? time.GetLocalNow());
        }

        var store = new WorkbenchStore(filePath, data, time);
        store.Save();
        return store;
    }

    public void Save()
    {
        var directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporaryPath = FilePath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(Data, JsonOptions), Encoding.UTF8);
        File.Move(temporaryPath, FilePath, overwrite: true);
    }

    public RecordItem AddRecord(string content, string category, string source = "速记")
    {
        content = content.Trim();
        ArgumentException.ThrowIfNullOrWhiteSpace(content);
        category = EnsureCategoryValue(category);
        var now = _time.GetLocalNow();
        var record = new RecordItem
        {
            Content = content,
            Category = category,
            Source = source.Trim(),
            CreatedAt = now,
            UpdatedAt = now
        };
        Data.Records.Add(record);
        Save();
        return record;
    }

    public RecordItem UpdateRecord(string id, string content, string category)
    {
        var record = FindRecord(id);
        record.Content = content.Trim();
        ArgumentException.ThrowIfNullOrWhiteSpace(record.Content);
        record.Category = EnsureCategoryValue(category);
        record.UpdatedAt = _time.GetLocalNow();
        Save();
        return record;
    }

    public bool DeleteRecord(string id)
    {
        var removed = Data.Records.RemoveAll(r => r.Id == id) > 0;
        if (!removed)
        {
            return false;
        }

        Save();
        return true;
    }

    public RecordItem FindRecord(string id) =>
        Data.Records.FirstOrDefault(r => r.Id == id)
        ?? throw new KeyNotFoundException($"找不到记录：{id}");

    public IReadOnlyList<RecordItem> SearchRecords(string query = "", string category = "")
    {
        query = query.Trim();
        var records = Data.Records.AsEnumerable();
        if (!string.IsNullOrEmpty(category))
        {
            records = records.Where(r => r.Category == category);
        }

        if (query.Length > 0)
        {
            records = records.Where(r =>
                r.Content.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                r.Category.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                r.Source.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        return records.OrderByDescending(r => r.CreatedAt).ToList();
    }

    public void AddCategory(string name)
    {
        name = name.Trim();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (Data.Categories.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        Data.Categories.Insert(Math.Max(0, Data.Categories.Count - 1), name);
        Save();
    }

    public void RenameCategory(string oldName, string newName)
    {
        oldName = oldName.Trim();
        newName = newName.Trim();
        if (oldName == Uncategorized)
        {
            throw new InvalidOperationException("“未分类”是固定分类，不能重命名。");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(newName);
        if (oldName == newName)
        {
            return;
        }

        if (Data.Categories.Contains(newName, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"分类“{newName}”已经存在。");
        }

        var index = Data.Categories.FindIndex(c => c.Equals(oldName, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            throw new KeyNotFoundException($"找不到分类：{oldName}");
        }

        Data.Categories[index] = newName;
        foreach (var record in Data.Records.Where(r => r.Category == oldName))
        {
            record.Category = newName;
        }

        Save();
    }

    public void DeleteCategory(string name)
    {
        if (name == Uncategorized)
        {
            throw new InvalidOperationException("“未分类”是固定分类，不能删除。");
        }

        Data.Categories.RemoveAll(c => c == name);
        foreach (var record in Data.Records.Where(r => r.Category == name))
        {
            record.Category = Uncategorized;
        }

        Save();
    }

    public Conversation CreateConversation(string? title = null)
    {
        var now = _time.GetLocalNow();
        var conversation = new Conversation
        {
            Title = string.IsNullOrWhiteSpace(title) ? "新对话" : title.Trim(),
            CreatedAt = now,
            UpdatedAt = now
        };
        Data.Conversations.Add(conversation);
        Save();
        return conversation;
    }

    public ChatMessage AddMessage(string conversationId, string role, string content,
        string origin = "local", string reasoning = "", IReadOnlyList<ChatToolCall>? toolCalls = null)
    {
        var conversation = FindConversation(conversationId);
        var message = new ChatMessage
        {
            Role = role,
            Content = content.Trim(),
            Origin = origin,
            Reasoning = reasoning,
            ToolCalls = toolCalls is null ? [] : [.. toolCalls],
            CreatedAt = _time.GetLocalNow()
        };
        conversation.Messages.Add(message);
        conversation.UpdatedAt = message.CreatedAt;
        if (role == "user" && (conversation.Title == "新对话" || string.IsNullOrWhiteSpace(conversation.Title)))
        {
            conversation.Title = MakeConversationTitle(message.Content);
        }

        Save();
        return message;
    }

    public Conversation FindConversation(string id) =>
        Data.Conversations.FirstOrDefault(c => c.Id == id)
        ?? throw new KeyNotFoundException($"找不到会话：{id}");

    public void RenameConversation(string id, string title)
    {
        title = title.Trim();
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        var conversation = FindConversation(id);
        conversation.Title = title;
        conversation.UpdatedAt = _time.GetLocalNow();
        Save();
    }

    public void TogglePinConversation(string id)
    {
        var conversation = FindConversation(id);
        conversation.IsPinned = !conversation.IsPinned;
        conversation.UpdatedAt = _time.GetLocalNow();
        Save();
    }

    public bool DeleteConversation(string id)
    {
        var removed = Data.Conversations.RemoveAll(c => c.Id == id) > 0;
        if (removed)
        {
            Save();
        }

        return removed;
    }

    public IReadOnlyList<Conversation> SearchConversations(string query = "")
    {
        query = query.Trim();
        var conversations = Data.Conversations.AsEnumerable();
        if (query.Length > 0)
        {
            conversations = conversations.Where(c =>
                c.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                c.Messages.Any(m => m.Content.Contains(query, StringComparison.OrdinalIgnoreCase)));
        }

        return conversations
            .OrderByDescending(c => c.IsPinned)
            .ThenByDescending(c => c.UpdatedAt)
            .ToList();
    }

    public void SetBackendSessionId(string conversationId, string backendSessionId)
    {
        var conversation = FindConversation(conversationId);
        conversation.BackendSessionId = backendSessionId;
        Save();
    }

    public void CycleSendShortcut()
    {
        Data.Settings.SendWithCtrlEnter = !Data.Settings.SendWithCtrlEnter;
        Save();
    }

    public void SetSidebarWidth(double width)
    {
        if (!double.IsFinite(width) ||
            width < WorkbenchSettings.MinSidebarWidth ||
            width > WorkbenchSettings.MaxSidebarWidth)
        {
            throw new ArgumentOutOfRangeException(nameof(width),
                $"侧边栏宽度必须在 {WorkbenchSettings.MinSidebarWidth} 到 {WorkbenchSettings.MaxSidebarWidth} 之间。");
        }

        Data.Settings.SidebarWidth = Math.Round(width, 1);
        Save();
    }

    public void UpdateSettings(WorkbenchSettingsUpdate update)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(update.WorkspacePath);
        if (!Path.IsPathFullyQualified(update.WorkspacePath))
        {
            throw new ArgumentException("工作区必须是完整的文件夹路径。", nameof(update));
        }

        var fullPath = Path.GetFullPath(update.WorkspacePath);
        if (!Directory.Exists(fullPath))
        {
            throw new DirectoryNotFoundException($"工作区文件夹不存在：{fullPath}");
        }

        if (update.AgentMaxSteps is < WorkbenchSettings.MinAgentMaxSteps or > WorkbenchSettings.MaxAgentMaxSteps)
        {
            throw new ArgumentOutOfRangeException(nameof(update),
                $"Agent 最大步数必须在 {WorkbenchSettings.MinAgentMaxSteps} 到 {WorkbenchSettings.MaxAgentMaxSteps} 之间。");
        }

        if (!Enum.IsDefined(update.ToolPolicy))
        {
            throw new ArgumentOutOfRangeException(nameof(update), "未知的工具策略。");
        }

        if (!Enum.IsDefined(update.Thinking))
        {
            throw new ArgumentOutOfRangeException(nameof(update), "未知的思考强度。");
        }

        var knownTools = WorkbenchTools.Available.Select(tool => tool.Name)
            .ToHashSet(StringComparer.Ordinal);
        var tools = update.CustomAllowedTools.Distinct(StringComparer.Ordinal).ToArray();
        foreach (var tool in tools)
        {
            if (!knownTools.Contains(tool))
            {
                throw new ArgumentException($"未知工具：{tool}", nameof(update));
            }
        }

        Data.Settings.WorkspacePath = fullPath;
        Data.Settings.ToolPolicy = update.ToolPolicy;
        Data.Settings.CustomAllowedTools = [.. tools];
        Data.Settings.Thinking = update.Thinking;
        Data.Settings.AgentMaxSteps = update.AgentMaxSteps;
        Data.Settings.ShowReasoning = update.ShowReasoning;
        Data.Settings.ShowToolCalls = update.ShowToolCalls;
        Data.Settings.SendWithCtrlEnter = update.SendWithCtrlEnter;
        Save();
    }

    private string EnsureCategoryValue(string category)
    {
        category = string.IsNullOrWhiteSpace(category) ? Uncategorized : category.Trim();
        if (!Data.Categories.Contains(category, StringComparer.Ordinal))
        {
            Data.Categories.Insert(Math.Max(0, Data.Categories.Count - 1), category);
        }

        return category;
    }

    private static string MakeConversationTitle(string content)
    {
        var singleLine = content.Replace('\r', ' ').Replace('\n', ' ').Trim();
        var end = singleLine.IndexOfAny(['。', '！', '？', '!', '?', '；', ';']);
        if (end > 0)
        {
            singleLine = singleLine[..end];
        }

        return singleLine.Length <= 24 ? singleLine : singleLine[..24] + "…";
    }
}
