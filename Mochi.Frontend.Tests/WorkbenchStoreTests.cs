using Mochi.Frontend.Core;
using Mochi.Frontend.Services;

namespace Mochi.Frontend.Tests;

public sealed class WorkbenchStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "mochi-frontend-tests", Guid.NewGuid().ToString("N"));
    private readonly string _path;

    public WorkbenchStoreTests()
    {
        Directory.CreateDirectory(_directory);
        _path = Path.Combine(_directory, "workbench.json");
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void SaveAndReopen_PreservesRecordsConversationsAndBackendSessionId()
    {
        var store = WorkbenchStore.Open(_path);
        store.AddCategory("项目");
        var record = store.AddRecord("周五前整理访谈纪要", "项目", "导入");
        var conversation = store.CreateConversation();
        store.RecordPromptSent(conversation.Id, "先验证哪个问题？");
        store.SetBackendSessionId(conversation.Id, "backend-session-1");

        var reopened = WorkbenchStore.Open(_path);

        Assert.Equal("项目", reopened.Data.Categories[^2]);
        Assert.Equal(record.Content, reopened.Data.Records.Single().Content);
        Assert.Equal("backend-session-1", reopened.Data.Conversations.Single().BackendSessionId);
        Assert.Equal("先验证哪个问题", reopened.Data.Conversations.Single().Title);
        Assert.DoesNotContain("messages", File.ReadAllText(_path), StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(_path + ".tmp"));
    }

    [Fact]
    public void SearchRecords_FiltersByKeywordAndCategoryAndSortsNewestFirst()
    {
        var store = WorkbenchStore.Open(_path);
        var older = store.AddRecord("补货流程需要画成图", "工作");
        var newer = store.AddRecord("补货预测先用表格验证", "工作");
        store.AddRecord("周末去公园散步", "生活");

        var allMatches = store.SearchRecords("补货");
        var workMatches = store.SearchRecords("补货", "工作");

        Assert.Equal([newer.Id, older.Id], allMatches.Select(r => r.Id));
        Assert.Equal(2, workMatches.Count);
        Assert.Empty(store.SearchRecords("补货", "生活"));
    }

    [Fact]
    public void DeleteRecord_ReportsWhetherARecordWasRemoved()
    {
        var store = WorkbenchStore.Open(_path);
        var remove = store.AddRecord("要删除的记录", "灵感");

        Assert.True(store.DeleteRecord(remove.Id));
        Assert.False(store.DeleteRecord(remove.Id));
        Assert.Empty(store.Data.Records);
    }

    [Fact]
    public void CategoryManagement_MovesAffectedRecords()
    {
        var store = WorkbenchStore.Open(_path);
        var record = store.AddRecord("测试分类", "待定");

        store.RenameCategory("待定", "项目");
        Assert.Equal("项目", record.Category);
        Assert.Contains("项目", store.Data.Categories);
        Assert.DoesNotContain("待定", store.Data.Categories);

        store.DeleteCategory("项目");
        Assert.Equal(WorkbenchStore.Uncategorized, record.Category);
        Assert.Contains(WorkbenchStore.Uncategorized, store.Data.Categories);
    }

    [Fact]
    public void ConversationListing_PinsFirstThenUsesRecentActivity()
    {
        var store = WorkbenchStore.Open(_path);
        var first = store.CreateConversation("第一条");
        var second = store.CreateConversation("第二条");
        var third = store.CreateConversation("第三条");
        store.TogglePinConversation(second.Id);
        store.TouchConversation(first.Id);

        var listed = store.SearchConversations().Select(c => c.Id).ToList();

        Assert.Equal(second.Id, listed[0]);
        Assert.DoesNotContain(third.Id, listed.Take(2));
        Assert.Equal(3, listed.Count);
    }

    [Fact]
    public void NewWorkspace_StartsEmpty()
    {
        var store = WorkbenchStore.Open(_path);
        Assert.Empty(store.Data.Records);
        Assert.Empty(store.Data.Conversations);
        Assert.Contains(WorkbenchStore.Uncategorized, store.Data.Categories);

        store.AddRecord("唯一的真实记录", "灵感", "速记");
        var reopened = WorkbenchStore.Open(_path);
        Assert.Equal("唯一的真实记录", Assert.Single(reopened.Data.Records).Content);
    }

    [Fact]
    public void LegacyMessageMirror_IsIgnoredAndRemovedOnNextSave()
    {
        File.WriteAllText(_path, """
            {"records":[],"conversations":[{"id":"legacy","title":"旧会话","backendSessionId":"backend-old","messages":[{"role":"user","content":"应该被忽略"}]}],"categories":["未分类"],"settings":{}}
            """);

        var store = WorkbenchStore.Open(_path);
        var conversation = Assert.Single(store.Data.Conversations);
        Assert.Equal("backend-old", conversation.BackendSessionId);

        store.TouchConversation(conversation.Id);
        Assert.DoesNotContain("messages", File.ReadAllText(_path), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SidebarWidth_IsPersistedAndValidated()
    {
        var store = WorkbenchStore.Open(_path);

        store.SetSidebarWidth(342.56);
        var reopened = WorkbenchStore.Open(_path);

        Assert.Equal(342.6, reopened.Data.Settings.SidebarWidth);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            store.SetSidebarWidth(WorkbenchSettings.MinSidebarWidth - 1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            store.SetSidebarWidth(WorkbenchSettings.MaxSidebarWidth + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.SetSidebarWidth(double.NaN));
    }

    [Fact]
    public void AgentSettings_ArePersistedResolvedAndValidated()
    {
        var store = WorkbenchStore.Open(_path);
        var workspace = Path.Combine(_directory, "workspace");
        Directory.CreateDirectory(workspace);
        var protectedApiKey = ApiKeyProtector.Protect("sk-test-secret");

        store.UpdateSettings(Update(workspace, ToolPolicyPreset.Custom, ["read", "shell", "read"],
            AgentThinkingLevel.High, 24, showReasoning: false, showToolCalls: false, sendWithCtrlEnter: true,
            theme: AppThemeMode.Dark, accent: AppAccent.Teal, protectedApiKey: protectedApiKey));
        var reopened = WorkbenchStore.Open(_path);

        Assert.Equal(Path.GetFullPath(workspace), reopened.Data.Settings.WorkspacePath);
        Assert.Equal(ToolPolicyPreset.Custom, reopened.Data.Settings.ToolPolicy);
        Assert.Equal(["read", "shell"], reopened.Data.Settings.CustomAllowedTools);
        Assert.Equal(["read", "shell"], WorkbenchTools.Resolve(reopened.Data.Settings));
        Assert.Equal(AgentThinkingLevel.High, reopened.Data.Settings.Thinking);
        Assert.Equal(24, reopened.Data.Settings.AgentMaxSteps);
        Assert.False(reopened.Data.Settings.ShowReasoning);
        Assert.False(reopened.Data.Settings.ShowToolCalls);
        Assert.True(reopened.Data.Settings.SendWithCtrlEnter);
        Assert.Equal(AppThemeMode.Dark, reopened.Data.Settings.Theme);
        Assert.Equal(AppAccent.Teal, reopened.Data.Settings.Accent);
        Assert.Equal("sk-test-secret",
            ApiKeyProtector.Unprotect(reopened.Data.Settings.ProtectedApiKey));
        Assert.DoesNotContain("sk-test-secret", File.ReadAllText(_path));

        Assert.Throws<ArgumentException>(() =>
            store.UpdateSettings(Update("relative-workspace", ToolPolicyPreset.ReadOnly, [])));
        Assert.Throws<DirectoryNotFoundException>(() =>
            store.UpdateSettings(Update(Path.Combine(_directory, "missing"), ToolPolicyPreset.ReadOnly, [])));
        Assert.Throws<ArgumentException>(() =>
            store.UpdateSettings(Update(workspace, ToolPolicyPreset.Custom, ["not_a_tool"])));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            store.UpdateSettings(Update(workspace, ToolPolicyPreset.ReadOnly, [], maxSteps: 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            store.UpdateSettings(Update(workspace, ToolPolicyPreset.ReadOnly, [], maxSteps: 65)));
    }

    [Fact]
    public void ToolPolicyPresets_ExposeOnlyWorkspaceSafeTools()
    {
        var settings = new WorkbenchSettings();

        Assert.Equal(["read", "listdir", "grep"], WorkbenchTools.Resolve(settings));
        settings.ToolPolicy = ToolPolicyPreset.ReadWrite;
        Assert.Equal(["read", "listdir", "grep", "write", "edit"],
            WorkbenchTools.Resolve(settings));
        settings.ToolPolicy = ToolPolicyPreset.FullAccess;
        var full = WorkbenchTools.Resolve(settings);
        Assert.Equal(WorkbenchTools.Available.Select(tool => tool.Name), full);
        Assert.Contains("shell", full);
        Assert.Contains("webfetch", full);
        Assert.DoesNotContain("read_danger", full);
        Assert.DoesNotContain("shell_danger", full);
        Assert.Equal("low", WorkbenchTools.ThinkingValue(AgentThinkingLevel.Low));
        Assert.Equal("high", WorkbenchTools.ThinkingValue(AgentThinkingLevel.High));
        Assert.Equal("max", WorkbenchTools.ThinkingValue(AgentThinkingLevel.Max));
        Assert.Equal("none", WorkbenchTools.ThinkingValue(AgentThinkingLevel.None));
    }

    [Fact]
    public void OlderWorkbenchFiles_DefaultToReadOnlyAndDocumentsWorkspace()
    {
        File.WriteAllText(_path,
            """{"version":1,"records":[],"conversations":[],"categories":["未分类"]}""");

        var store = WorkbenchStore.Open(_path);

        Assert.Equal(ToolPolicyPreset.ReadOnly, store.Data.Settings.ToolPolicy);
        Assert.Equal("", store.Data.Settings.WorkspacePath);
        Assert.Empty(store.Data.Settings.CustomAllowedTools);
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            WorkbenchWorkspace.Resolve(store.Data.Settings));
        Assert.Equal(["read", "listdir", "grep"], WorkbenchTools.Resolve(store.Data.Settings));
        Assert.Equal(AgentThinkingLevel.Low, store.Data.Settings.Thinking);
        Assert.Equal(WorkbenchSettings.DefaultAgentMaxSteps, store.Data.Settings.AgentMaxSteps);
        Assert.True(store.Data.Settings.ShowReasoning);
        Assert.True(store.Data.Settings.ShowToolCalls);
        Assert.False(store.Data.Settings.SendWithCtrlEnter);
        Assert.Equal(AppThemeMode.Light, store.Data.Settings.Theme);
        Assert.Equal(AppAccent.Blue, store.Data.Settings.Accent);
        Assert.Equal("", store.Data.Settings.ProtectedApiKey);
    }

    [Fact]
    public void Conversations_AreMetadataOnly_AndSearchByTitle()
    {
        var store = WorkbenchStore.Open(_path);
        var conversation = store.CreateConversation();
        store.RecordPromptSent(conversation.Id, "先验证哪个问题？");
        store.SetBackendSessionId(conversation.Id, "backend-session-1");

        var reopened = WorkbenchStore.Open(_path);
        var saved = reopened.FindConversation(conversation.Id);
        Assert.Equal("先验证哪个问题", saved.Title);
        Assert.Equal("backend-session-1", saved.BackendSessionId);
        Assert.Single(reopened.SearchConversations("先验证"));
        Assert.Empty(reopened.SearchConversations("工具调用"));
        Assert.DoesNotContain("messages", File.ReadAllText(_path), StringComparison.OrdinalIgnoreCase);
    }

    private static WorkbenchSettingsUpdate Update(string workspace, ToolPolicyPreset policy,
        IReadOnlyList<string> tools, AgentThinkingLevel thinking = AgentThinkingLevel.Low,
        int maxSteps = WorkbenchSettings.DefaultAgentMaxSteps, bool showReasoning = true,
        bool showToolCalls = true, bool sendWithCtrlEnter = false,
        AppThemeMode theme = AppThemeMode.Light, AppAccent accent = AppAccent.Blue,
        string protectedApiKey = "") =>
        new(workspace, policy, tools, thinking, maxSteps, showReasoning, showToolCalls,
            sendWithCtrlEnter, theme, accent, protectedApiKey);
}
