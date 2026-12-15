using System.Diagnostics;
using System.IO;
using static Mozhou.Desktop.BookshelfStartup;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Mozhou.Core;
namespace Mozhou.Desktop;
public partial class MainWindow
{
    private void SaveCopyClick(object sender, RoutedEventArgs e)
    {
        if (_store == null || !CanSwitchProjects()) return;
        var dialog = new SaveFileDialog
        {
            Title = "另存为完整墨舟文档（请选择新文件名）", Filter = "墨舟小说文档|*.mozhou",
            DefaultExt = ".mozhou", AddExtension = true, InitialDirectory = ProjectSaveDirectory(),
            FileName = SafeFilename(_project.Title) + (_store.IsDocument ? "-副本" : "") + ".mozhou", OverwritePrompt = false
        };
        if (dialog.ShowDialog(this) != true) return;
        var path = dialog.FileName;
        var legacyLocation = _store.IsDocument ? null : _store.Location;
        try
        {
            ValidateNewDocumentPath(path);
            SaveProjectCopy(path);
            OpenFolder(path);
            if (legacyLocation != null)
            {
                try { _bookshelf.Forget(legacyLocation); }
                catch (Exception ex) { _shelfNotice = "新文档已保存，旧书架入口可手动移除：" + ex.Message; }
            }
            MessageBox.Show(this, "完整小说文档已保存，已切换到新文档继续编辑。\n正文、设定、关系网和图片均包含在内，原稿保留。\n\n" + path, "文档已保存");
        }
        catch (Exception ex) { ShowError("保存副本失败", ex); }
    }
    private void SaveProjectCopy(string path)
    {
        if (_store == null) throw new InvalidOperationException("请先打开小说。");
        FinishAutoSave(); // A failed write must still allow saving a rescue copy.
        if (path.EndsWith(".mozhou", StringComparison.OrdinalIgnoreCase) && !Directory.Exists(path))
        {
            if (File.Exists(path)) throw new IOException("该文档已存在，请选择新的文件名，原文档不会被覆盖。");
            var chat = _chatDamaged ? null : System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(_chat);
            _store.SaveDocumentCopy(path, _project, chat);
            return;
        }
        var images = _store.Images;
        images.ValidateReferences(_project);
        images.CopyTo(path);
        var copy = System.Text.Json.JsonSerializer.Deserialize<NovelProject>(System.Text.Json.JsonSerializer.Serialize(_project))!;
        using var copyStore = new ProjectStore(path);
        copyStore.Save(copy);
        if (!_chatDamaged) File.WriteAllText(Path.Combine(path, "assistant-chat.json"), System.Text.Json.JsonSerializer.Serialize(_chat));
    }

    private void NewProjectClick(object sender, RoutedEventArgs e)
    {
        if (!CanSwitchProjects() || !Flush()) return;
        var title = Dialogs.Input(this, "新建小说", "小说名称", "我的新小说"); if (title == null) return;
        string clean = SafeFilename(title).Trim().TrimEnd('.'); if (string.IsNullOrWhiteSpace(clean)) clean = "新小说";
        var dialog = new SaveFileDialog
        {
            Title = "保存新小说文档", Filter = "墨舟小说文档|*.mozhou", DefaultExt = ".mozhou", AddExtension = true,
            FileName = clean + ".mozhou", InitialDirectory = ProjectSaveDirectory(), OverwritePrompt = false
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            ValidateNewDocumentPath(dialog.FileName);
            using var store = new ProjectStore(dialog.FileName);
            store.Save(ProjectContent.CreateEmpty(title));
            OpenFolder(dialog.FileName);
        }
        catch (Exception ex) { ShowError("创建小说失败", ex); }
    }
    private void OpenProjectClick(object sender, RoutedEventArgs e)
    {
        if (!CanSwitchProjects()) return;
        if (!Flush() && MessageBox.Show(this, "当前内容尚未保存。建议先在项目菜单中另存当前小说副本，保留全部修改。仍然重新打开或切换项目？", "尚未保存", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        var dialog = new OpenFileDialog
        {
            Title = "打开 / 导入小说", Filter = "墨舟小说文档|*.mozhou|旧版小说主文件|project.mozhou.json",
            CheckFileExists = true, InitialDirectory = ProjectSaveDirectory()
        };
        if (dialog.ShowDialog(this) == true) { try { OpenFolder(ProjectFolder(dialog.FileName)); } catch (Exception ex) { ShowError("打开小说失败", ex); } }
    }
    private string ProjectSaveDirectory() => _store == null ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        : Path.GetDirectoryName(_store.Location) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    private static void ValidateNewDocumentPath(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".mozhou", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请使用 .mozhou 扩展名保存完整小说文档。");
        if (File.Exists(path) || Directory.Exists(path))
            throw new IOException("该位置已存在文件或文件夹，请选择新的文件名，原稿不会被覆盖。");
    }
    private void ProjectMenuClick(object sender, RoutedEventArgs e) { if (sender is Button b) { b.ContextMenu.PlacementTarget = b; b.ContextMenu.IsOpen = true; } }
    private void RenameProjectClick(object sender, RoutedEventArgs e)
    {
        if (_store == null || !Flush()) return;
        var title = Dialogs.Input(this, "修改书名", "小说名称", _project.Title); if (title == null) return;
        var description = Dialogs.Input(this, "小说简介", "一句话概括这个故事", _project.Description, true);
        _project.Title = title; if (description != null) _project.Description = description;
        ProjectTitle.Text = title; Title = title + " · 墨舟"; ProjectDescription.Text = _project.Description; MarkDirty(); Flush();
    }
    private void RevealProjectClick(object sender, RoutedEventArgs e)
    {
        if (_store == null) return;
        var explorer = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
        if (_store.IsDocument) explorer.ArgumentList.Add("/select,");
        explorer.ArgumentList.Add(_store.Location);
        Process.Start(explorer);
    }
    private void ExportMarkdownClick(object sender, RoutedEventArgs e) => Export(false);
    private void ExportTextClick(object sender, RoutedEventArgs e) => Export(true);
    private void Export(bool plain)
    {
        if (_store == null) return;
        var dialog = new SaveFileDialog { Title = "导出小说正文", Filter = plain ? "纯文本|*.txt" : "Markdown|*.md", FileName = SafeFilename(_project.Title) + (plain ? ".txt" : ".md") };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            Flush();
            // Store retains the loaded model reference, including unsaved edits, and protects internal paths.
            if (ReviewExport() is not bool typeset) return;
            var store = _store;
            RunExchange("正在导出正文…", () =>
            {
                store.ExportReviewed(dialog.FileName,plain?"txt":"md",typeset,true);
                return true;
            });
            MessageBox.Show(this, "已导出到：\n" + dialog.FileName, "导出完成");
        }
        catch (Exception ex) { ShowError("导出失败", ex); }
    }
    private void BackupClick(object sender, RoutedEventArgs e)
    {
        if (_store == null || !Flush()) return;
        var dialog = new SaveFileDialog { Title = "备份整本小说", Filter = "ZIP 备份|*.zip", FileName = SafeFilename(_project.Title) + "-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".zip" };
        if (dialog.ShowDialog(this) == true) { try { _store.CreateBackup(dialog.FileName); MessageBox.Show(this, "备份已保存。", "墨舟"); } catch (Exception ex) { ShowError("备份失败", ex); } }
    }
    private void RestoreClick(object sender, RoutedEventArgs e)
    {
        try
        {
            RestorePreviousAfterSave(() => MessageBox.Show(this, "当前内容已保存。将恢复到上一次保存的版本。需要回到当前内容时，请从「恢复历史版本」选择刚归档的稿件。继续？",
                "恢复上一版本", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes);
        }
        catch (Exception ex) { ShowError("恢复失败", ex); }
    }
    internal void RestorePreviousAfterSave(Func<bool> confirm)
    {
        if (_store == null || !CanSwitchProjects() || !Flush() || !confirm()) return;
        if (_store.RestoreIfChanged(null) is { } restored) ShowRestoredProject(restored, "● 已恢复上一版本");
        else SetSaveStatus("● 上一版本与当前稿相同，无需恢复", false);
    }
    private void RestoreHistoryClick(object sender, RoutedEventArgs e)
    {
        try { RestoreFromHistory(names => Dialogs.SelectHistory(this, names)); }
        catch (Exception ex) { ShowError("恢复历史版本失败", ex); }
    }
    internal void RestoreFromHistory(Func<IReadOnlyList<string>, string?> choose)
    {
        // Save first so the last keystroke survives recovery and the picker sees the final retained list.
        if (_store == null || !CanSwitchProjects() || !Flush()) return;
        var name = choose(_store.ListHistory());
        if (name == null) return;
        if (_store.RestoreIfChanged(name) is { } restored) ShowRestoredProject(restored, "● 已恢复历史版本");
        else SetSaveStatus("● 所选历史与当前稿相同，无需恢复", false);
    }
    private void ShowRestoredProject(NovelProject restored, string status)
    {
        _replacementUndo = null;
        _project = restored;
        _dirty = false;
        CloseReferencePreview();
        ProjectTitle.Text = restored.Title;
        Title = restored.Title + " · 墨舟";
        ProjectDescription.Text = string.IsNullOrWhiteSpace(restored.Description) ? "属于你的故事，在这里展开。" : restored.Description;
        _loading = true;
        try { SearchBox.Clear(); }
        finally { _loading = false; }
        RefreshList();
        RefreshGraph();
        RememberCurrentProject();
        SetSaveStatus(status, false);
    }
    private static string SafeFilename(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
    private void HelpClick(object sender, RoutedEventArgs e) => Dialogs.Text(this, "使用墨舟", """
        墨舟 · 本地小说工作台

        1. 新建小说时选择保存位置，一本小说对应一个 .mozhou 文档。正文、人设、大纲、世界观、关系网、参考图、聊天和保存历史都在文档内。打开 / 导入选择该文件即可继续编辑。

        2. 旧版小说可选择 project.mozhou.json 打开，再用「项目 → 另存为墨舟文档…」转换。原文件夹保留，新文档保存成功后会直接切换过去。

        3. 在正文、人设、大纲、世界观或灵感中点击 ＋ 创建条目。编辑后 0.75 秒自动保存，Ctrl+S 立即保存。分卷、分类和标签用于整理资料。

        4. 人物关系页支持新增有向关系。拖动人物调整位置，双击打开人设，点击关系标签修改说明。

        5. 条目下方可添加多张 PNG/JPEG/BMP/GIF（首帧），点击缩略图放大。原图片保留，文档内另存一份；移除只解除关联，历史用图仍保留。单图最多 25 MiB、4000 万像素。参考图不自动发送给 Codex，也不嵌入正文导出。人设图下方可点击「造型起名」，为多张图取同一个组名，也可填写发型和衣着。选中造型名即可看整组，或同时按发型、衣着筛选。首次保存造型后，请用 0.7.0 或更新版本编辑这本小说。

        6. 项目菜单可导出正文 Markdown/TXT、创建完整 ZIP 备份、恢复上一次保存。选「恢复历史版本…」可按归档时间恢复旧稿，聊天记录不变。文档保留最近 30 份历史。「另存为墨舟文档…」可保留未保存内容，压缩旧历史并保留原稿。ZIP 解压后可打开其中的 project.mozhou.json。

        7. 移动或分享前，等待“已保存到本地”并关闭小说，再复制 .mozhou 文件即可。保存过程中可能暂时出现事务文件，请勿在此时移动。安装版可双击 .mozhou 打开。若 Windows 询问打开方式，请选择墨舟。

        8. 右侧可连接本机官方 Codex，使用 ChatGPT 登录。发送前可查看上下文，当前条目和勾选的设定会发往云端；默认不附带其他章节全文。回答可复制、追加到发起请求时的条目，或保存为灵感。路径检测失败时可点齿轮选择 codex.exe。

        9. 打开「创作工具 → 全书查找与替换」（Ctrl+F 或 Ctrl+H），默认只查章节正文。可改范围、预览、单处替换或按字段勾选。替换框留空会删除匹配文字。本次打开书稿期间可撤销最近一次替换，已改动的字段若又被修改，撤销会停止。

        10. 点击左下角「今日净增」设定每日和全书目标，填 0 可关闭。按本地日期统计正文编辑净增，粘贴计入，删字扣减。批量替换、历史恢复和资料编辑不计入。目标和每日记录仅随本机资料与书稿路径保存。可在「外观与排版」切换深色、字体、字号和行距。

        11. 在「剧情时间线」记录事件并关联章节。在「伏笔与回收」填写埋设章、预计和实际回收章。打开正文时侧栏按当前章节提示到期和逾期的伏笔。删除或调整章节后可筛选需要检查的关联。

        12. 连接 Codex 或配置 API 后，点「提取设定」分析选区或当前条目。先查看将要发送的内容，再核对原文、勾选候选项写入人设或世界观。已有同类同名条目不会被覆盖。

        13. 选中文字或从回答存入「长期记忆」。勾选「检索全书与长期记忆」后，本机会挑选相关片段，点「查看上下文」可核对出处和发送内容。切换书稿后默认关闭检索。时间线、伏笔和记忆随书稿保存。

        14. 「章节历史对比」可分别选择两个版本，按章节对照标题、分卷、摘要、标签、顺序和正文。勾选「只看差异」可快速浏览改动。复制单章正文不会恢复整本书稿。

        15. 清空左侧搜索后，用鼠标拖动正文章节。移到目标章节的上半部放在其前，下半部放在其后。移动不会改写标题中的数字或分卷名称。移动后可检查伏笔提醒。

        16. 在「创作工具」中按本机词表检查敏感词和疑似错词，可定位、忽略或确认后逐处修正。导入 UTF-8 词表时每行写一个提示词，或使用“错词=>建议”格式。可撤销最近一次修正。词表只提供线索，请自行复核。

        17. 「人物出场统计」按人设名称和本机保存的别名检索正文。可查看各章提及次数并定位。共用名字会标记歧义，提及次数不代表实际登场次数。

        18. 从书架或「项目」导入 .docx、.epub，核对章节后保存为新书稿。「项目」也可导出这两种格式。交换内容为正文、标题与可辨认的分卷，图片、批注、脚注及原排版不会保留。完整备份请使用 ZIP。

        19. 右上角的设置按钮可切换 Codex 或自定义 API。API 兼容 Chat Completions，可配置多组服务和模型，每行一个模型 ID。密钥只在本次启用时使用。发送时请核对目标、服务计费和内容。只使用可信服务。

        20. 「项目 → 版本与更新」可手动检查 GitHub 上的最新正式版。升级前请先备份书稿与设置，便携版请解压到新目录。

        正文使用纯文本编辑，可直接输入 Markdown。默认启动进入书架；“移出书架”只移除入口，不删除文档。字数按中文字符和英文单词估算。
        """);
}
