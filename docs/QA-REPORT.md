# ReleaseDeck QA 报告

日期：2026-12-26（Asia/Shanghai）  
环境：Windows 11（NT 10.0.26100）、.NET SDK 8.0.425、WPF `net8.0-windows10.0.19041.0`、git 2.55.0、gh 2.97.0。本机 gh 已登录；真实 GitHub 写入**没有**在本次验收中执行。

## 结论

| 检查 | 结果 |
| --- | --- |
| 核心自检 | **121 通过 / 0 失败** |
| LiquidGlass 黄金哈希 | **匹配** `09268A4D…53B7FB` |
| 真实玻璃初始化探针 | `glassRequested=True`、`glassIsActive=True`、`glassFallback=False`、`glassHasFailed=False`、RenderTier 2 |
| 真实 Program 只读扫描 | 16 个项目；六个验收项目版本与渠道均识别 |
| 六项目 30,447 个文件元数据指纹 | 全量扫描前后哈希一致 |
| 主界面 / 对话框离屏快照 | 12 张 PNG 生成成功（含展开后的版本依据），无应用异常日志 |
| 离线 WPF 发布流程（5 场景） | **全部通过**：Beta、正式版、远端多资产失败、CHANGELOG 后暂停、删除夹具临时物后恢复 |
| 通知 / WinIslands 回环测试 | **通过**：Windows 通知已派发，WinIslands 收到合法请求，Token 未入配置或日志 |

## 1. 核心自检

命令：

```powershell
dotnet run --project tests\ReleaseDeck.Checks -c Release
```

最近一次结果：`PASS 121 · FAIL 0`。全部使用系统临时目录下的一次性夹具，测试结束后清理；不会触碰任何真实项目目录。

覆盖内容：

- 版本解析 / 规范化 / 排序 / tag 模板；Windows 命令行拆分与引号往返；相对 glob。
- 日志脱敏：`sk-` / GitHub token / Bearer / 凭据赋值 / 私钥块 / 环境 token 值；正常文本不被误改。
- 配置读写与损坏配置备份重建；运行记录五步骤持久化（不再含 Build / Package / Cleanup）、中文项目名生成 ASCII 安全运行编号。
- 项目发现与采用规则：嵌套 Git、顶层非 Git、README 落后但 CHANGELOG / 清单 / 发布目录一致、占位符 manifest、等权冲突不猜测、忽略 / 移除 / 外部登记；一次完整夹具扫描前后所有文件（含 `.git`）内容摘要完全一致。
- 动态变化：新增未跟踪文件变 dirty、三处版本改为 beta 后采用值改变、删除稳定版目录后“最新正式版”消失；复扫确实反映。
- CHANGELOG：草稿不写盘、只在 H1 后插入、保留历史与 CRLF、预览后外部修改则拒绝写入、已有版本段不重复写入、备份在应用数据目录；非 UTF-8 文件被拒绝改写并保持字节不变。
- 预检：README 版本不一致为 Warning、清单间主要来源冲突为 Error、安装包 / 压缩包只作信息提示（不再做 LocalKeep 冗余或缺失判定）、`.txt` 中模拟 `sk-` 命中只记录路径 + 行号 + 规则名、`APIKey.txt` 不打开、发布目录里的 `settings.json` / `.db` 只按文件名阻断；序列化后的报告不包含任何命中内容或密钥文件名里的内容。
- 资产计划与回读比对：缺规则 / 同名冲突 / 缺失 / 多余 / 大小不符；GitHubService 层硬拒绝 beta 上传。
- 旧内部清理库回归（当前向导不调用）：正式版未远端核对时禁止生成候选；Beta 只收本次运行产生的非保留文件；LocalKeep 永不入选；清理前再次核对哈希，预览后变更跳过；模拟占用异常映射为 `SkippedLocked` 且不调用真实删除；未选中 / 跳过文件仍在。
- 命令执行：成功 / 非零退出 / 不存在可执行文件；stdout 流式回调里的密码在回调前已打码；占位符展开、未知占位符与未闭合引号在执行前报错。
- 远端缓存投影：稳定版、正式版发布时间、草稿不算已发布。

## 2. 界面与 LiquidGlass

桌面自动化接口（CUA）对 ReleaseDeck 的访问审批等待超时，按规则没有反复请求。改用应用自身诊断通道完成验证：

```powershell
ReleaseDeck.exe --snapshot qa\shots --snapshot-project <示例项目> --data-dir qa\snap-data --root <scan-root>
```

- 生成 12 张 PNG：1260×810 主窗口的概览、展开后的版本依据 / 操作、预检、发布空态、设置三段、发布记录，以及最终确认、发布设置（全部产物 + 文件选择器）、CHANGELOG 预览。
- 这些对话框都真实构造并短暂 `Show()` 后关闭，说明 XAML 载入、绑定和布局没有运行时异常；`app.log` 为空。
- 用 Windows 自带 OCR（`tools\UiTextProbe`，系统 OCR 引擎，不新增依赖）检查了文字与边界：主列表 16 项、六个验收项目、展开后的版本依据、预检分组、设置页与各对话框按钮都在窗口内；最右文字 x≈1227（窗口宽 1260），未发现右侧截字。截图主色为中性深灰（`#0F1218`、`#111419` 一带），没有渐变卡片背景。简化后的概览默认只显示版本摘要、四项状态、主操作和两个折叠栏；预检不再列出“通过”条目。
- 输入框文字回归：修复单行 `TextBox` 模板重复计算内边距、导致文字视图只有 4–8 像素高的问题。最终快照的视觉树诊断记录显示：发布设置对话框 `RepoBox` 的 `TextBoxView` 为 637×18、设置页 `WinIslandPortBox` 为 68×20、搜索框为 247×18；OCR 能从渲染结果读到仓库 `JudeKwong/WinIslands`、端口 `9840` 和输入值文本。多行编辑器 / 日志框（`.textboxes.txt` 诊断）也保持完整高度。
- 发布设置界面只保留首屏两块：“上传到哪里”“上传哪些文件”；Build / Package、LocalKeep 和清理确认设置已完全移除，tag、目录、CHANGELOG、状态等高级项默认折叠。“全部产物（推荐）”是默认上传方式；选“自己选文件”会显示当前版本目录的可勾选文件列表。向导也改为五步并使用现成产物，不再运行任何构建或打包命令，也不删除本地文件。
- 主窗口 / 对话框快照使用不透明回退外观（`--snapshot` 自动禁用玻璃，因为 `RenderTargetBitmap` 看不到真实桌面背景）。真实玻璃另用活窗口探针验证：

```text
glassConfigEnabled=True
glassStyle=Natural
sessionGlassDisabled=False
glassRequested=True
glassFallback=False
glassIsActive=True
glassHasFailed=False
windowState=Normal
windowActual=1340x850
renderTier=2
```

- `tools\GlassProbe` 运行 `GlassSelfTest.Verify()` 命中预期哈希：
  `09268A4DD95E087A65E4130C68B001BE6A427908A4B26D1144015B6F6B53B7FB`。
- **未验证项**：受桌面自动化审批超时限制，没有把“玻璃开启时的桌面折射”直接作为截图肉眼检查。已确认窗口成功启用且无失败，像素合成哈希不变；实际折射观感依赖运行时的壁纸与后方窗口，请以真实桌面为准。

## 3. 真实 Program 只读验收

命令：

```powershell
dotnet run --project tests\ReleaseDeck.Checks -c Release -- scan <scan-root>
```

在包含多个真实项目的本机工作区中做只读验收，覆盖 .NET 桌面应用、浏览器扩展与 Node 项目等类型。为保护本机布局，公开仓库中不保留完整扫描列表与私有项目名称；当时共发现 16 个项目，版本、dirty 与文件变化均来自重新读取的真实结果。

只读指纹：对上述六个项目的全部文件（含 `.git`、依赖、构建产物，共 30,447 个）在扫描前后生成 `完整路径|字节数|最后写入时间` 的 SHA-256 摘要：

```text
BEFORE BD51A45ECED9C6AD8420DE18A6CD01E4C7933883DDAC189CDA9E3BF50C9A13D3
AFTER  BD51A45ECED9C6AD8420DE18A6CD01E4C7933883DDAC189CDA9E3BF50C9A13D3
```

计数与哈希一致。另外，核心夹具测试对包含 `.git/index` 在内的全部文件做了内容哈希前后比对，也一致。

## 4. 离线 WPF 发布流程 QA

脚本：`tools\run-ui-pipeline-qa.ps1`  
结果：**5 / 5 场景通过**；验收时临时运行目录为 `qa\ui-pipeline-20261226-202543`，摘要已归档到 [docs/qa/ui-pipeline-summary.json](qa/ui-pipeline-summary.json)（`qa\` 下的临时夹具与日志随后清理）。  
这次运行调用真实的 `ReleaseDeck.exe --ui-pipeline-test`（真实 WPF 编排、真实 Core 服务），只把模态对话框的确认结果交由测试驱动，并用 `tools\FakeGh` 模拟最小 gh API；**没有访问 GitHub，也没有 Build / Package 命令、子进程或本地清理**。夹具的版本目录在启动前就已放好全部现成产物。

| 场景 | 结果 | 关键断言 |
| --- | --- | --- |
| Beta | `Succeeded`，run `20261226-202546-BetaApp-1-0-0beta1` | 5 步（无清理步骤）；预检 / 检查现有产物 / 写 CHANGELOG 完成；GitHub Release 与远端核对被跳过；3 个预置产物原样保留；没有运行构建脚本 |
| 正式版 | `Succeeded`，run `20261226-202549-ReleaseApp-2-0-0` | 5 步全部完成；配置不写 `remoteAssets`，默认上传全部产物，核对 3 个全量资产 → 回读一致 → 第二次确认 → 正式发布 → 再次回读 `draft=false`、3 个资产一致；本地 3 个预置产物原样保留；已有当前版 CHANGELOG 不重复写入 |
| 远端多资产 | `Failed` | 假 gh 在草稿里注入 `unexpected-extra.bin`；对照“缺 / 多 / 大小不符”失败；Release 保持草稿；没有清理步骤；本地 MSI 保持原样；失败后清除了待发布状态 |
| CHANGELOG 后暂停 | `InProgress`，`awaitingCleanGit=True` | 写入 CHANGELOG 后工作区真实变脏；GitHub Release 步骤 Blocked；假远端 Release 数为 0；本地文件未改动；没有自动提交 |
| 删除夹具临时物后恢复 | `Succeeded`，run `20261226-202601-ResumeApp-2-1-0` | 因夹具预置的未跟踪 `stray-build.tmp` 暂停；测试驱动删除该夹具产物（模拟用户清理工作区）后调用恢复路径；同一个 run 完成草稿上传 / 正式发布 / 回读，未新建 run，未删除任何产物。正常应用流程不会自动执行这一步夹具清理 |

说明：本场景的“恢复”通过清理未跟踪测试产物证明 Git 变干净，未让测试自动执行 `git commit`（以保持“应用从不自动提交”）。真实流程中用户在外部提交 CHANGELOG 后会走同一个 `fresh.GitDirty == false` 判定。

## 5. 通知 / WinIslands QA

脚本：`tools\run-notification-qa.ps1`  
最近一次结果目录：`qa\notify-20261226-202606`（通过）；摘要归档在 [docs/qa/notification-summary.json](qa/notification-summary.json)。

- 启动本地回环 TCP 桩模拟 WinIslands `/v1/island/push`，应用以 `--notify-probe` 触发一次真实的 `NotificationCoordinator.NotifyAsync`。
- 结果：`windowsShown=True`、`islandAttempted=True`、`islandOk=True`。
- 桩收到的请求：`POST /v1/island/push HTTP/1.1`，`X-WinIslands-Token` 与启动时设置的测试环境变量一致（报告与界面中不展示 token 值）。
- Payload 仅含 `id/title/body/type/duration_seconds/priority/theme`，不含 `buttons/input/click`。
- 测试 token 未出现在 `config.json` 或应用日志中。
- 限制：没有用屏幕截图确认 Windows 通知气泡的视觉呈现；`NotifyIcon.ShowBalloonTip` 调用返回成功并由系统派发，系统通知开关 / 勿扰模式仍可能影响最终可见性。

## 6. 自身发布产物（按通用文件管理规则）

ReleaseDeck 自身也按同一份通用规则编译与整理：

```text
releases\0.1.0\
  ReleaseDeck-0.1.0-windows-x64-portable\
    ReleaseDeck-0.1.0-windows-x64-portable.exe   （Windows x64 自包含单文件，约 69.51 MB）      
    README.md / CHANGELOG.md / LICENSE / THIRD_PARTY_NOTICES.md
    docs\ARCHITECTURE.md / docs\QA-REPORT.md / docs\qa\...
    licenses\LiquidGlass\LICENSE-MIT.txt / NOTICE.md
    SHA256SUMS.txt
```

- 版本目录 `releases\0.1.0\` 下只有一个按“项目名-版本号-平台-类型”命名的便携文件夹；没有安装包、压缩包、其他平台产物或 `bin/obj`。
- 自包含单文件无需目标机安装 .NET 运行时；README、CHANGELOG、MIT 许可、第三方声明、LiquidGlass 许可与 NOTICE 全部随产物保留；`SHA256SUMS.txt` 列出便携文件夹中每个文件的 SHA-256。
- 打包后的发布版实际启动探针：退出码 0、扫描到 16 个项目、`glassRequested=True / glassIsActive=True / glassHasFailed=False / renderTier=2`、没有应用错误日志；结果见 [docs/qa/release-live-probe.txt](qa/release-live-probe.txt)。
- `tools\publish-release.ps1` 先在 `artifacts\release-staging\` 中发布、组装与校验，再只复制最终便携文件夹到 `releases\<版本>\`；暂存目录结束后清空。旧的 `dist\ReleaseDeck` 重复副本已删除。
- 源版本的 `Version` 仍是 `0.1.0`，没有自动改主版本号。2026-12-26 已正式发布到 [GitHub Releases](https://github.com/JudeKwong/ReleaseHub/releases/tag/v0.1.0)（公开仓库 `JudeKwong/ReleaseHub`，tag `v0.1.0`）：上传草稿后，逐项回读 3 个资产的名称、字节数与 GitHub 返回的 SHA-256 digest，一致后才公开；公开后再次回读 `draft=false`、tag 与资产一致。资产为单文件 EXE（72,888,257 字节）、完整便携包 ZIP（67,069,490 字节）与 `SHA256SUMS.txt`；直接下载 URL 均可到达。
- 官网 [ReleaseHub.JudeKwong.com](https://ReleaseHub.JudeKwong.com/) 已部署到 Cloudflare Workers Static Assets；`Release-Hub.JudeKwong.com` 通过同一个 Worker 的 301 跳转到主域名，保留路径与查询参数；两域名 HTTPS、静态资源、404 页面与自定义域名 DNS 均已在线回读。

## 7. 尚未执行 / 不宣称已验证

1. **人工鼠标键盘点选**：桌面自动化授权超时，未做。界面由真实窗口自渲染快照、Windows OCR、对话框真实构造与自动化向导驱动验证；交互控件的 hover / 焦点样式与首用手感没有被人工目视确认。
2. **真实桌面玻璃视觉**：见第 2 节，状态、失败回退逻辑、黄金哈希已验；桌面背景上的折射观感待你在真实桌面确认。
3. **真实 CHANGELOG 提交后的恢复**：同状态判定已由未跟踪产物清理场景覆盖，没有让自动化替用户执行 git commit。
4. **真实商店 / AMO 状态**：按设计仅手动字段，ReleaseDeck 不抓取、不提交。

## 复现

```powershell
dotnet build ReleaseDeck.sln -c Release
dotnet run --project tests\ReleaseDeck.Checks -c Release
dotnet run --project tools\GlassProbe -c Release
powershell -NoProfile -ExecutionPolicy Bypass -File tools\run-ui-pipeline-qa.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tools\run-notification-qa.ps1
```

`qa\` 为临时测试输出，已加入 `.gitignore`，验收后已清理；保留的摘要见 `docs\qa\`。真实扫描明细不随公开仓库保留；发布版活窗口探针见 [docs/qa/release-live-probe.txt](qa/release-live-probe.txt)。应用正常运行只写数据目录（默认 `%APPDATA%\ReleaseDeck`）。
