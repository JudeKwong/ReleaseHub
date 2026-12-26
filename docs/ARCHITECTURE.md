# ReleaseDeck 架构与安全边界

## 分层

```text
src/ReleaseDeck.Core/         net8.0，无 UI / 无第三方依赖
  ProjectScanner.cs           发现项目、绑定嵌套 Git、只读 Git 探测、远端摘要投影
  ProjectInspector.cs         技术栈、版本证据、CHANGELOG / README / 清单解析、采用规则
  Preflight.cs                只读预检、releases 规则、发布目录敏感文件、密钥扫描
  Commands.cs                 命令模板解析、Windows 参数拆分、日志脱敏、子进程执行
  ChangelogService.cs         草稿、插入位置、确认后原子写入、变更检测、备份
  GitHubService.cs            gh 认证 / API 读取、草稿上传、正式发布、资产计划与比对
  CleanupService.cs           旧内部清理库（当前界面 / 向导不再调用）
  Runs.cs                     run.json、日志、步骤状态
  Configuration.cs            配置 / 缓存 / 原子写入
  FileSystem.cs               路径边界、相对 glob、无联接点跟随的遍历、快照

src/ReleaseDeck.App/          net8.0-windows10.0.19041.0，WPF
  MainWindow*.cs              看板 / 预检 / 设置 / 发布流程 / 自动化诊断
  *Dialog.xaml                确认、发布设置（含文件选择器）、CHANGELOG 预览
  Notifications.cs            Windows 通知、WinIslands 本机 HTTP、通知协调
  GlassRecipes.cs             三档 LiquidGlass 参数

third_party/LiquidGlass/      从 liquid-glass Skill 复制的 MIT WPF 库（仅改 TFM）
tests/ReleaseDeck.Checks/     控制台自检，使用临时夹具
tools/                        图标、黄金哈希、假 gh、UI / 通知离线 QA、快照文字探针
```

核心层不引用 WPF，所以版本、预检与写入安全可以在没有窗口时用临时夹具验证。UI 的向导编排在 `MainWindow.Publish.cs`；界面只展示 `RunRecord` 的状态与脱敏日志。

## 只读保证

- 扫描、概览、预检只调用文件枚举 / 读取与只读 git：
  `git --no-optional-locks -C <repo> -c core.fsmonitor=false -c core.untrackedCache=false ...`，环境变量 `GIT_OPTIONAL_LOCKS=0`、`GIT_TERMINAL_PROMPT=0`。
  这避免常规 `git status` 的索引刷新写回项目。
- 不跟随目录符号链接 / 联接点；遍历跳过 `.git`、`node_modules`、`bin`、`obj` 等，避免越界和大目录。
- 快照仅写 `%APPDATA%\ReleaseDeck`（或显式 `--data-dir`）内的配置、缓存、运行记录、日志。
- ReleaseDeck 不运行构建或打包命令，也没有本地清理步骤。项目内写入只剩向导中明确确认后的 CHANGELOG 插入；其余写入是远端草稿 / 正式发布。不会碰版本文件与现成产物。

## 版本判定

`ReleaseVersion` 是数值核心 + 可选阶段：beta < rc < stable 对同一核心排序；beta/rc 的阶段号按数值比较。`ProjectInspector` 收集带类型和出处的 `VersionEvidence`：

- .NET 产品清单优先用 `InformationalVersion`，其次 `Version`，再次 `VersionPrefix`；只统计可执行项目与适用的 Directory.Build.props，避免 vendored 库干扰；macOS 等旁支项目不参与 Windows 主版本。若没有可执行项目则退回非测试工程。
- package.json 只在项目根读取；扩展 manifest 是带 `manifest_version` 的 `manifest.json`；Android 支持 AndroidManifest 与 Gradle `versionName`；README 只识别明确标签；CHANGELOG 只取第一处带版本标题；`releases/` 只有最高版本目录作为候选。
- 采用分组按“不同证据类别数 + 权重”计算。两个以上强类别（清单 / 日志 / 发布目录）一致才高置信；单一清单中置信；仅文档 / 目录低置信；并列冲突不采用。
- `AgreesWithAdopted` 决定 UI 的“已采用 / 未采用”。旧 README、低优先级 VersionPrefix 等冲突写入 `Notes`，预检将文档冲突降为 Warning，清单之间的主要冲突仍是 Error。

已知语义：一个工作区有多个独立可执行产品且版本不同，可能显示为“版本待确认”等人工处置；这是有意的保守行为。

## 预检与密钥

- 文件名 / 目录名命中（`.secrets`、`keystore`、`*.pfx`、`*APIKey*.txt` 等）时直接记录路径与规则后 `continue`，从不打开文件。
- 其他大小 ≤ 2 MB、扩展名在白名单内的文本才逐行做正则在内存中匹配。命中仅输出路径、行号、规则名和固定文案；不保留匹配字符串，不生成含原行文本的异常。
- 发布目录的疑似个人数据只按文件名 / 路径 / 扩展名判断。
- 预检报告、日志、通知中没有密钥内容。日志脱敏在 CommandRunner 回调前、AppendLog 落盘前、通知发送前重复应用。

## 向导与确认

`RunRecord` 默认有 5 个步骤与运行结果枚举：预检、检查现有产物、更新日志、GitHub Release、核对远端资产；每次状态变化都 `RunStore.Save` 原子写入 `run.json`。日志只通过 `RunLogWriter` 追加已脱敏行。

确认点：

1. 开始后预检（只读），阻断则停止；
2. 检查现有产物（只读）：版本目录存在且非空；不运行任何构建 / 打包命令；
3. CHANGELOG 可编辑预览 + 写入确认（旧文件会先备份到运行目录）；
4. 正式版上传前最终确认单（仓库 / tag / 资产）→ 上传草稿并回读；
5. 草稿资产完全一致后再次确认正式发布 → 回读 Release 与资产；

如果写 CHANGELOG 让工作区 dirty：在正式版远端步骤之前暂停，保存步骤状态，等用户手动提交 / 还原后点“检查 Git 并继续发布”。ReleaseDeck 自身永远不执行 commit / push / tag 创建。

### 不结束进程

代码中没有 `Process.Kill` / `kill` 调用。`CommandRunner` 与只读子进程一样使用异步退出等待；停止按钮只设置逻辑标志，当前子进程自行退出后不再启动下一步。关闭窗口时如果 `_runBusy`，`Closing` 被取消；测试自动化才可绕过。子进程的 stdout / stderr 持续读取以防管道阻塞。

## GitHub 状态机

```text
开始 → tag 必须存在 / 无已有 Release（含草稿）
     → 再次预检 + Git 必须干净 + 资产规划（缺失规则 / 同名冲突即失败）
     → 最终确认单 → release create --draft --verify-tag → 回读 release
     → 草稿资产对比：缺失 / 多余 / 大小不符 → 任一非空则失败（保持草稿）
     → 第二次确认（会话内可暂停）→ gh api PATCH -F draft=false
     → 回读 release：draft=false 且资产仍完全一致 → 成功
```

- `ReleaseAssetPlanner` 从 `RemoteAssets` 的 rel globs 解析出本地路径、远端 basename 与字节大小；`RemoteAssets` 为空时等价于 `**`（上传版本目录全部产物，发布设置里的默认推荐）；重复 basename 或未匹配到文件的显式规则直接失败。
- `GitHubService` 仅依赖本机 `gh`；仓库名经 `owner/name` 校验；不读取或保存 token。
- 比对先以本地 `PlannedAsset` 对照远端 API 返回的 `assets[].name/size`，不使用上传命令的输出作为成功依据。
- 失败或取消时不删除远端草稿；后续重新尝试会被“已有草稿”阻断，需人工处理。

## 本地文件安全

- 当前界面没有本地清理步骤，也没有 `LocalKeep` / 清理确认设置；向导不调用 `CleanupService`、`CleanupDialog` 或回收站。
- 唯一的本地项目写操作是经 CHANGELOG 预览确认后的插入（写入前检测外部改动并备份原文件）；失败、取消或非 UTF-8 时不写。
- `CleanupService`、`CleanupDialog` 等旧内部类仍留在源码中用于历史回归，不暴露给当前界面，也不会被向导调用。
- 发布完成后，`releases/<版本>/` 中所有文件保持原样，由用户自行决定保留哪些本地产物。

## 玻璃与窗口

- 整窗使用一个 `LiquidGlassLayer`；`CornerRadius=20`（最大化时为 0），`Material.Shadow=0`，内容在可读性底膜之上。
- Loaded 后先设 `IsActive=false`，`DesktopBackdropCapture.ExcludeFromCapture(hwnd, true)` 成功后才 `IsActive=true`；关闭 / 关闭玻璃 / 检测到 `HasFailed` 时停抓并恢复抓屏排除，启用不透明回退。
- 三档仅通过 `GlassMaterial` 参数表实现；不改 `GlassCompositor` / `GlassSpec` / 自检哈希。
- 透明窗口禁止第二层抓屏玻璃；滚动条、按钮、弹层都是 WPF 绘制，不抓屏。

## 自动化诊断边界

`UiAutomation.Enabled` 只在显式 `--ui-pipeline-test` 参数下由 App 设置，使确认对话框直接返回、CHANGELOG 返回默认确认结果，以便无桌面权限环境跑真实 WPF 编排。它不参与正常启动，也不会出现在设置里。有一个仅在自动化模式生效的夹具清理开关 `--ui-clean-test-untracked`：只允许删除夹具内名为 `stray-build.tmp` 的测试产物，用于走通“暂停 → 用户清理工作区 → 恢复”的路径；正常流程永远不会自动删除这个路径。`--snapshot` 仅显示并访问主窗口 / 对话框的只读 / 示例数据，不调用向导；`--notify-probe` 仅发送一次明确标注的测试通知。正常用户路径全部需要手动确认。
