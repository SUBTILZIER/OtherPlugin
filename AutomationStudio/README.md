# AutomationStudio

## 1.2.0 · 屏幕找图与调试

1. 首页选「新建流程 · 屏幕找图」。在右侧单击预览区或「屏幕框选」，拖出目标矩形，松开后自动收录目标。要缩小搜索范围，另点「框选范围」。
2. 点「截屏并测试识别」只运行当前找图节点。查看命中中心、相似度、耗时和位置示意图；命中后可短暂标出位置。勾选「连续」会重复测试，最长 60 秒，再按一次停止。指定本地源图时坐标相对图片。
3. 点「添加命中后点击」，自动连接判断分支与单次点击。只有成功分支会执行，位置来自第一个命中的中心。已有执行输出不会被替换。此按钮仅编辑图表；F5 会真实执行图中的动作。
4. 按 Ctrl+S 保存。跨电脑使用「文件 → 打包当前脚本」，项目包包含脚本、引用到的函数和静态图片。导入会生成新 ID，脚本默认停用。外部程序和动态生成的路径需要自行配置；「检查资源引用」可定位缺失文件。

**冻结拾取**：左键工具栏「拾取」复制坐标或颜色，右键选多点、矩形或窗口进程。随鼠标显示放大镜、RGB、HEX、HSV。方向键移动 1 像素，Shift 加速，滚轮缩放，Enter 确认；多点模式用退格撤回。按住空格查看实时画面，松开重新冻结。右键或 Esc 退出；复制面板中取消会返回同一帧。仅显式框选的图片写入图库，完整屏幕帧不落盘。

**识别**：自动模式对低纹理和带透明蒙版的图片使用颜色误差；结构模式适用于有纹理的目标。纯色色块在多处相同时很难区分，尽量连同图标、文字一起框选。可选多尺度（常用 75%～200% 比例）和 1～20 个结果。全屏多尺度耗时较高，优先限制范围。支持负原点的虚拟桌面。等待图片和等待消失使用同一个识别服务。

**变量与运行**：左栏「变量」点 + 创建设置节点，拖放变量创建读取节点，Ctrl 拖放创建设置节点。同名变量按作用域区分，局部变量只在一次图调用可见，脚本变量供本轮调用链共享；并行分支使用各自快照。类型包括文本、布尔、整数、浮点、坐标、颜色、矩形、图片路径、窗口进程、JSON 数组和日期时间。菜单「打开运行器」或启动参数 --runner 只列出正式库里启用的脚本，启动时不自动执行。

**草稿与版本**：新建、编译、试跑、切换和关闭编辑页不再自动替代正式保存。修改后空闲约 1.6 秒写入恢复草稿。退出时「不保存」放弃草稿；异常退出后可选择恢复。恢复只载入编辑器，保存全部前暂停脚本热键。文件菜单内「保存历史」保留最多 12 个先前保存的版本。升级前请备份整个资产目录；含新增节点的图不应由旧版覆盖保存。

## 画布工作台

第一次使用可以在首页点击「创建示例 · 条件判断」，按 F5 试跑。示例只使用延迟、条件与日志。双击分支节点中间的 True / False 切换条件，再试跑一次，比较两次「运行记录」。试跑用户脚本会执行真实的鼠标、键盘等动作，并非沙箱演示。

- 标题栏切换脚本，标签可拖出独立窗口。侧栏按宽度和图表数量自动收放，F11 进入或退出专注模式。「文件 → 恢复默认布局」只重置工作区，不影响脚本。
- 底部切换资产、问题、运行记录、日志。再次点击收起，也可以让资产与日志并排。资产支持图标和列表两种视图。
- 节点摘要双击可编辑延迟、循环次数、相似度、单行日志，或切换未接线的分支条件。Enter 确认，Esc 放弃快捷输入。编辑器中的显示名称和编号不作为问题定位的主键。
- 「找图」提供本地缩略图和单节点测试。指定源图片时读取两张文件；实时截屏模式点击「截屏并测试识别」后会读取一次屏幕。连接了上游输入时需要试跑脚本。
- 「保存全部」保存当前资产库，不要求先编译。编译只在确实需要修复调用签名等结构时重载相应的图，修复可撤销。同一资产内的图表各自保留撤销和重做记录，关闭编辑页后释放。
- 「试跑一次」不使用循环配置；旁边下拉菜单可按已保存配置运行，使用和全局热键相同的运行管理器。Esc 只停止手动试跑。按配置启动的任务请用对应终止热键或顶部「停止全部」。
- 「运行记录」保留本次进程最近 500 个执行步骤，包含分支、结果摘要和耗时。点击行定位节点。手动调试时悬停可查看输入、输出与变量摘要；节点下方色条显示本轮相对累计耗时。断点只作用于手动调试。

## Release Stability Rules

- Release target is Windows x64, .NET 8 self-contained multi-file, not trimmed and not single-file.
- Bundled Python is the only Python used by a Release package. New Python request JSON files go to `%LocalAppData%\AutomationStudioWpf\Temp\PythonRequests`; the install directory is read-only.
- Internal Python starts suspended, is assigned to the Job Object, and is resumed only after ownership succeeds. Cancellation, timeout, failure, and shutdown kill the process tree and use bounded output draining.
- The `启动程序` node starts a user-owned external process. AutomationStudio does not close that process during normal exit or upgrade.
- Assets/settings use `%AppData%\AutomationStudioWpf` when writable, otherwise one process-wide `%LocalAppData%\AutomationStudioWpf\Data` fallback. Logs, crash reports, screenshots, and Python requests use LocalAppData.
- The installer sends `--shutdown-for-update`, checks exit code `0`, waits for the single-instance mutex and private Python processes to disappear, and aborts on timeout or user cancellation.
- Unsigned local packages must use `-UNSIGNED` in the installer filename and contain `signed=false` in `build-manifest.json`.
- `Packaging\verify-release.ps1` is a Git-tracked release gate. Host verification runs by default; a clean Windows 10/11 x64 VM is still required for Defender and offline-install validation.

Windows 10/11 x64 的可视化桌面自动化编辑器。使用节点、执行线和数据线编排脚本；支持脚本资产、函数库、多窗口编辑、全局热键、并行分支和 OpenCV 找图。

长期架构、踩坑和发布规则只维护在 [Agent/TECHNICAL.md](Agent/TECHNICAL.md)。开发前先读其“大纲 / 索引”，命中相关主题后再细读对应章节。

## 主要功能

- 节点式脚本：鼠标、键盘、组合键、窗口、进程、延迟、循环、条件、截图、找图、字符串/布尔运算。
- 脚本与函数库：脚本含主事件图、辅助事件图和私有函数；主图可调用辅助图自定义事件，函数库可公开函数供脚本调用。
- 多编辑窗口：主窗口标签页与独立窗口并存，每个 session 自持编辑 surface、图状态、Undo 和 dirty 状态。
- 多线程节点：并行执行动态分支；全部成功后执行“全部完成”。业务值 `False` 不等于执行失败。
- ToDo 跳转：在同一图内按“节点名 + 节点编号”定位执行目标。
- 全局热键：启用的脚本可配置启动/终止热键、按下次数和触发窗口；热键启动脚本只能由对应终止热键或顶部停止按钮停止。
- 脚本循环：按次数、运行到终止、按时长运行；支持禁止重复运行。
- 内容浏览器：文件夹、模糊搜索、多选、框选、复制粘贴、拖拽移动、重命名、`Ctrl+B` 定位。
- 执行日志：INFO/WARN/ERROR 过滤、结构化节点执行块、复制、LocalAppData 文件保留与容量清理。
- 暗色/亮色主题：应用级主题和强调色，主窗口、编辑器、弹窗、菜单、托盘同步更新。
- 鼠标拾取：全屏坐标和像素颜色拾取。
- 最终代码：显示当前图的只读伪代码执行逻辑。
- 执行前预检：即使图已编译，运行前仍阻止未知节点、重复 ID、坏连接和缺失函数/事件进入执行器。
- 旧宏数据兼容：旧宏资产/节点会被忽略；项目不再提供宏库功能。

## 常用操作

| 操作 | 功能 |
|---|---|
| 右键画布 / Space / 画布聚焦时 Tab | 搜索并添加节点 |
| Ctrl+D / C / D | 原位复制 / 用注释框包围所选 / 切换单出口动作的启用状态 |
| Shift+Delete | 删除连续动作并接续原执行线；保留有外部数据使用者的节点 |
| Ctrl+Shift+G | 折叠单入口连续动作链为函数，跨边界支持文本、布尔和坐标 |
| 单个未连执行线的动作拖到执行线 | 高亮后松开插入，按 Alt 只移动 |
| F9 / F10 / F6 | 切换断点 / 从第一步开始调试或单步 / 在下一节点暂停或继续 |
| Ctrl+F5 / F5 | 从主事件图所选节点运行（检查数据依赖） / 试跑或继续 |
| 从引脚拖到空白处 | 优先显示兼容节点，选择后尝试自动连线 |
| 双击连线 / 右键执行线 | 插入路由点 / 插入单进单出节点 |
| Alt + 单击连线 | 移除最近的逻辑连接 |
| 右键拖动 / 滚轮 | 平移 / 以鼠标为中心缩放 |
| Ctrl + 点击 / Shift + 点击 | 切换选择 / 追加选择 |
| 框选 / Alt + 拖动节点 | 多选 / 暂停网格吸附 |
| Ctrl+A / Ctrl+C / Ctrl+V | 全选节点 / 按焦点复制粘贴 |
| Delete | 删除选中节点、连线或资产，取决于焦点 |
| Ctrl+S / F7 / F5 | 保存全部 / 编译当前资产 / 试跑一次 |
| Ctrl+Z / Ctrl+Y | 撤销 / 重做 |
| Ctrl+L | 自动整理选中的多个节点，否则整理全图 |
| Q / Alt+Shift+S | 水平对齐 / 垂直对齐 |
| F / 0 / Ctrl+0 | 图表全览 / 恢复 100% / 重置到原点 |
| F11 | 切换专注画布 |
| Ctrl+Shift+F | 按名称、编号或内容查找当前图节点，Enter 切换下一项 |
| Ctrl+F / Ctrl+B | 搜索资产 / 定位真实目录 |
| Ctrl+1～4 | 属性 / 图表 / 资产 / 日志 |
| Alt+1～3 | 切换左栏 / 属性 / 日志 |
| Esc | 停止手动试跑、取消当前操作或退出专注 |

在「设置 → 快捷键」中修改绑定，Backspace 清空，Esc 取消捕获。主题支持即时预览，点击「应用并关闭」保存，直接关闭还原原设置。

## 最终用户环境

- Windows 10 1809+ / Windows 11，x64。
- 正式安装包为 .NET 8 自包含多文件发布。
- 安装包内置隔离 Python 3.14.6、OpenCV、NumPy、Pillow。
- 用户无需安装 .NET、Python、pip，也无需联网下载找图依赖。
- 私有 Python 损坏时，找图功能会提示修复/重装；不会回退系统 Python。

## 数据目录

安装目录视为只读，不保存日志、缓存或用户资产。

| 数据 | 位置 |
|---|---|
| 资产库、应用设置 | `%AppData%\AutomationStudioWpf`；不可写时 `%LocalAppData%\AutomationStudioWpf\Data` |
| 正式库 / 恢复草稿 | 资产目录内 graph-library.json / graph-library.draft.json |
| 图片、历史、保留的草稿副本 | 资产目录内 Images / History / Recovery |
| 日志 | `%LocalAppData%\AutomationStudioWpf\Logs` |
| 崩溃报告 | `%LocalAppData%\AutomationStudioWpf\CrashReports` |
| 自动截图缓存 | `%LocalAppData%\AutomationStudioWpf\Temp\Screenshots` |
| 私有 Python | 安装目录 `Runtime\Python`（只读） |

LocalAppData 不可写时，运行时诊断目录才回退到 `%TEMP%\AutomationStudioWpf`；安装目录永远不作为写入目录。卸载默认保留用户资产和设置。

## 开发

要求：

- .NET 8 SDK。
- Windows x64。
- 生成安装器时需要 Inno Setup 6；可执行
  `winget install --id JRSoftware.InnoSetup --exact --scope user` 安装当前用户版本。
- 正式公开发布需要代码签名证书。

```powershell
dotnet build .\AutomationStudioWpf.csproj
dotnet test .\Tests\AutomationStudio.CoreTests\AutomationStudio.CoreTests.csproj
dotnet run --project .\AutomationStudioWpf.csproj
```

`Tests/CodexSmoke` 仅本地使用，已被 Git 忽略，不得提交。

## 发布

正式发布：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass `
  -File .\Packaging\build-release.ps1 `
  -Version 1.2.0 `
  -CertificateThumbprint <CERT_THUMBPRINT>
```

本地 unsigned staging/安装器测试必须显式声明：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass `
  -File .\Packaging\build-release.ps1 `
  -Version 1.2.0 `
  -AllowUnsigned
```

- 工作树默认必须干净；本地临时验证可显式加 `-AllowDirty`。
- `build-release.ps1` 默认执行本机安装门禁；只有显式 `-SkipVerification` 才跳过。跳过后的 manifest 标记 `hostStatus=skipped`，产物不可视为正式可发布包。
- `-SkipInstaller` 只能与 `-SkipVerification` 同用，仅供临时检查 staging。
- 首次构建会按 `Packaging/vendor-manifest.json` 下载并校验固定 SHA256；缓存后可离线重复构建。
- 简体中文 Inno 语言文件已固定版本、SHA256 和许可证并随仓库维护；构建不依赖 Inno 可选语言目录。
- 输出位于 `Packaging/artifacts/release/<version>/`，该目录不提交 Git。
- `stage/` 是自包含多文件目录，`Runtime/Python` 是私有运行时，`symbols/` 单独保存 PDB。
- 正式构建不得使用 `-AllowUnsigned`；安装器和应用 EXE 必须签名。

本机门禁会生成 `verification/release-verification.json` 和 `.md`，真实验证私有 Python/import、正式 `find_image.py`、Python 取消清理、安装目录零写入、5 次单实例启动、安全退出、卸载和用户数据保留。存在已通过门禁的旧版本时，自动选择最高旧版本执行升级测试；没有时明确记录 `NotRun`。

干净 VM 最终门禁：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass `
  -File .\Packaging\verify-release.ps1 `
  -ReleaseRoot .\Packaging\artifacts\release\<version> `
  -Mode Vm `
  -ConfirmDisposableVm `
  -RequireOffline `
  -RequireStandardUser `
  -RequireDefender
```

VM 必须是 Windows 10/11 x64 干净快照、标准用户、断网、无系统 Python、无预装 .NET Runtime。VM 报告未通过不得发布。

安装器：

- 当前用户安装到 `%LocalAppData%\Programs\AutomationStudio`，无需管理员权限。
- 安装向导使用内置简体中文语言文件。
- 同一 AppId 原位升级。
- 升级会通过 `--shutdown-for-update` 请求现有实例安全退出。
- 用户取消未保存资产确认或 60 秒内未退出时，安装中止，不覆盖运行文件。
- 不提供联网自动更新。

## 项目结构

```text
AutomationStudio/
├─ Adapters/          Win32、Python、截图等系统能力
├─ Agent/             唯一长期技术文档
├─ Controls/          每 session 的 EditorSurfaceControl
├─ Graph/             节点、pin、connection、文件模型
├─ Interaction/       编辑器与窗口交互 controller
├─ Logging/           UI/文件日志
├─ Nodes/             节点定义与 executor
├─ Packaging/         私有 Python、publish、Inno、供应链清单
├─ Python/            find_image.py
├─ Runtime/           图执行器与临时运行上下文
├─ Services/          编译、保存、环境、单实例、路径、崩溃保护
├─ Tests/             Git 跟踪的 CoreTests；CodexSmoke 保持本地-only
└─ Themes/            共享主题资源
```

## 必要验证

```powershell
dotnet build .\AutomationStudioWpf.csproj -o .\bin\CodexBuildCheck
dotnet build .\AutomationStudioWpf.csproj
dotnet test .\Tests\AutomationStudio.CoreTests\AutomationStudio.CoreTests.csproj
git diff --check -- .
# 在已生成的 stage 私有 Python 下运行；只用合成位图，不读取桌面。
& "$stage\Runtime\Python\python.exe" -I -B .\Tests\Vision\test_matching.py
codegraph.cmd sync
```

发布前还需在干净 Windows 10/11 x64 VM 验证：离线标准用户安装、中文用户名、只读安装目录、单实例、找图、热键、升级、卸载、残留进程、Defender、版本、SHA256 和签名状态。
