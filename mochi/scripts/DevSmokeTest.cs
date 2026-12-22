#if DEBUG
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;

namespace Mochi.UI;

/// <summary>Debug-only smoke flow for the basic workbench and the real Agent chat path.</summary>
public static class DevSmokeTest
{
    public static async void Run(Main ui)
    {
        var directory = System.Environment.GetEnvironmentVariable("MOCHI_SMOKE_DIR");
        if (string.IsNullOrWhiteSpace(directory))
        {
            directory = Path.Combine(ProjectSettings.GlobalizePath("user://"), "smoke");
        }

        Directory.CreateDirectory(directory);
        try
        {
            ApplyWindowSize(ui);
            await FramesAsync(ui, 3);
            SaveShot(ui, directory, "01-home.png");

            var recordsBefore = ui.Store.Data.Records.Count;
            ui.ComposerInput.Text = "需要补充一份周末补货的对照表，并约设计师过一遍首页原型。";
            Press(ui.SendButton);
            await FramesAsync(ui, 2);
            Check(ui.Store.Data.Records.Count == recordsBefore + 1, "composer adds a record");
            Check(ui.ComposerInput.Text.Length == 0, "composer clears after saving");

            var created = ui.Store.Data.Records[^1];
            ui.Dialogs.EditRecord(created.Id);
            await FrameAsync(ui);
            var editor = ui.GetNode<RecordEditorDialog>("DialogLayer/RecordEditorDialog");
            editor.GetNode<TextEdit>("%ContentEdit").Text += "（已校对）";
            Press(editor.GetNode<Button>("%SaveButton"));
            await FramesAsync(ui, 2);
            Check(ui.Store.Data.Records[^1].Content.EndsWith("（已校对）", StringComparison.Ordinal),
                "record editor saves");
            SaveShot(ui, directory, "02-home-after-edit.png");

            ui.Bus.Navigate(AppView.Records);
            await FramesAsync(ui, 2);
            var search = ui.Records.GetNode<LineEdit>("RecordSearch");
            search.Text = "库存";
            await FramesAsync(ui, 2);
            Check(ui.Records.GetNode<VBoxContainer>("RecordScroll/RecordList").GetChildCount() > 0,
                "record search returns matches");
            SaveShot(ui, directory, "03-records-search.png");

            var categoryDialog = ui.GetNode<CategoryManagerDialog>("DialogLayer/CategoryManagerDialog");
            ui.Dialogs.ManageCategories();
            await FrameAsync(ui);
            categoryDialog.GetNode<LineEdit>("%NewCategoryField").Text = "项目";
            Press(categoryDialog.GetNode<Button>("%AddButton"));
            await FramesAsync(ui, 2);
            Check(ui.Store.Data.Categories.Contains("项目"), "category add");
            var row = FindCategoryRow(categoryDialog, "项目");
            row.EmitSignal(CategoryRow.SignalName.RenameRequested, "项目");
            await FrameAsync(ui);
            var prompt = ui.GetNode<TextPromptDialog>("DialogLayer/TextPromptDialog");
            prompt.GetNode<LineEdit>("%Field").Text = "实验项目";
            Press(prompt.GetNode<Button>("%ConfirmButton"));
            await FramesAsync(ui, 2);
            Check(ui.Store.Data.Categories.Contains("实验项目") && !ui.Store.Data.Categories.Contains("项目"),
                "category rename");
            Check(categoryDialog.Visible, "category manager returns after rename");
            Press(categoryDialog.GetNode<Button>("%DoneButton"));
            await FrameAsync(ui);

            Press(ui.QuickCaptureButton);
            await FramesAsync(ui, 2);
            Check(ui.CaptureWindow.Visible, "quick capture window opens");
            var captureImage = ui.CaptureWindow.GetTexture().GetImage();
            captureImage.SavePng(Path.Combine(directory, "04-quick-capture-window.png"));
            ui.CaptureWindow.GetNode<TextEdit>("%CaptureEdit").Text = "悬窗速记：把补货流程画成一张图。";
            Press(ui.CaptureWindow.GetNode<Button>("%SaveButton"));
            await FramesAsync(ui, 2);
            Check(ui.Store.Data.Records[^1].Source == "速记悬窗", "quick capture saves with its source");
            ui.CaptureWindow.Hide();
            await FrameAsync(ui);

            Press(ui.NewConversationButton);
            await FramesAsync(ui, 2);
            ui.ComposerInput.Text = "你好，请用一句话介绍你自己。";
            Press(ui.SendButton);
            await FrameAsync(ui);
            await WaitUntilAsync(ui, () => !ui.Chat.IsReplying &&
                                           ui.Chat.CurrentConversation()?.Messages.Count >= 2, 20);
            await FramesAsync(ui, 3);
            var conversation = ui.Chat.CurrentConversation()!;
            Check(!string.IsNullOrWhiteSpace(conversation.BackendSessionId), "agent session id is stored");
            var reply = conversation.Messages.LastOrDefault(message => message.Role == "assistant");
            Check(reply is { Origin: "deepseek" }, "chat reply came from the agent");
            Check(reply!.Content.Contains("模拟流式回复", StringComparison.Ordinal),
                "agent reply content arrives over the real loop");
            SaveShot(ui, directory, "05-agent-chat.png");

            ui.ComposerInput.Text = "再详细一点。";
            Press(ui.SendButton);
            await Task.Delay(120);
            Press(ui.StopButton);
            await WaitUntilAsync(ui, () => !ui.Chat.IsReplying, 10);
            await FramesAsync(ui, 2);
            Check(ui.Chat.CurrentConversation()?.Messages[^1].Content.Contains("已停止", StringComparison.Ordinal) == true,
                "stop interrupts the agent run");
            SaveShot(ui, directory, "06-chat-after-stop.png");

            ui.Chat.RenameCurrent();
            await FrameAsync(ui);
            prompt.GetNode<LineEdit>("%Field").Text = "Mochi Agent 测试";
            Press(prompt.GetNode<Button>("%ConfirmButton"));
            await FramesAsync(ui, 2);
            Check(ui.Store.FindConversation(conversation.Id).Title == "Mochi Agent 测试", "conversation rename");
            Press(ui.PinButton);
            await FramesAsync(ui, 2);
            Check(ui.Store.FindConversation(conversation.Id).IsPinned, "conversation pin");
            SaveShot(ui, directory, "07-chat-renamed.png");

            var shortcutBefore = ui.Store.Data.Settings.SendWithCtrlEnter;
            Press(ui.ShortcutButton);
            Check(ui.Store.Data.Settings.SendWithCtrlEnter != shortcutBefore, "send shortcut toggles");
            Press(ui.ShortcutButton);
            Check(ui.Store.Data.Settings.SendWithCtrlEnter == shortcutBefore, "send shortcut toggles back");

            ui.Chat.DeleteCurrent();
            await FrameAsync(ui);
            var confirm = ui.GetNode<ConfirmDialog>("DialogLayer/ConfirmDialog");
            Press(confirm.GetNode<Button>("%ConfirmButton"));
            await FramesAsync(ui, 2);
            Check(ui.Store.Data.Conversations.All(c => c.Id != conversation.Id), "conversation delete");
            SaveShot(ui, directory, "08-after-delete.png");

            GD.Print("MOCHI_SMOKE_OK " + directory);
            ui.GetTree().Quit(0);
        }
        catch (Exception exception)
        {
            GD.PrintErr("MOCHI_SMOKE_FAIL " + exception);
            ui.GetTree().Quit(1);
        }
    }

    private static void ApplyWindowSize(Main ui)
    {
        var size = System.Environment.GetEnvironmentVariable("MOCHI_SMOKE_SIZE");
        if (string.IsNullOrWhiteSpace(size))
        {
            return;
        }

        var parts = size.Split('x');
        if (parts.Length == 2 && int.TryParse(parts[0], out var width) && int.TryParse(parts[1], out var height))
        {
            ui.GetWindow().Size = new Vector2I(width, height);
        }
    }

    private static CategoryRow FindCategoryRow(CategoryManagerDialog dialog, string category)
    {
        var list = dialog.GetNode<VBoxContainer>("%CategoryList");
        foreach (var child in list.GetChildren())
        {
            if (child is CategoryRow row && row.GetNode<Label>("%PillLabel").Text == category)
            {
                return row;
            }
        }

        throw new InvalidOperationException("Category row not found: " + category);
    }

    private static void Press(BaseButton button) => button.EmitSignal(BaseButton.SignalName.Pressed);

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Smoke check failed: " + message);
        }
    }

    private static async Task FrameAsync(Main ui) =>
        await ui.ToSignal(ui.GetTree(), SceneTree.SignalName.ProcessFrame);

    private static async Task FramesAsync(Main ui, int count)
    {
        for (var index = 0; index < count; index++)
        {
            await FrameAsync(ui);
        }
    }

    private static async Task WaitUntilAsync(Main ui, Func<bool> condition, double timeoutSeconds)
    {
        var started = Time.GetTicksMsec();
        while (!condition())
        {
            if (Time.GetTicksMsec() - started > timeoutSeconds * 1000)
            {
                throw new TimeoutException("Smoke wait timed out.");
            }

            await ui.ToSignal(ui.GetTree().CreateTimer(0.1), SceneTreeTimer.SignalName.Timeout);
        }
    }

    private static void SaveShot(Main ui, string directory, string fileName)
    {
        var image = ui.GetViewport().GetTexture().GetImage();
        var error = image.SavePng(Path.Combine(directory, fileName));
        if (error != Error.Ok)
        {
            throw new IOException($"Could not save smoke screenshot {fileName}: {error}");
        }
    }
}
#endif
