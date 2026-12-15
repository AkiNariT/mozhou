# 墨舟 Mac 版 1.0.0 Preview 2

新加入的备份、标签、章节状态、回收站、资料对照及剧情核对见[写作与恢复说明](writing-preview.md)。

本分支新增 Avalonia 桌面程序，保留原有 WPF 程序。二者使用相同的 Mozhou.Core 书稿模型、保存事务、历史压缩算法、恢复流程、图片管理、文字工具及 Mozhou.Codex 服务客户端。

## 选择与打开

在「关于本机」中查看芯片。Apple 芯片使用 `osx-arm64`，Intel 处理器使用 `osx-x64`。两者都包含 .NET 8 桌面程序运行所需的文件。解压后保留完整的 Mozhou.app 应用包。

预览包只使用本地临时签名，没有 Apple Developer ID 和 Apple 公证，系统可能阻止启动。不要关闭系统安全检查。需要正式分发时应使用开发者证书重新签名并完成公证。

## 和 Windows 交换书稿

1. 先备份原稿。用 Windows v0.9.1 或本版保存，确认成功后退出，等复制或同步完成。
2. 复制整个 `.mozhou` 文件，在另一台电脑上从「打开小说」选择它。请勿在两台设备上同时编辑同一份文件。
3. 旧目录可选择其中的 `project.mozhou.json`，建议先另存为单文件。复制旧目录需要包括图片、聊天和备份等全部文件。
4. 单文件携带人物关系、图片与造型、时间线、伏笔、记忆、聊天和最近 30 份历史。恢复历史不会回退聊天。书架、词表、别名、字数统计、外观和模型配置为每台电脑的本机数据。Word、EPUB、TXT 和 Markdown 只用于正文交换。
5. 发生冲突时保留两个版本，在项目菜单另存副本。不要覆盖原件。完整 ZIP 解压后按旧目录打开。

## 常用操作

- ⌘N 新建，⌘O 打开，⌘S 保存，⇧⌘S 另存，⌘F 查找，⇧⌘F 替换。停止输入后自动保存。可按 Esc 退出专注模式。
- 侧栏中选择正文、人设、大纲、世界观、灵感和记忆。清空搜索后可拖动章节。人物关系网、图库、造型、时间线、伏笔、统计及校对见对应侧栏和「创作工具」。
- 写作搭档支持本机 Codex 和兼容 Chat Completions 的自定义服务。先检查上下文及服务地址。密钥仅在启用期间留在内存中。请先确认聊天、长期记忆和参考图是否适合随书分享。
- 从「版本与更新」可查找 Mac 版发布包及本机资料目录。Mac 不使用 Windows 的 EXE 更新器。将应用移出「应用程序」不会自动清除书稿和本机资料。

## 开发和验证

使用 .NET 8 SDK 和 Python 3.10 以上版本。Mac 工程使用 NuGet 官方源，Windows 工程沿用原有的离线配置。

```sh
dotnet restore Mozhou.Mac.Tests --source https://api.nuget.org/v3/index.json
dotnet run --project Mozhou.Mac.Tests -c Release --no-restore
bash packaging/build-mac.sh ./artifacts
```

最后一条在 macOS 上按当前架构构建，做临时签名、校验归档，解压后运行应用的 `--verify-bundle` 检查。该检查使用独立临时目录打开真实窗口，创建合成书稿、保存、重开并恢复历史，不读取个人书架。

独立分支上的 GitHub Actions 工作流使用 Windows v0.9.1 发布包和两个 macOS 架构的实际程序集，按 Windows → Mac → Windows → Mac 传递合成测试稿。每份样本都核对图片、关系、聊天、历史恢复和正文。流程仅创建短期测试产物，不发布正式版本。
