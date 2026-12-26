# ReleaseDeck 发布台

[官网](https://ReleaseHub.JudeKwong.com/) · [GitHub](https://github.com/JudeKwong/ReleaseHub) · [下载 0.1.0](https://github.com/JudeKwong/ReleaseHub/releases/tag/v0.1.0)

一个本地优先、只读优先的 Windows 发布总控台。它把散落在多个项目里的版本、发布目录、预检结果与 GitHub Release 收在一个窗口里，同时坚持三条底线：

- 扫描、预检不写被扫描的项目；
- 不自动改版本号，不自动提交、推送或结束进程；
- 所有写入（CHANGELOG、远端 Release）都先给出可审查的预览，再由你确认。

当前版本 **0.1.0**，M1–M5 均已实现。界面为中文，默认深色，使用 LiquidGlass 整窗真实桌面折射；外观三档可在设置中切换。

## 直接启动

按通用文件管理规则，本地只保留 `releases/<版本>/` 下的最小便携产物。当前版本的可执行文件：

```text
releases\0.1.0\ReleaseDeck-0.1.0-windows-x64-portable\ReleaseDeck-0.1.0-windows-x64-portable.exe
```

这是 **Windows x64 自包含单文件便携版**，不需要另装 .NET 运行时。目标系统要求 Windows 10 2004+ / Windows 11 x64。便携文件夹里同时保留 README、CHANGELOG、LICENSE、第三方声明、LiquidGlass 许可与 SHA256SUMS。Git 与 gh 是可选依赖：没有 Git 仍能看版本与发布目录；没有 gh 仍可使用只读看板、预检和本地发布向导（检查现有产物与更新日志），只是不能核对/发布 GitHub Release。不需要管理员权限，也不需要全局安装任何包。

> 0.1.0 已正式发布到 [GitHub Releases](https://github.com/JudeKwong/ReleaseHub/releases/tag/v0.1.0)，tag 为 `v0.1.0`。Release 资产包含单文件 EXE、完整便携包 ZIP 与 `SHA256SUMS.txt`；本地的 `releases\0.1.0\` 仍只保留最小便携文件夹。官网源码在 `website\`，Cloudflare Worker 配置在 `website-worker\`。

首次启动会创建：

```text
%APPDATA%\ReleaseDeck\
  config.json          扫描根目录、忽略/移除项、项目策略、外观与通知设置
  cache\catalog.json   最近一次扫描结果
  cache\remote.json    已读取的 GitHub Release 摘要
  runs\<运行编号>\      每次向导的 run.json、run.log、changelog.before.md 与 release-notes.md
  logs\app.log         应用自身异常的脱敏日志
```

首次启动时，如果预设的扫描根存在，会把它作为扫描根；否则进入“尚未登记项目”的空状态，提供“选择扫描目录…”和“添加项目目录…”。应用不会修改任何项目文件，也不会把你的项目数据发到任何服务器。

### 从源码构建

```powershell
dotnet build ReleaseDeck.sln -c Release
dotnet run --project src\ReleaseDeck.App -c Release

# 按发布规则编译：只把最小便携产物放进 releases\<版本>\
powershell -NoProfile -ExecutionPolicy Bypass -File tools\publish-release.ps1 -Verify
```

本机使用的 SDK 是 .NET 8；项目没有 PackageReference，离线可还原；只依赖 Windows SDK 自带的 WPF / WinRT 投影与 `third_party\LiquidGlass`。`publish-release.ps1` 在 `artifacts\release-staging\` 里完成构建与自检，再只把 `ReleaseDeck-<版本>-windows-x64-portable\` 便携文件夹复制到 `releases\<版本>\`；暂存、安装包式中间物、压缩包和旧副本不会留在版本目录里。`-Verify` 会启动打包后的真实窗口做一次启动探针（不写入项目）。

## 界面与外观

- 左侧是看板 / 发布记录 / 设置。
- 看板中间是精简的项目列表（项目名、版本、渠道、一个状态词）；右侧是当前项目的版本摘要，通过“概览 / 预检 / 发布”分段切换，不跳页。
- 版本依据、技术栈、策略摘要与“忽略 / 移除”等次要操作默认折叠在“版本依据与技术栈”“项目操作与状态”里；预检只列出需要处理的问题，通过项只计数。需要时展开即可，主界面不铺满细节。
- 首次启动或扫描不到项目时显示空状态；搜索无结果会单独说明。
- 设置 → 外观：
  - **自然融合**（默认）：常驻柔和玻璃，`Highlight .62 / Refraction 26 / Edge 22 / Blur .50`。
  - **低调微光**：更接近实底，`Highlight .45 / Refraction 14 / Edge 14 / Blur .70`。
  - **晶莹通透**：高光与清晰通道色散更强，`Highlight .95 / Refraction 34 / Edge 26 / Blur .15 / Dispersion .40`（库只在模糊低于 0.25 的清晰通道做色散）。
  - 三档共用同一层整窗 `LiquidGlassLayer`；不叠第二层抓屏玻璃。切换即时应用并持久化到配置。
  - “启用整窗 LiquidGlass”可关闭真实折射。抓屏排除失败、窗口被最小化或抓屏失败时使用不透明回退。
- 真实折射开启时，本窗口通过 `WDA_EXCLUDEFROMCAPTURE` 被排除出系统截图和录屏；想被截到请关闭玻璃。程序可加 `--no-glass` 以不透明外观启动（不改配置）。
- LiquidGlass 源码以 MIT 复制在 `third_party\LiquidGlass`；许可与 Atrium 声明见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。黄金哈希自检结果为 `09268A4D…53B7FB`。

## 项目发现、版本与渠道

- 扫描根下的顶层目录有 README / CHANGELOG / releases / `.git` / 工程清单等标记时成为项目候选；不写死项目名单。`ReleaseHub` 自身用 `.releasedeck-app` 标记排除。
- 总目录不是仓库时，若近层唯一嵌套 Git 仓库带主工程，则该仓库绑定为代码仓库（例如 `WinIsland\WinIsland-main`）；有多个嵌套仓库时不猜测，看板显示“嵌套仓库不明确”。
- 技术栈从 `.sln/.slnx`、csproj / props、package.json、Android 清单 / Gradle、浏览器扩展 manifest 等文件提取；网站与 Electron 仅作标签识别。
- 候选版本来源：.NET `InformationalVersion > Version > VersionPrefix`、`package.json`、扩展 manifest、Android `versionName` / Gradle、README 中明确的“当前版本 / 版本 / 最新发布”句、CHANGELOG 顶部版本标题、`releases/<版本>/`。
- 统一规范化为 `x.y.z`、`x.y.zbetaN`、`x.y.zrcN`；接受 `1.0.5-beta5`、`v1.0.5`、`1.0.5-beta.6`。模板占位符（如 `__VERSION__`）和 shields 徽章不算版本证据。
- **采用规则**：
  - 同一个版本有至少两类强证据（构建清单 / CHANGELOG / 最新发布目录）相互印证 → 高置信采用；
  - 只有单一主要来源 → 中置信采用并提示尚无第二类证据；
  - 只有 README 或目录 → 低置信“推断”；
  - 多个置信来源并列、或主要来源等权冲突 → “版本待确认”，不静默选一个。
- README 落后或 CHANGELOG 还没写到当前版本会作为“文档版本落后”提醒，不自动改；构建清单 / package / Android 之间的主要来源冲突仍是阻断项。
- 渠道：带 `beta` / `rc` 的阶段号属于“本地 Beta / 本地 RC”，不带阶段号的纯数值版本属于“正式”；是否已发布到远端单独显示，不把“本地有正式号”误报为“已发布”。
- “相对最新正式版”取本地 `releases/` 与已读取的远端摘要中最高正式版，显示高/低/一致或“暂无正式版”。“最后本地产物”取最新本地版本目录内所有文件的最新写入时间；“最后远端发布”来自 GitHub Release `publishedAt`，需要刷新过远端。
- 在概览里，beta/rc 会显示“下一迭代建议：…beta(n+1)”之类的**纯文字建议**；ReleaseDeck 从不自动修改任何版本文件，也从不自动改主版本号。

## 只读预检

入口：右侧“预检”。点“重新检查”时先只读刷新该项目的版本 / Git / 发布目录，再运行预检，所以外部把它改 dirty、删 release、改坏版本后，点一次即可真实反映。

检查范围：

1. 版本判定与来源一致性（阻断 / 注意 / 通过）。
2. Git 工作区是否 dirty；正式版上传前硬性要求干净。
3. 只读提示 `releases` 中明显的安装包 / 压缩包数量（信息提示）；不再按 LocalKeep 判定冗余或缺失，也不会删除任何本地文件。
4. 发布目录中疑似个人配置、数据库或密钥文件（只按文件名 / 路径，不打开内容）。
5. 疑似密钥：
   - 敏感目录 / 文件名（`.secrets`、`keystore`、`*.pem`、`*.pfx`、`*APIKey*.txt`、`*secret*.json` 等）只按路径报告，**不会打开该文件**；
   - 其他文本文件用常见模式检查（`sk-`、GitHub / AWS / Google / Slack token、PEM 私钥头、通用凭据赋值）；命中只记“路径:行号 + 规则名”，不显示、不保存命中文本或整行。
6. 发布设置是否完整（GitHub 仓库、上传范围、tag 等）。

阻断项会阻止向导继续；文档版本滞后是“注意”，安装包 / 压缩包只是信息提示，不会阻止进入向导（发布前仍要通过“检查现有产物”）。密钥 / 发布目录中的个人数据等阻断项在 MVP 中不能一键放行；需要先人工处理来源或文件。

## 发布向导

ReleaseDeck **不运行构建或打包命令，也不会删除项目里的任何文件**。请用你习惯的工具先完成构建 / 打包，把成品放进 `releases/<版本>/`（或你在“发布设置”里指定的发布文件夹）。在项目右侧“发布”分段点击“开始发布”，五步显示在同一屏：

```text
预检 → 检查现有产物 → 更新日志 → GitHub Release → 核对远端资产
```

关键行为：

- **开始前**：只读刷新项目快照并要求“发布设置”完整；预检有阻断项时在写入前停止。
- **检查现有产物**：只读检查 `releases/<版本>/` 是否存在、非空。缺少时直接停止并显示预期目录——不会运行构建命令、不会写 CHANGELOG、不会上传。
- **日志**：预检、上传与回读过程会写入 `runs/<id>/run.log` 并实时显示；显示和落盘前均先打码。
- **绝不结束进程**：停止按钮只标记“不再继续后续步骤”；已启动的 gh 进程自行退出后才生效。关闭窗口时若上传仍在进行，窗口会拒绝关闭并解释原因，不会杀进程。应用退出也不会主动终止由它启动的进程。
- **更新日志**：先生成草稿并写入 `ChangelogDialog` 的可编辑预览；右侧显示写入后的预览。确认才写入，写入前核对该文件在预览后未被人改动；CHANGELOG 已含此版本时只提示不重复写入。原文件备份在 `runs/<id>/changelog.before.md`。旧版本的日志段不会丢。目标 CHANGELOG 必须是有效 UTF-8；检测到非 UTF-8 会拒绝改写并保留原文件，不会悄悄转码或替换字符。
- **Beta / RC**：第 4、5 步显示“跳过”；不会以任何理由上传，也不会改动或删除本地产物。
- **正式版写入 CHANGELOG 之后**：如果 Git 工作区因此变 dirty，向导会暂停且**不会自动提交或推送**。请在外部 Git 客户端提交或还原工作区，再点“检查 Git 并继续发布”。暂停期间没有远端写入。
- **GitHub Release**：
  1. 用本机 gh CLI（或继承的 `GH_TOKEN` / `GITHUB_TOKEN` 环境变量）操作，不把 token 写入配置、缓存或日志；
  2. 只对正式版执行；不会创建或推送 tag：远端 tag 必须已存在，命令带 `--verify-tag`；不自动 commit / push；已有正式 Release 或已有草稿 Release 时不覆盖，直接停止；
  3. 第一次最终确认单列出仓库、tag、提交、标题与**全部待上传资产**。确认后创建 **草稿** Release 并上传全量资产；
  4. 立即回读远端草稿资产清单，按名字与字节大小比对缺失 / 多余 / 大小不符；不通过就停在草稿，绝不正式发布；
  5. 草稿核对通过后再次确认正式发布；之后再次回读 Release，确认 `draft=false` 且资产仍一致。只有这一步成功才算发布完成；
  6. 任何失败都保留日志与步骤状态。不自动删除远端草稿；已有草稿需要用 GitHub 或其他工具人工处理。
- **不改本地文件**：没有本地清理步骤。发布完成后，`releases/<版本>/` 里原本有什么文件就仍然有什么文件；本地产物保留多少完全由你决定。ReleaseDeck 也不会删除空目录、重建或改名你的文件。

运行记录与脱敏日志在左侧“发布记录”里可查。暂停恢复状态（等待 Git 干净、等待正式发布确认）只保留在当前应用会话内、且绑定当前选中的项目；在暂停期间切换项目、改变筛选或搜索让该项目离开列表，会结束当前面板的恢复（不会丢运行记录、不会改动远端草稿，但再次上传会被已有草稿阻断，需要人工处理）。关闭应用后同理，请根据运行记录和远端现状人工处理。

## 发布设置

在项目概览点“发布设置…”。首屏只问两件事：

1. **上传到哪里**：GitHub 仓库通常已从 Git 自动填好，不用改；只做本地发布可留空。
2. **上传哪些文件**：
   - 默认“全部产物（推荐）”——上传当前 `releases/<版本>/` 目录里的全部文件，不用填规则。
   - 选“自己选文件”会出现文件选择器：列出当前版本目录中的文件与大小，默认全选，取消勾选不想上传的文件即可。若还没有现成版本目录，会提示你先放入产物。
   - 选择“自己选文件”后，之后新加进目录的文件不会自动包含；要持续包含全部新产物，请用“全部产物（推荐）”。

没有构建 / 打包参数、本地保留规则或本地清理设置要填；ReleaseDeck 不运行构建命令，也不删除项目里的任何文件。版本标签格式、目录、CHANGELOG、显示名称、网站 / 商店状态都在默认折叠的“高级选项（通常不用改）”里。设置只保存在 `%APPDATA%\ReleaseDeck\config.json`，不写入项目。每个项目是一个独立 JSON 对象，主要字段：

| 字段 | 含义 |
| --- | --- |
| `displayName` / `repository` | 可选显示名 / GitHub `owner/name` 覆盖（默认取项目标签与 git origin） |
| `releaseFolder` | 项目内发布根，默认 `releases` |
| `remoteAssets` | 留空 = 上传当前版本目录里的全部产物（推荐，也是设置界面默认）；填了规则则只上传匹配它的文件。文件选择器会写入选中的具体相对路径，旧配置里的通配规则仍可读取 |
| `changelogPath` / `changelogHeadingTemplate` | CHANGELOG 路径与新版标题模板；路径必须在项目根 / 仓库根内 |
| `tagTemplate` | 必须包含 `{version}`，默认 `v{version}` |
| `websiteStatus` / `storeStatus` / `amoStatus` | 仅手动显示的状态文字；不执行网站部署、商店或 AMO 提交，不自动猜测 |

因此，一个项目要完整走通向导至少需要：先用你自己的工具在 `releases/<版本>/` 生成产物；设置里 GitHub 仓库（要上传时）、上传范围（默认全部）以及能自动找到或另行指定的 CHANGELOG。没有 Build / Package 命令或参数，也没有 LocalKeep；正式版还需要一个**已经存在**的远端 tag，且 Git 工作区干净。

## GitHub 与安全

- 认证复用本机 `gh auth login` 或环境变量。配置里只有仓库名，没有 token / cookie / 密码。
- 设置页的“检查 gh 登录状态”只读；结果也经过打码。
- 远端只做三种写操作：`gh release create --draft --verify-tag` 上传草稿、`gh api -X PATCH ... -F draft=false` 公开同一个草稿、应用数据目录内写 release notes。不会删除远端资产或 Release，不会修改 tag，不会 push。
- 日志、错误与通知正文在显示 / 持久化前都经过同一个脱敏器：常见 token / Bearer / 私钥块 / 凭据赋值 / URL 用户信息 / 查询参数 token 会被打码，环境里的 gh 与 WinIslands token 也会按值打码。
- 首次配置损坏时，原文件会以 `config.json.invalid-*` 形式保留在应用数据目录，再重建新配置并提示。

## 通知与 WinIslands

- Windows 通知：在发布运行到达最终状态（完成、失败、或有待处理项）时出现；使用系统通知区气泡（Windows 10/11 由系统通知界面呈现），失败不影响运行状态。设置里可开关、发送测试通知。
- WinIslands：**默认关闭**。打开后只向 `http://127.0.0.1:<端口>/v1/island/push` 发送 `POST`；默认端口 9840 可在设置中改。Payload 只有 `id`、`title`、`body`、`type`、`duration_seconds`、`priority`、`theme`，不含按钮、输入框、URL 或命令动作。
- WinIslands API Token 只从环境变量读取（默认 `RELEASEDECK_WINISLANDS_TOKEN`，变量名可在设置里改），不发到非回环地址，不写入配置与日志。可选“检查 WinIslands”只访问 `127.0.0.1:<端口>/v1/health`。
- WinIslands 没运行、端口不对或 HTTP 报错只会在设置页 / 日志提示，不改变发布成功或失败。
- 实测的接口字段来自 `WinIsland\WinIsland-main\docs\IslandAPI.md` 的 v1 推送说明。

## 已实现 / 未实现

**已实现**

- 自动发现、技术栈、版本证据 / 冲突、渠道、相对最新正式版、dirty、最近提交、本地 / 远端时间；
- 添加项目目录、添加 / 移除扫描根、忽略、移除、恢复；手动状态字段；
- 只读预检与密钥体检、发布设置（含文件选择器）、发布向导五步（检查现有产物，不运行构建命令、不删除本地文件）、脱敏日志、CHANGELOG 预览确认；
- GitHub 草稿上传 → 回读比对 → 正式发布 → 再次回读；不改动本地文件；
- Windows 通知、可选 WinIslands 推送；
- LiquidGlass 三档外观、关闭 / 回退、外观持久化；
- 自检套件、离线 UI 流水线测试、通知端到端测试、截图辅助工具。

**明确未实现**

- 不自动改版本号（包括主版本）；只显示 beta/rc 建议文字；
- 不自动 commit / push / 建 tag / 改版本文件 / 删远端 Release / 清远端资产；
- 不做网站部署、Microsoft Store / AMO 提交自动化，仅手动状态展示；
- 不结束任何进程，不强制删除文件，不读取密钥文件内容；
- 不是 CI、不做账号系统、不上传任何项目数据到 ReleaseDeck 自己的服务。

## 已知限制

- 真实桌面抓屏折射会把窗口排除出截图 / 录屏；需要截屏时请关闭玻璃开关或加 `--no-glass`。大面积整窗玻璃由 CPU 逐像素合成，动画 / 视频壁纸背景下可能占用 UI 线程；库默认静止 20fps，窗口最小化或关闭即停抓，禁用玻璃则完全不抓。本版没有针对 4K 大面积做额外降帧改造。
- LiquidGlass 需要 Win10 2004+ 的抓屏排除；远程桌面、锁屏、DRM / 独占全屏下可能抓不到，应用会自动回退不透明外观，但不会自动重试到恢复为止（可切换开关或重启应用再试）。
- 版本解析只支持 `x.y.z[betaN|rcN]` 风格；自定义版本号、四位 AssemblyVersion 或动态生成版本不会被当作版本来源。多平台项目若各平台版本不同，会按主要来源 / 冲突呈报，不会偷偷统一。
- 嵌套仓库只在近层（2 层）唯一时自动绑定；有多个嵌套 Git 仓库时不猜。某些非项目子目录可能因带 README 被列出，可在页面上忽略或移除。
- “最后本地产物”是文件修改时间，不等于上传时间；“最后远端发布”需要点“刷新远端”或在成功发布后自动刷新才更新。
- Windows 通知使用通知区气泡实现，不注册系统 Toast 协议激活器 / 快捷方式，因此没有点击通知跳转回 ReleaseDeck 的功能。
- WinIslands 健康检查只验证本机端口有 HTTP 响应；如果端口上是别的服务，仍可能显示可达。实际发布通知的 payload 仅做本机回环投递。
- 预检密钥 / 个人数据规则是启发式：证书文件（`.pfx`）、文档里的示例 token、真实配置都可能被标为阻断；阻断项在 MVP 中不能一键放行。发布目录中的 `settings.json` 即使只是模板也会被标为“疑似个人配置”。请人工确认后清理来源。
- CHANGELOG 写后工作区变脏时需要你手动提交才能继续正式版；ReleaseDeck 不替你提交或推送。暂停恢复状态只在当前应用会话内保留；如果在暂停或已上传草稿后关闭应用，需要人工处理已有草稿后再重发（已有草稿会故意阻断新的自动上传）。
- 暂停恢复状态不跨项目 / 筛选切换保存；请先处理当前暂停的步骤再切换项目或改变筛选。运行记录与日志仍会保留。
- ReleaseDeck 不做构建或打包，也不删除、移动或改名本地项目文件（经确认的 CHANGELOG 写入除外）。版本目录不存在或为空时，向导会在写入 CHANGELOG 和上传之前停下；请先用你习惯的工具生成产物。
- gh 子进程的标准输出按 UTF-8 读取；在实时日志中可能变成乱码，但退出码、落盘文件与后续判断不受影响。CHANGELOG 则强制有效 UTF-8，否则拒绝写入。
- “停止后续步骤”不会结束已在运行的 gh 进程；关闭窗口时会拒绝关闭直到该进程退出。这是“不杀进程”约束的直接代价，遇到挂死的第三方命令时需要你自行处理。
- 未做多语言；界面为简体中文。

真实 GitHub 远端写入没有在自动验收中执行：相关路径通过本地假 gh CLI 走完了同样的命令 / 回读 / 比对 / 二次确认流程；上线前请先在测试仓库试一次。验证详情见 [docs/QA-REPORT.md](docs/QA-REPORT.md)。

## 自检与诊断

```powershell
# 核心检查（121 项；使用隔离临时夹具，不触碰你的项目）
dotnet run --project tests\ReleaseDeck.Checks -c Release

# LiquidGlass 黄金哈希
dotnet run --project tools\GlassProbe -c Release

# 离线 UI 流水线：Beta、正式版、假 gh、远端多资产失败、CHANGELOG 后暂停、删除夹具临时物后恢复
powershell -NoProfile -ExecutionPolicy Bypass -File tools\run-ui-pipeline-qa.ps1

# 通知与 WinIslands 本机投递
powershell -NoProfile -ExecutionPolicy Bypass -File tools\run-notification-qa.ps1

# 仅看当前 Program 的项目与版本（只读）
dotnet run --project tests\ReleaseDeck.Checks -c Release -- scan <你的项目根>
```

诊断参数（普通使用不需要）：

| 参数 | 作用 |
| --- | --- |
| `--data-dir <目录>` | 改用另一处应用数据目录（不会写项目） |
| `--root <目录>` | 本次启动临时只扫描一个根目录 |
| `--no-glass` | 本次以不透明外观启动（不改配置），便于截图 / 排障 |
| `--snapshot <目录>` | 列出真实项目并渲染主界面、发布设置（含文件选择器）等对话框与各页面的 PNG，然后退出；自动使用不透明外观 |
| `--auto-exit <秒>` | 真实窗口（可含玻璃）运行指定秒数，写 `logs/live-probe.txt` 后自行退出 |
| `--notify-probe <文件>` | 发送一次本机通知（Windows 气泡 + 已启用的 WinIslands），写结果并退出 |
| `--ui-pipeline-test <结果文件>` | 仅测试用：真实 WPF 向导流程配本地假 gh，对话框由测试驱动自动确认；`tools\run-ui-pipeline-qa.ps1` 会创建隔离夹具调用它 |

`tools\FakeGh` 只模拟 ReleaseDeck 用到的少数 `gh` 命令，状态写在 `FAKE_GH_STATE` 指定的本地 JSON，绝不访问 GitHub。

## 官网与部署

官网是独立的静态站点：`website/index.html`、`styles.css`、`app.js` 与 `website/assets/`，无外部字体、脚本或 CDN 依赖。页面展示真实界面截图、五步发布流程、下载入口与 SHA-256 校验值。

- 主域名：<https://ReleaseHub.JudeKwong.com/>
- 跳转域名：<https://Release-Hub.JudeKwong.com/> → 301 到主域名，保留路径与查询参数
- 托管：Cloudflare Workers Static Assets + 自定义域名（`website-worker/wrangler.toml`）
- 部署：在 `website-worker\` 目录执行 `npx wrangler@4 deploy`；Worker 的 `ASSETS` 绑定读取 `../website`
- 两种域名由 Worker 处理：主域名读取静态资源，带连字符的域名一律 301 到主域名；HTTP 也会升级到 HTTPS
- 重新生成社交图 / 图标 / 截图 WebP：`python tools\site\generate_assets.py <snapshot-dir> website`（需要 Pillow；`<snapshot-dir>` 是 `ReleaseDeck --snapshot` 的输出目录）

## 许可与第三方

ReleaseDeck 自身代码采用 MIT，见 [LICENSE](LICENSE)。LiquidGlass WPF 库同为 MIT，并保留 Atrium Desktop 的来源声明；详见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) 与 `third_party\LiquidGlass\NOTICE.md`。
