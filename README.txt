墨舟 Mozhou v0.9.0 · 本地小说工作台

墨舟是一款 Windows 本地小说写作工具，支持正文、人设、大纲、世界观、灵感、人物关系网和 AI 写作搭档。可以离线写作，AI 功能按需启用。

Windows x64 下载与启动
安装版 EXE
https://github.com/AkiNariT/mozhou/releases/download/v0.9.0/Mozhou-Setup-0.9.0-x64.exe
运行 Mozhou-Setup-0.9.0-x64.exe，按提示安装后从桌面或开始菜单启动。安装包自带 .NET 桌面运行环境。

便携版 ZIP
https://github.com/AkiNariT/mozhou/releases/download/v0.9.0/Mozhou-0.9.0-win-x64.zip
将 Mozhou-0.9.0-win-x64.zip 完整解压到新的可写目录，再运行 Mozhou.exe。保留旧目录，避免覆盖设置或书稿。
以上为 v0.9.0 的下载地址，文件可用性以 https://github.com/AkiNariT/mozhou/releases 为准。

开始使用
在书架选择「新建小说」，填写书名并选择 .mozhou 保存位置。「打开 / 导入小说」可选择 .mozhou 文档或旧目录中的 project.mozhou.json。
书架按最近打开排序，可搜索书名和简介。书稿移动后可从新位置重新打开或在书架重新定位。「移出书架」只移除书架记录，原稿保留。
编辑器顶部「返回书架」会先保存当前内容。保存失败或 AI 仍在工作时会阻止直接切换。
命令行可传入 .mozhou、旧项目目录或 project.mozhou.json 直接打开作品。

v0.9.0 整理与校对
在编辑器顶部打开「创作工具」。导入、导出、备份和恢复位于「项目」菜单。

全书查找与替换
按 Ctrl+F 或 Ctrl+H，默认查找正文，也可选择含标题与分类的章节、创作资料与关系或全部可编辑文字。预览后可逐处替换或按字段勾选批量替换。替换框留空会删除匹配文字。

敏感词与错别字检查
检查当前章或全部章节正文。可定位原文、忽略本章此词或确认后只修改一处。内置词条仅作提醒，不能替代人工校对或平台审核。
在「编辑与导入词表…」中增删行或追加 UTF-8 TXT。每行写一个敏感词，或用“错词=>建议”，如“再接再励=>再接再厉”。重复词以最后一条为准，保存后适用于本机所有作品。词表上限为 1 MiB 和 4,000 个不同的词。
校对修改与查找替换共用「创作工具 → 撤销上次批量替换」，仅可撤销本次打开书稿后的最近一次替换。相关字段如已改动，撤销会停止。

人物出场统计
按人设标题和可选别名统计章节正文中的文字提及。长名优先，同名冲突会提示并排除。可查首次、最近和各章次数，定位本章首次提及。代词、隐含出场和只被谈及的情况需自行判断。

章节历史对比与排序
在「项目」或「创作工具」打开「章节历史对比」，左右分别选择当前稿或历史归档。可只看变化、逐处跳转和复制单章正文。对比本身不会恢复或覆盖书稿。
在「正文写作」清空搜索，拖到目标章上半部或下半部即可插入其前方或后方。移动保留原标题、分卷和关联，不会自动改写章号。

写作与剧情
点击左下角「今日净增」或「创作工具 → 写作目标与每日统计」，设置每日和全书目标，按月查看记录。粘贴计入，删字扣减。整章删除、批量替换、历史恢复和 AI 直接追加不计入。统计按本机资料目录、书稿位置和作品标识区分，移动或另存后单独统计。
在书架或「创作工具 → 外观与排版」预览浅色和深色主题，调整编辑区字体、字号与行距。设置保存在本机。
在「剧情时间线」记录事件、时间和关联章节。在「伏笔与回收」登记埋设、预计回收与实际回收章节。打开正文时，侧栏提示本章到期与逾期的伏笔。时间线、伏笔和长期记忆随书稿保存。

Word 与 EPUB
在书架或「项目」导入 .docx、.epub，预览章节后用新的文件名创建 .mozhou 书稿。「项目」可导出这两种格式的正文。导入文件及其展开后的内容各自不得超过 256 MiB。
按标题样式、阅读顺序及可识别的分卷整理段落文本。图片、批注、脚注和复杂排版不在支持范围内。旧 .doc 与受保护电子书不支持。保留完整作品请另存为墨舟文档或打包备份 ZIP。

AI 写作搭档
启动时默认使用 Codex，需本机官方客户端和可用的 ChatGPT 登录。也可在「创作工具 → 模型与 API 设置…」添加兼容 Chat Completions 的服务，填写基址、模型 ID 和临时密钥。无需认证时密钥可留空。模型名每行一个或用逗号分隔，首项为默认模型，可选流式输出。
程序自动补全 /chat/completions。远程服务须用 HTTPS，本机回环地址可用 HTTP。服务名、地址、模型列表和流式选项保存在本机。密钥仅供本次启用，切换服务或退出后需重新输入。请勿把密钥写入地址、模型名或书稿。
自定义 API 每次发送前会提示核对接收地址与内容。费用和隐私条款以相应服务为准。聊天记录保存在书稿中。同一服务配置下的模型可共用近期对话，换用其他服务时不会自动附带原服务的聊天记录。
连接 Codex 或启用自定义 API 后，点击「提取设定」可分析选区或当前条目。发送前核对内容与截断情况。核对引文并勾选后才会新增人物、世界观或长期记忆。同类同名项不会被覆盖。
可将选区或 AI 回答存为长期记忆。切换书稿后「检索全书与长期记忆」默认关闭。打开后在本机挑选至多 8 段，其中最多 2 段记忆。没有关键词命中时可能附带最近记忆。请先查看上下文再发送。

保存、恢复与旧稿兼容
从 0.8.0 等旧版升级时，建议先备份书稿。打开旧文档不会改写历史。v0.9.0 保存 .mozhou 时逐份压缩新增历史，仅在压缩后更小时采用压缩格式。主稿、上一版和旧目录中的 JSON 保持原格式。
如需立即压缩已有历史，请选择「项目 → 另存为墨舟文档…」，使用新文件名。新副本会压缩可压缩的旧历史并去掉空闲页，原稿保留。
「项目 → 恢复历史版本…」会先保存当前稿件，再按归档时间列出历史。确认后恢复正文、设定、关系和图片引用，聊天不回退。可立即用「恢复上一次保存」返回刚才的稿件。历史上限仍为 30 份。
使用新功能后建议用 v0.9.0 或更新的兼容版本继续编辑。旧程序可能无法识别新增资料或压缩历史。需要普通 JSON 历史时请用本版导出 ZIP。
本机资料目录在安装版为 %LOCALAPPDATA%\Mozhou\UserData，在便携版为程序所在目录。词表 Proofreading.txt、按作品标识保存的人物别名 Characters 和写作记录 Writing 存放在此处，不随书稿或作品 ZIP 备份移动。首次沿用便携版主要导入书架和设置，以上资料需单独保留。

0.7.0 人设图造型
打开角色，在参考图卡片下点“造型起名”。可以只取组名，如“入学第一天”，也可以填写发型和衣着。同名图归为一组；三项均可组合筛选。在选中的组里添加图片，新图沿用同组共同特征。首次保存分类后，请用0.7.0或更新版本编辑这本小说。

0.6.0 独立小说文档
一本小说保存为一个 .mozhou，包含正文、设定、人物关系图、参考图、AI聊天和最近30次保存历史。
文档使用 Windows 系统提供的 SQLite 容器；自动保存成功即表示最新稿件已写入 .mozhou 文件。
移动或复制前，请等待保存完成并退出墨舟，再移动这个文档。写入期间旁边可能短暂出现 -journal 文件，正常提交后移除；图片预览临时缓存可再生，不需要一同移动。
旧版文件夹继续支持。打开旧稿后，在项目菜单选择“另存为墨舟文档…”，选定新文件；保存成功后切换到新文档，原文件夹保留。
继续使用旧格式时，须整体保留 project.mozhou.json、assistant-chat.json、assets/images、.bak 和 backups 等原目录内容。
安装版支持双击打开 .mozhou。Windows 询问打开方式时选择墨舟。
0.5.0 不能打开新 .mozhou 容器；新文档需要0.6.0或更新的兼容版本。
ZIP完整备份仍导出为旧版逻辑目录。解压后选择 project.mozhou.json 打开，不要把ZIP直接改名为 .mozhou。
安装版的书架和设置保存在 %LOCALAPPDATA%\Mozhou\UserData。初次从便携版转入时，可选旧程序目录沿用书架。旧手稿从原位置继续打开。书架或项目菜单的“版本与更新”可检查新版并进入 Windows 应用列表卸载。运行新版安装包即可升级，升级和卸载均保留作品、书架与设置。
详细使用说明见 docs/single-document-0.6.0.txt。

开发与运行
需要 Windows、.NET 8 SDK（含 WPF 桌面开发支持）。无外部 NuGet 包。
在此目录运行：
  dotnet restore Mozhou.Desktop/Mozhou.Desktop.csproj --disable-parallel -m:1 -p:BuildInParallel=false
  dotnet build Mozhou.Desktop/Mozhou.Desktop.csproj -c Release --no-restore -m:1
  dotnet run --project Mozhou.Desktop/Mozhou.Desktop.csproj -c Release --no-build

测试均为依赖最少的控制台 runner，不使用 dotnet test：
  dotnet run --project Mozhou.Core.Tests -c Release -p:BuildInParallel=false
  dotnet run --project Mozhou.Codex.Tests -c Release -p:BuildInParallel=false
  dotnet run --project Mozhou.Graph.Tests -c Release -p:BuildInParallel=false
  dotnet run --project Mozhou.Desktop.Tests -c Debug -p:BuildInParallel=false
  dotnet run --project Mozhou.Bookshelf.Tests -c Debug -p:BuildInParallel=false
如果要重新构建正在运行的程序，先正常关闭该程序。
协议测试启动受控子进程，不登录真实账号、不调用真实模型。
协议测试请通过上述 dotnet run 或构建出的 Mozhou.Codex.Tests.exe 启动；不要通过 dotnet Mozhou.Codex.Tests.dll 启动，因为 runner 使用自身进程路径创建模拟服务器。

发行
  dotnet publish Mozhou.Desktop/Mozhou.Desktop.csproj -c Release --no-restore -m:1 -o publish
以上命令生成开发用目录，运行时需有对应的 .NET 桌面运行环境。Windows 自包含安装包可通过 packaging/Publish-Payload.ps1 和 packaging/Build-Installer.ps1 构建，自带运行环境。完整构建步骤见 README.md。

代码结构
Mozhou.Core：项目模型、文件保存与冲突检测、备份、导出、写作上下文。
Mozhou.Codex：官方 Codex app-server 与自定义 Chat Completions 客户端、模型选择、生成与取消。
Mozhou.Desktop：WPF 编辑器、关系图、项目操作和 AI 对话。
*.Tests：真实临时文件、独立进程、WPF 图与编辑器回归检查。
docs：设计、计划、审查与验证记录。
Mozhou.Benchmarks：百万字稿件的统计微基准，仅测字数/段落统计，不含界面布局、磁盘保存和 AI。

0.4.1 优化
缓存未修改条目的字数和段落统计，避免每次输入重新扫描全部正文；弱引用缓存不保留已关闭小说。
AI 流式文字约每 40 毫秒合并刷新，结束、取消或报错时刷新剩余片段；连接失败清理客户端和旧模型选项。
保存时复用已验证的文件基线，保留原有逐字节冲突检测；ZIP 历史文件和聊天记录分块复制。
验证结果、性能测量条件及复现命令见 docs/optimization-0.4.1.txt。

0.5.0 条目参考图
人设、世界观和其他条目下方可以一次添加多张PNG/JPEG/BMP/GIF（首帧）参考图，点击放大与缩放，图库可折叠。
单张最多25 MiB、4000万像素。导入会保存图片副本，外部原图移动或删除不影响已导入图片；旧目录保存到assets/images，新 .mozhou 保存到文档内部。
移除只解除关联，保留文件供历史恢复；ZIP与另存副本包含图片。遇图片缺失，正文可编辑，但完整备份/副本会报错。
旧目录首次含图保存升级内部小说数据格式到2，需要0.5.0或更新兼容版本；旧稿无图片则保持格式1。新 .mozhou 容器整体需要0.6.0或更新兼容版本。
参考图不自动发送给Codex，也不嵌入正文TXT/Markdown导出。

0.4.3 朱砂折带图标
暖白底色与朱砂折面组成书页、小舟和 S 形留白，统一 EXE、窗口、任务栏、普通对话框及页头标识。
经过 AI 概念探索后重绘为不依赖字体的 SVG；SVG、PNG、多尺寸 ICO 位于 Mozhou.Desktop/Assets。
生成工具位于 tools/GenerateIcon，无第三方依赖，支持当前素材所用的路径、线性渐变及矩阵变换。

当前边界
正文使用纯文本编辑。分类和分卷为条目字段，未实现富文本、云同步或多人协作。
正文 Markdown/TXT 导出不含人设、图片等资料；整本小说可保存为 .mozhou 文档副本或创建 ZIP 备份。
Codex 依赖本机官方可执行文件与可用的 ChatGPT 登录，AI 请求需要网络并占用该账号额度。
早期适配记录 docs/codex-report.md 所列客户端为 Codex 0.164.0-alpha.11.1，其他版本可能需要调整。
Codex 或自定义 API 接收界面预览的写作上下文。采用内容前需自行复核。
接收文本后，由作者决定复制、追加到原条目或另存为笔记。

接口参考
https://learn.chatgpt.com/docs/app-server
https://learn.chatgpt.com/docs/auth
https://developers.openai.com/siwc/token-sharing-open-source/codex-app-server

尚未验证：不同电脑、不同 DPI/显示器组合、未来 Codex 版本，以及百万字稿件的完整编辑与保存流程。0.4.1 的百万字统计微基准不代表整机端到端性能。
