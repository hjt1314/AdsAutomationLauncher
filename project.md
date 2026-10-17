# Ads Automation 启动器

## 项目基础信息
- 项目目录：`D:\AdsAutomationLauncher`。
- 项目用途：根据当前需求和界面截图，用于管理 Ads Automation 本地程序的启动、停止、更新与打包；具体实现待核对。
- 技术栈：根目录包含 C# 源文件及 `AdsAutomationLauncher.csproj`，目标框架待核对。

## 结构概览
- `MainForm.cs`：主窗体，具体职责待核对。
- `ServiceEditForm.cs`：服务编辑窗体，具体职责待核对。
- `Program.cs`：程序入口。
- `Models/`、`Services/`：模型和服务目录。
- `bin/`、`obj/`、`publish/`：现有目录，归属与用途待核对，不执行清理。

## 当前状态
- 2026-09-09 首次读取时根目录没有 project.md，按用户规则初始化本文件。
- 当前需求：增加发布按钮，配置本地打包工作目录和远程发布目录，通过 SFTP 上传，并评估 SSH 自动停止与重启远程程序。
- 当前阶段：分析与方案确认；尚未修改业务代码，尚未执行远程发布。
- Git 仓库状态、既有改动、远程操作系统及进程管理方式待核对。

## 历史变更记录（仅追加）
### 2026-09-09 初始化项目文档
- 修改文件：`project.md`（新增）。
- 修改原因：项目根目录缺少项目上下文文档。
- 内容摘要：记录可见目录结构、本次需求和待核对事项，不推断未验证的代码行为。
- 影响范围：仅项目文档，不影响程序运行。
- 可追溯基线：创建前不存在 project.md；已有业务文件未改动。

### 2026-09-09 代码核对与发布需求分析
- 修改文件：仅追加 `project.md`；业务代码未修改。
- 核对结果：目标框架为 `net10.0-windows`，使用 WinForms，项目文件没有第三方包引用。
- 现有功能：`MainForm.cs` 提供服务行内启动、停止、更新文件与本地源码打包；`ServiceEditForm.cs` 编辑服务工作目录、启动命令、本地源码目录、项目路径和跳过规则。
- 打包实现：`LocalBuildManager.BuildPackage` 执行 dotnet publish 后调用 `UpdateManager.CreatePackage`；后者也可对已有发布目录压缩，默认跳过 appsettings、日志等文件。
- 启停边界：`ProcessManager` 通过本机可见 cmd 窗口标题标记与进程 PID 检测、启动、停止程序，不能直接作为远程 SSH 启停实现。
- 配置现状：`ConfigStore` 使用 services.json 序列化服务配置，支持导入导出；增加发布字段时需同步服务编辑复制链路。
- Git 核对：当前目录及父目录不属于 Git 仓库，git status 与 git rev-parse 均返回 not a git repository。因此无法核对提交历史、生成 Git Diff，或在当前目录执行 Issue、分支、PR 流程。
- 昨日变更补记：`MainForm.cs` 和 `ServiceEditForm.cs` 的最后修改时间分别为 2026-09-08 19:35:33 与 19:33:43。由于没有 Git 基线，无法可靠还原昨日实际差异；以上仅记录当前实现与文件时间，不将推断写成历史事实。
- 拟定方向：在服务行内增加发布按钮，配置打包来源、SFTP 连接和远程目录；上传临时包并校验后，通过 SSH 停止目标、保留旧文件备份、更新、启动并验证结果，复用跳过规则。
- 待确认：远程操作系统、进程管理方式、SSH 命令权限，以及打包已有发布目录还是先执行源码 publish。
- 验证结果：已只读核对相关源文件与 Git 状态，未运行构建、未连接远程服务器、未执行发布。项目文档以 UTF-8 追加并检查异常字符。
- 当前状态：发布功能实施方案待用户确认；现有业务代码保持读取时状态。

### 2026-09-09 远程环境与启动命令澄清
- 修改文件：仅追加 `project.md`；业务代码未修改。
- 用户已明确：远程服务器使用 Windows；此前所说的 dotnet publish 是指更新后启动程序，实际应执行配置的 dotnet xxx.dll 启动命令。
- 已明确需求：打包并通过 SFTP 上传、停止指定 .NET 程序、备份并解压更新、启动更新后的程序。
- 顺序讨论：用户提出先停止再本地打包上传；已建议先打包上传至临时目录并校验，待替换前再停止，以缩短停机时间。用户尚未明确确认最终顺序。
- 实施状态：先前已列出主窗体、服务编辑窗体、服务配置模型、拟新增远程发布管理器、项目依赖声明与项目文档的修改范围；仍待范围与顺序确认。
- 影响与验证：仅保存需求澄清，不影响运行行为；未构建，未连接远程服务器，未执行启停、上传或发布。

### 2026-09-09 补充前端静态文件发布需求
- 修改文件：仅追加 `project.md`；业务代码未修改。
- 用户新增需求：支持前端文件直接打包并上传到服务器指定目录。
- 方案范围：新增 .NET 后端与前端静态文件两种发布类型；前端选择已有构建输出目录（例如 dist），直接打包，不新增 npm 构建要求。
- 前端拟定流程：打包、SFTP 上传临时目录、校验与预解压、备份目标文件、更新指定目录；不执行 .NET 程序停止或启动。
- 代码核对：现有 `UpdateManager.DefaultSkipPatterns` 会跳过所有 *.txt。前端发布需使用适用的过滤规则，避免遗漏 robots.txt 等站点文件，同时保留用户配置的跳过规则。
- 更新后的拟修改范围：`MainForm.cs`、`ServiceEditForm.cs`、`Models/ServiceConfig.cs`、`Services/UpdateManager.cs`、拟新增 `Services/RemotePublishManager.cs`、`AdsAutomationLauncher.csproj` 和 `project.md`。
- 配置方向：发布类型、本地打包目录、SFTP/SSH 连接、远程目标目录；.NET 模式额外配置目标 DLL 与启动参数。远程自动解压和启停依赖 SSH 命令权限。
- 当前状态：前后端统一发布方案待确认；未修改业务代码、依赖或运行配置，未执行构建或远程操作。

### 2026-09-09 确认实施前后端远程发布
- 用户已明确回复“确认”，授权按上文列出的七项文件范围实施前后端发布按钮、目录配置、SSH/SFTP 依赖、备份更新与后端启动。
- 采用顺序：本地打包，上传并校验后再停止后端目标程序，备份更新后执行 dotnet xxx.dll；前端无需启停 .NET 进程。
- 已在 backups 目录创建带时间戳的修改前 ZIP，包含本次待修改的既有代码和项目文档；现有 bin、obj、publish 目录保持原状。
- Git 边界：当前仍无 Git 仓库，因此先完成已授权的本地开发与验证，不虚构 Issue、分支、提交或 PR。

### 2026-09-09 前后端 Windows 远程发布实现与验证完成
- 修改时间：2026-09-09 12:39:02 +08:00。
- 修改文件：`MainForm.cs`、`ServiceEditForm.cs`、`Models/ServiceConfig.cs`、`Services/UpdateManager.cs`、`AdsAutomationLauncher.csproj`、`project.md`；新增 `Services/RemotePublishManager.cs`。
- 修改原因：用户确认增加发布按钮，让后端和前端已有发布文件目录通过 SFTP 更新到 Windows 服务器；后端更新后执行 dotnet xxx.dll 启动。
- 主界面：每行增加发布类型与“↑ 发布”按钮，显示发布进度和最终结果；本机状态明确标注，前端条目不会触发本机 .NET 启停。
- 配置界面：保留旧本机配置，增加发布类型、连接信息、服务器指纹、本地打包目录、远程目标目录、SFTP 父目录映射，以及后端 DLL、dotnet 路径、启动参数、健康检查和首次接管进程选择。前端隐藏后端专用字段，保存按钮固定可见。
- 连接与凭据：使用 SSH.NET 2025.1.0；通过 Windows 当前用户 DPAPI 保存密码/私钥口令密文。旧配置可继续加载；跨机器/用户导入后需重新填写凭据。框架已提供 ProtectedData，因此未保留多余包引用。
- 打包规则：后端保留既有规则；前端远程发布保留 TXT/JSON/站点资源，默认跳过 web.config、日志和备份；原有本地打包规则不变。拒绝符号链接、非法路径、空包及源目录内部的打包输出路径。
- 后端流程：本地打包 → SFTP 上传独立目录 → 包与文件 SHA256 校验、预解压 → 按 DLL 完整路径或用户选定 PID+创建时间停止目标 → 备份待覆盖文件并校验 → 更新 → WMI 独立后台启动 dotnet → 进程持续运行/可选 HTTP 健康检查。
- 前端流程：打包 → SFTP 上传 → 校验预解压 → 备份 → 更新，index.html 放在资源之后替换，旧哈希资源不自动删除。
- 失败与并发：同一远程目录使用文件句柄锁，工作进程退出自动释放锁；失败时逐项恢复原文件，新文件移到 failed-files 保留，并尝试恢复原先运行的后端实例。SSH 响应丢失或等待超时显示结果待确认，不自动重发。
- 远程边界：目标需为 Windows 本地磁盘目录，账号需有 SFTP、SSH 命令、目录读写与 WMI 进程管理权限。当前支持独立 dotnet.exe 程序；Windows 服务托管进程在停止前被拒绝，不改变服务管理方式。没有提供真实服务器地址/账号，本次没有执行真实远程发布。
- 验证结果：Release 构建 0 警告、0 错误；Windows x64 自包含单文件发布成功。26 项本地配置/加密/路径/打包检查、13 项 Windows PowerShell 5.1 前端更新/故障恢复/并发检查、12 项后端精确启停/同名隔离/后台存活/启动失败恢复/相对 DLL 接管检查全部通过，共 51 项。配置页测试截图已目视核对；测试专用 Fixture 进程已停止。
- 验证发现与处理：Windows PowerShell 5.1 模块环境存在差异，远程脚本改为 .NET SHA256 计算并显式加载解压/WMI 组件；文件占用恢复按文件继续处理，避免单个未改变文件阻断其他恢复。最终差异空白检查保留原有 CRLF 语义，严格 UTF-8 校验通过。
- Git Diff 摘要：本机主窗体局部接入发布入口；服务编辑页按本机/连接/发布/过滤拆为页签；配置模型追加兼容字段；打包器新增远程前端过滤与链接检查；新增独立远程发布执行器；项目仅新增 SSH.NET 包引用。当前目录没有 Git 仓库，使用修改前 ZIP 解出的文件进行 git diff --no-index 检查，未创建 Issue、分支、提交或 PR。
- 可追溯基线：`backups/before-remote-publish-20260909-120017.zip` 包含修改前五个既有代码/项目文件及项目日志；未覆盖原有 publish/AdsAutomationLauncher.exe，未执行永久删除。
- 本地交付：`releases/20260909-remote-publish/AdsAutomationLauncher.exe`（Windows x64，自包含单文件）及 `releases/20260909-remote-publish/使用说明.md`。
- 交付 EXE SHA256：5AA185E3801F8A943B6E600DDAF646AEAA97A2AF341C2CE5785FDFBFDC718667。
- 验证产物：保留在 `C:\Users\EDY\AppData\Local\Temp\AdsLauncherVerify-20260909-remote-publish`，包含测试源码、构建产物、截图、文件备份与执行结果；遵守用户不永久删除的规则，本次未清理。
- 当前项目状态：前后端远程发布功能已完成本地开发、验证与 EXE 打包，等待用户填写实际服务器连接配置进行联调。

### 2026-09-09 前端连接权限与 PowerShell 错误展示修复
- 修改时间：2026-09-09 13:56:38 +08:00。
- 触发问题：用户在“前端静态文件”连接测试中看到“拒绝访问”以及 CLIXML 模块加载进度对象，随后授权使用提供的 SFTP 账号实际测试连接。
- 修改文件：`Services/RemotePublishManager.cs`、`ServiceEditForm.cs`、`project.md`；新增修复版使用说明 `releases/20260909-connection-fix/使用说明.md` 和对应 EXE。
- 实测根因：SFTP 登录与目录读取正常，同账号可执行 SSH 和 Windows PowerShell；原实现不区分前后端检查 WMI，并通过 WMI 启动前端发布工作进程，实际账号的 WMI 进程查询被拒绝。密码正确，无需将前端发布与进程管理权限绑定。
- 内容摘要：前端连接仅检查 SFTP、SSH 与 Windows PowerShell；前端发布通过 SSH 异步执行现有校验、备份、更新和恢复脚本，继续轮询状态，不再调用 WMI。后端仍使用 WMI 独立进程完成切换，连接提示明确区分基础连接与后端查询权限。
- 错误与状态处理：设置 PowerShell 文本输出和静默进度，解析旧 CLIXML 错误流并去掉进度对象，保留中文真实错误与退出码；前端命令退出后补读最终状态，避免状态读写时序差造成误判。
- 影响范围：远程连接测试、前端远程更新执行方式与错误显示；本机程序管理、打包规则、真实服务配置和凭据存储方式未改变。前端发布期间必须保持 SSH 会话；断线或超时可能造成任务中断及部分文件已更新，此时显示结果待确认，不承诺自动恢复已完成，不自动重发。后端独立启动方式保留。
- 真实服务器验证：用户授权账号的 SFTP 登录、根目录读取和修复后的前端连接检查通过；后端 WMI 查询返回可读的“拒绝访问”。复测固定首次观察的服务器指纹。仅做连接及只读检查，没有上传发布包、更新实际站点、修改权限或启停远程程序；实际发布目录的写入权限尚未验证。密码只在测试进程内使用，未写入源码、测试文件、说明或项目记录。
- 本地验证：26 项配置/加密/路径/打包检查、9 项错误解析与实际 PowerShell 文本输出/启动入口检查、13 项全部 WMI 调用被模拟拒绝时的前端更新/备份/恢复/并发检查、12 项后端进程隔离/启动失败恢复/首次接管检查均通过，共 60 项。本地 Fixture 测试进程已结束。
- 编译与交付：Release 构建 0 警告、0 错误；Windows x64 自包含单文件修复版生成成功：`releases/20260909-connection-fix/AdsAutomationLauncher.exe`，121838456 字节，SHA256 为 21F95154261D45E339A02220D39CA707C840E6CBC1C58E5EDD1F68E6A6993303。旧版 EXE 哈希仍为 5AA185E3801F8A943B6E600DDAF646AEAA97A2AF341C2CE5785FDFBFDC718667，未覆盖。
- Diff 摘要：远程发布管理器相对本次修复前副本 +145/-41 行；编辑页权限提示 +1/-1 行；说明和项目记录同步。保留既有换行方式，差异空白和严格 UTF-8 检查通过。当前目录仍不是 Git 仓库，使用 git diff --no-index 对照备份检查，没有虚构 Issue、分支、提交或 PR。
- 可追溯基线：`backups/before-connection-fix-20260909-134438.zip` 保存修复前的管理器、编辑窗体、项目记录和旧使用说明；原交付保留在 `releases/20260909-remote-publish`。
- 验证产物：保留在 `C:\Users\EDY\AppData\Local\Temp\AdsLauncherVerify-20260909-connection-fix`，包括只读实测结果、测试源码、构建输出和隔离测试文件。没有永久删除操作。
- 当前状态：前端权限依赖已修复并通过实际连接验证，可使用修复版；后端自动启停仍需服务器授予目标进程管理权限。用户将自行更换连接密码。

### 2026-09-09 连接测试成功提示标红
- 修改时间：2026-09-09 14:13:38 +08:00。
- 用户需求：连接测试可用时将结果标红，便于直接看出测试成功。
- 修改文件：`ServiceEditForm.cs`、`project.md`；生成独立交付 `releases/20260909-connection-highlight/AdsAutomationLauncher.exe`。
- 修改内容：连接测试成功显示红色粗体“✓ 连接测试成功”及详细结果；扩大状态行，并自动滚动到成功结果，确保最小窗口也能看清。开始重试、测试失败或连接信息变化时恢复普通提示；测试过程中修改配置后，不保留旧配置的成功标记。程序自动回填已确认指纹不会误清除成功提示。
- 影响范围：仅服务编辑窗体内的连接状态显示与有效性提示；没有修改连接协议、凭据存储、打包或发布流程，没有重连真实服务器或修改服务器文件。
- 验证结果：Release 构建 0 警告、0 错误；Windows x64 自包含单文件打包成功。使用虚拟配置渲染默认及最小窗口，目视确认红色粗体结果和保存按钮可见；修改服务器地址后状态恢复“连接信息已变更，请重新测试。”且取消粗体。源码严格 UTF-8 和差异空白检查通过。
- Diff 摘要：窗体相对修改前副本 +38/-6 行；项目记录追加。本目录没有 Git 仓库，使用 git diff --no-index 检查，没有创建提交、Issue、分支或 PR。
- 可追溯基线：`backups/before-connection-highlight-20260909-141000.zip` 保存修改前窗体和项目记录；既有交付目录均保留，未覆盖旧 EXE。
- 交付 SHA256：6B945B60B411B8908FCAB287F8D228ED7C318A055F0693C679DF771EC8F5EBAD。
- 验证产物：`C:\Users\EDY\AppData\Local\Temp\AdsLauncherVerify-20260909-connection-highlight`。含虚拟配置界面预览程序、截图和构建产物；遵守不永久删除规则，保留未清理。
- 当前状态：连接成功提示标红版本已完成，前端/后端的连接权限边界与上一版本一致。

### 2026-09-09 本地打包弹框关闭按钮修复
- 修改时间：2026-09-09 14:33:02 +08:00。
- 用户反馈：本地打包弹框的“关闭”按钮点击无效。
- 修改文件：`MainForm.cs`、`project.md`；生成独立修复版 `releases/20260909-build-dialog-close/AdsAutomationLauncher.exe`。
- 根因：通用构建进度窗口创建了关闭按钮，但没有绑定 Click 关闭事件；另有线程先于窗口显示启动的时序问题，快速结束时可能在窗口句柄创建前调用 BeginInvoke。
- 修改摘要：补齐按钮点击关闭事件；后台线程改在 Shown 事件启动；执行中按钮显示“打包中…”，成功、失败及异常后恢复“关闭”；窗口关闭后释放窗体资源。保留打包过程中阻止关闭的既有保护。
- 影响范围：行内本地打包和工具栏本地源码打包共用的进度窗口；不修改构建命令、打包规则、文件内容、服务配置或远程发布流程。
- 验证结果：产品 Release 构建 0 警告、0 错误，Windows x64 自包含单文件打包成功。隔离验证程序直接提取当前弹框方法，仅将窗体换成不可见测试窗体，不调用真实主窗体配置加载；三次立即完成、返回失败、抛出异常、运行中关闭保护、完成后窗口关闭共 7 个场景均通过，完成后按钮可关闭且窗体已释放。验证程序存在一条测试字段与 Form.Closed 同名的成员隐藏警告，不影响结果；产品工程无该警告。未执行实际业务源码打包，未连接服务器。
- Diff 摘要：`MainForm.cs` 相对修改前副本 +6/-3 行，项目日志追加；差异空白与严格 UTF-8 检查通过。目录仍无 Git 仓库，使用 git diff --no-index 检查，没有生成提交、Issue、分支或 PR。
- 可追溯基线：`backups/before-build-dialog-close-20260909-143013.zip` 保存修改前主窗体和项目记录；旧 EXE 均保留，未覆盖。
- 交付 SHA256：F263AB9A9F514BD75E0B247D53125D775570DB71B932EBC5918F58BC611F0471。
- 验证产物保留：`C:\Users\EDY\AppData\Local\Temp\AdsLauncherVerify-20260909-build-dialog-close`，包括隔离窗体验证源码与构建产物。遵守用户不永久删除的规则，未清理。
- 当前状态：本地打包弹框关闭问题已修复并生成新版 EXE；已有连接成功标红和前后端发布功能保留。

### 2026-09-09 发布按钮增加前后端本地源码构建
- 修改时间：2026-09-09 14:59:31 +08:00。
- 用户需求与原因：用户在已有文件目录打包时遇到空包，明确要求“发布”从本地后端或前端项目开始，先执行构建，再打包推送远程。此前版本只支持已构建目录，属于本次补充的流程范围。
- 修改文件：`MainForm.cs`、`ServiceEditForm.cs`、`Models/ServiceConfig.cs`、`Services/LocalBuildManager.cs`、`Services/RemotePublishManager.cs`、`project.md`；新增本次交付说明 `releases/20260909-source-publish/使用说明.md`。
- 配置与界面：新增 BuildBeforePublish、FrontendBuildCommand、FrontendOutputDirectory；旧配置缺省直接打包，新建服务默认先构建。新增“本地构建”页，复用 LocalSourceDir/ProjectPath 并移动既有源码编辑字段，前端构建参数按类型显隐；原连接测试红色成功提示及打包弹框关闭修复保留。
- 后端流程：复用统一的源码构建器定位 .csproj，执行本机 dotnet publish -c Release 到唯一输出目录，然后按原过滤规则打包。只有一个项目时可自动选择，多个项目要求指定。既有本地源码打包入口也复用该实现；不再永久删除其构建产物。
- 前端流程：从包含 package.json 的源码目录执行构建命令。显式命令优先，否则从 packageManager/锁文件判断 npm、pnpm 或 yarn，再选 build 或 build:pro。构建输出目录使用相对路径，默认 dist；不自动安装依赖或修改 package.json、锁文件、环境配置。
- 前端产物保护：同一源码目录使用文件锁；构建前将旧产物移动至 .ads-launcher-build-backups/本次编号/previous-output，要求生成全新产物；失败时将新产物保留到 failed-output 并恢复旧产物。拒绝源码、依赖、根路径、路径越界和联接点等危险产物目录。超时且不能确认进程退出时保持目录原位，不移动仍可能写入的产物。
- 远程接入：源码构建和打包完成后才连接 SSH/SFTP，之后复用既有上传、校验、备份、更新与后端启动逻辑；构建失败、没有产物或空包均不上传。既有目录模式的空包提示指向源码构建选项。
- 影响范围：本地构建、发布来源配置、发布按钮前置步骤和日志；不修改远程工作脚本、SSH/SFTP 权限、账号密码或业务项目源码，不改依赖版本和构建配置。
- 用户前端只读核对：D:/ads-automation-ui-batch/ads-automation-ui-hu 存在 pnpm-lock.yaml，package.json 有 build:pro（pnpm vite build --mode pro），无普通 build；因此该项目自动识别 pnpm run build:pro。此次只读该项目上下文和构建配置，没有修改或构建用户业务项目。
- 验证结果：产品构建 0 警告、0 错误，Windows x64 自包含单文件打包成功；29 项隔离检查通过，包括真实 npm 构建与 dotnet publish、只打包本次产物、前端 TXT 保留、源码不入包、旧 dist 保留、构建失败阻止远程发布、失败产物恢复、成功但无产物的旧包拦截、并发锁、路径与命令校验、多项目选择和配置保存。前后端最小窗口截图已目视检查，字段及保存按钮可见。
- 验证边界：本次没有连接真实服务器或重新部署。后端远程自动启停仍要求 WMI 权限，之前测试的账号被拒绝的问题不由本地构建解决。用户此前提供的前端发布成功截图显示 188 个文件校验及备份更新完成，本次未重复执行该发布。
- Diff 摘要：主窗体新增服务默认开启源码构建并展示来源；编辑页集中本地构建配置；模型追加兼容字段；本地构建器增加前端构建及产物恢复并复用后端构建；远程执行器增加构建入口与空包提示。使用修改前 ZIP 做 git diff --no-index 检查，保留既有换行，严格 UTF-8 与差异空白检查通过；此目录无 Git 仓库，未虚构 Issue、分支、提交或 PR。
- 可追溯基线：`backups/before-source-publish-20260909-143825.zip`。之前各版 EXE 均保留，未覆盖或永久删除。
- 交付：`releases/20260909-source-publish/AdsAutomationLauncher.exe`；SHA256：5E0F84FF7E86B33EF9939D42F7D5277AC7BE898BF7CD15F766644D52EA9F2220。
- 验证产物按用户规则保留：`C:\Users\EDY\AppData\Local\Temp\AdsLauncherVerify-20260909-source-publish`；隔离后端构建输出额外保留在 `C:\Users\EDY\AppData\Local\Temp\AdsLauncherBuild\e79ba4abb6e44319a869f473ce61e449\publish`。没有永久清理。
- 当前状态：前后端源码构建后发布功能完成，已有服务切换发布方式并填写源码构建信息即可使用；实际业务项目构建和后端权限仍以用户环境为准。

### 2026-09-09 后端权限预检提前与构建中文输出修复
- 修改时间：2026-09-09 15:19:04 +08:00。
- 用户反馈：后端源码构建退出码 0，208 个文件打包及上传完成后，服务器拒绝发布命令；后续截图明确显示 SSH/SFTP 已连接而 WMI 进程查询被拒绝。构建子进程的中文和中文路径同时出现乱码。
- 修改文件：`Services/LocalBuildManager.cs`、`Services/RemotePublishManager.cs`、`project.md`；新增独立交付 `releases/20260909-backend-preflight/AdsAutomationLauncher.exe` 及 `使用说明.md`。
- 修改原因与内容：构建进程 stdout/stderr 使用 UTF-8 解码；后端两种发布来源均在本地构建、打包前复用连接与只读 WMI 查询测试，失败立即返回。构建失败提示改为“未上传文件”，与本次新增的只读连接预检一致。后端 WMI 工作进程启动失败增加阶段和权限说明，避免只显示泛化的拒绝访问。
- 顺序说明：追加更新上一条“源码构建后才连接”的当前规则：后端先进行只读连接/WMI 查询预检，构建与打包成功后再次连接上传；前端保持构建打包后连接。查询通过不证明具有创建、停止目标进程或目录写权限；未增加测试业务进程启停。
- 真实服务器只读检查：使用当前保存的加密凭据与已固定指纹，仅 SFTP 检查 `/.ads-automation.ads-publish/20260909-150406-3408a62bdd41`。发布包、request.json、deploy.ps1 存在；status.json、payload、backup、backup-manifest.json 不存在。结合用户的启动命令拒绝日志，没有发现本次任务进入更新的记录。配置内容哈希前后相同；未上传、执行远程脚本、启停进程或修改服务器权限，没有写出密码。
- 影响范围：本地构建日志解码、后端发布前置检查和失败提示。前端无 WMI 要求，远程更新工作脚本、用户配置、依赖版本与系统环境未修改。部署账号仍需由服务器管理员配置 WMI 查询/方法执行及目标进程管理权限，说明中给出微软文档与检查入口。
- 验证结果：产品和隔离检查工程构建 0 警告、0 错误，win-x64 自包含单文件生成成功。11 项隔离检查全部通过：UTF-8 stdout/stderr；真实 dotnet publish 成功、MSBuild 中文日志和中文路径正确；后端源码及已有目录两种模式预检失败均不构建、打包或创建远程记录目录；前端 npm 中文错误、无 WMI 预检和失败旧产物恢复。后端预检阻断用本地无效密文模拟失败，没有向真实服务器重发部署。
- Diff 摘要：本地构建管理器 +3/-0 行；远程发布管理器 +18/-3 行；项目记录追加与独立说明新增。相对本次备份进行 git diff --no-index 核对，本目录无 Git 仓库，未创建 Issue、分支、提交或 PR。
- 可追溯基线：`backups/before-backend-preflight-20260909-151206.zip`；旧版本 EXE 全部保留。验证目录 `C:\Users\EDY\AppData\Local\Temp\AdsLauncherVerify-20260909-151206-backend-preflight` 保留测试源码、独立构建输出和隔离产物，无永久删除。
- 交付 SHA256：9BF37E75E8604B55408D12906EEE5A9BB174DC5C97AFA077EA42B902F502A313。
- 当前状态：本地修复已完成，服务器 sftpuser 的后端权限问题仍需管理员处理；前端可以继续按原流程发布。

### 2026-09-09 多套 SFTP 连接、服务器状态与成功发布进程回写
- 修改时间：2026-09-09 15:55:58 +08:00。
- 用户需求：增加集中配置 SFTP 的入口，保存多个连接并下拉切换；随后明确要求主列表直接显示服务器进程状态，并在成功发布后自动将新进程 ID 写回，避免每次手动选择。
- 修改文件：`MainForm.cs`、`ServiceEditForm.cs`、`Models/ServiceConfig.cs`、`Services/RemotePublishManager.cs`、`project.md`；新增 `Models/SftpConnectionProfile.cs`、`Services/SftpProfileStore.cs`、`SftpProfilesForm.cs`、`Services/RemoteRuntimeMonitor.cs`，以及本次交付 EXE 和使用说明。
- SFTP 配置内容：新增工具栏“SFTP 配置”，支持命名方案新增、编辑、基础连接测试。服务远程连接页提供已保存配置下拉、管理入口和将当前连接保存为新配置。方案仅复制地址、端口、账号、认证方式、加密凭据、私钥路径、指纹和 SFTP 父目录映射；服务构建与发布目标仍独立保存。套用后清除旧进程选择和成功标记，避免不同服务器沿用旧身份。
- 持久化：独立 sftp-profiles.json 保存于当前用户 LocalAppData；沿用 DPAPI，不显示或写出真实密码。每次保存加锁并重读列表、检查重名，再以待写文件替换并保留旧版本备份；损坏配置拒绝覆盖。旧服务导入导出格式兼容，全局命名方案不纳入原服务导出，已套用的连接随服务快照保存。
- 界面复用：现有服务编辑窗体增加仅连接模式，复用字段、凭据处理和测试；独立配置保存失败时编辑窗体保留输入。服务页手工修改连接显示“自定义连接”。修正相邻本地构建说明，使其与后端先只读预检的实际流程一致。
- 服务器状态：主列表改为“服务器状态”，后台约每 10 秒检查，上一轮未完成不重叠，按连接分组并限制同时查询数量。以 DLL 真实启动参数完整路径，或已记录的 PID+创建时间匹配；显示运行、未运行、多实例、待选择、权限/连接错误等明确状态。未确认指纹不自动连接，45 秒旧结果标为过期。可选 HTTP 健康检查从服务器发起，2xx 通过；静态前端标为静态文件。表格行绑定服务对象，排序后状态和操作仍对应实际服务。本机启停按钮明确标为本机操作。
- 新进程回写：远程 Save-State 增加 ApplicationCreatedUtc，成功结果返回 ApplicationPid 和创建时间；主界面仅对成功且目标未变、身份完整的后端结果回填 InitialProcessId/InitialProcessCreatedUtc。回填前备份原服务配置；保存失败单独提示，不将服务器成功结果改报失败。首次相对路径程序需选择一次，后续成功发布自动更新记录。
- 验证结果：25 项连接/界面/存储检查、26 项进程匹配/状态脚本/主窗体回写与排序检查、2 项实际 PowerShell HTTP 200/503 检查全部通过，共 53 项。包含加密凭据切换、并发锁、损坏与重名保护、最小窗口按钮可见、取消不改变原对象、PID 复用和配置变更防护、状态过期处理。产品构建 0 警告、0 错误；状态检查工程的本地 HTTP 模拟器有一条 CA2022 部分读取提示，两个响应验证通过，不属于产品代码。四张界面截图已目视核对。
- 真实服务器只读结果：使用当前已保存的凭据和固定指纹，查询 Ads.Api 得到“运行中 · 21600”，目标 C:\Web\ads-automation\Ads.Automation.Api.dll，创建时间 2026-09-09T07:31:15.4197510Z。本次查询时 WMI 读取已经可用，追加更新上一条账号查询被拒绝的环境状态；未修改服务器权限或业务进程，不据此推断完整启停权限已验证。实际配置哈希前后相同。
- 影响范围与边界：连接配置管理、服务器状态展示、成功发布后的进程身份保存；不安装/修改服务器 SFTP 服务、不改变依赖和构建配置、不重新部署或启停业务程序。自动状态监控在启动器运行期间生效。进程存活与业务健康分开显示，未配置健康地址时仅报告进程状态。
- Diff 摘要：相对本任务基线，MainForm.cs +100/-14，ServiceEditForm.cs +134/-11，ServiceConfig.cs +1/-1，RemotePublishManager.cs +26/-1；另新增四个连接与监控模块及追加项目日志。差异空白、严格 UTF-8 和替代字符检查通过。目录仍无 Git 仓库，使用 git diff --no-index 对照备份，没有创建 Issue、分支、提交或 PR。
- 可追溯基线：`backups/before-sftp-profiles-20260909-152321.zip` 保存最初的主窗体、编辑页和项目日志；`backups/before-remote-status-20260909-153653.zip` 保存加入状态/进程回写前的相关文件。旧版 EXE 保留，无永久删除。
- 交付：`releases/20260909-sftp-profiles-status/AdsAutomationLauncher.exe` 与 `使用说明.md`，自包含 win-x64 单文件；SHA256：FEC68BDC3DB99BA6C5F2669FC30612E26348F7548855C756621837349D242C65。
- 验证产物按用户要求保留：`C:\Users\EDY\AppData\Local\Temp\AdsLauncherVerify-20260909-152321-sftp-profiles`，包含隔离配置和备份、脚本、测试源码、编译产物和截图。没有清理实际配置或验证产物。
- 当前状态：多套连接管理、服务器状态展示及成功发布后的进程自动回写已完成，本地验证和一次服务器只读查询通过，用户可打开新版使用。

### 2026-09-09 后台进程运行日志查看
- 修改时间：2026-09-09 21:06:07 +08:00。
- 用户需求与授权：用户指出远程后台进程没有命令行窗口，无法查看每个进程的输出和请求报错；已明确确认增加运行日志入口、按服务与启动批次保存 stdout/stderr、持续查看、暂停和复制。
- 修改文件：`MainForm.cs`、`Services/RemotePublishManager.cs`、`project.md`；新增 `Services/RemoteProcessLogging.cs`、`Services/RemoteRuntimeLogReader.cs`、`RemoteLogsForm.cs`，以及独立交付 EXE 和使用说明。
- 主界面与日志窗口：服务行内新增“运行日志”，按行绑定服务对象，排序后对应关系正确；窗口可同时打开，显示最近 100 个启动批次及 PID，标准输出/错误输出分为两个页签，支持每约 2 秒刷新、暂停、复制选中文字或当前页、复制服务器日志目录，提供空态、读取失败和旧内容提示。所选批次记录不等同于当前存活状态；存活状态仍看主列表。
- 后台保存：发布工作进程仍经 WMI 独立启动；业务 dotnet 进程通过 Windows CreateProcessW 启动，继承限定的三个标准流句柄，输出直接写入日志文件，无长期日志转发进程。进程先暂挂，记录 PID 和创建时间后才执行；未完成启动时通过持有的进程句柄取消，避免按可能复用的 PID 停止无关进程。发布锁不被业务进程继承，关闭启动器或发布工作进程后仍可写日志。
- 日志目录：远程目标同级的 `.<目标目录名>.ads-publish/runtime/<DLL 标识>/<UTC 启动批次>/`，含 stdout.log、stderr.log 和 process.json。按目标目录、DLL 与每次启动隔离，恢复旧程序也创建独立批次。日志接入失败时，恢复流程保留原有 WMI 启动途径，并明确提示该恢复实例未捕获输出。
- 编码与读取：实测无控制台 .NET 程序可能按服务器 ANSI 编码输出中文，因此记录服务器默认 CodePage；读取优先检测 UTF-8，否则按服务器编码解码，验证 GBK 中文正常。界面只读每个文件末尾 256 KB，处理 UTF-8 字符边界并提示截断，完整原始字节保留，不自动清理历史。SFTP 使用原有连接映射和已固定指纹，日志读取不自动信任服务器，不启停程序；批次路径限定且检查可见链接，稳定旧批次元数据缓存以减少重复读取。
- 首次生效：必须由新版执行后端远程发布并启动新进程；仅打开新版不能接管旧进程已有标准流。未保存的历史控制台输出无法补回，只显示业务程序实际写入标准流的内容；前端静态文件没有独立进程日志。新发布后已打开窗口保留所选批次，用户可切换新批次。
- 验证结果：产品 Release 构建 0 警告、0 错误，win-x64 自包含单文件打包成功。19 项读取/编码/界面检查、22 项实际 Windows PowerShell 后端启停与日志检查、13 项前端更新/恢复回归共 54 项通过。包括后台持续日志、PID/创建时间一致、发布锁未继承、不同目录同名隔离、启动失败堆栈、旧文件和旧程序恢复、日志接入故障恢复、相对 DLL 接管、GBK/UTF-8、大小边界、窗口最小尺寸、暂停、关闭与主列表排序；四张截图已目视核对。测试 Fixture 进程已停止。
- 验证边界：没有连接真实服务器，没有执行真实 SFTP 日志读取、上传、发布、业务进程启停或权限变更。实际服务器的目录列出/读取权限、SFTP 映射和并发读取仍需联调；日志不会自动删除，服务器磁盘占用会随输出增长。没有修改服务配置、凭据、依赖版本或构建配置。
- Diff 摘要：相对修改前备份，MainForm.cs +19/-0 行、RemotePublishManager.cs +14/-5 行，新增三个日志模块共 461 行，项目日志仅追加。严格 UTF-8 与异常字符检查通过；差异空白检查显式保留原 CRLF 语义。目录仍无 Git 仓库，使用 git diff --no-index 对照备份，没有创建 Issue、分支、提交或 PR。
- 可追溯基线：`backups/before-runtime-logs-20260909-204446.zip` 保存修改前主窗体、远程发布管理器和项目记录。旧版本交付均保留；本任务最终打包前的中间 EXE 也另存于验证目录，没有永久删除。
- 交付：`releases/20260909-runtime-logs/AdsAutomationLauncher.exe`、`releases/20260909-runtime-logs/使用说明.md`。EXE SHA256：E9DC15B2495DFEAFA746AFE96E5609293DD124E4C16DD4E4A4670C6ED13A80B1。
- 验证产物保留：`C:\Users\EDY\AppData\Local\Temp\AdsLauncherVerify-20260909-204446-runtime-logs`，包含修改前副本、隔离测试源码、发布脚本、日志和恢复文件、构建产物、截图。遵守用户禁止永久删除的要求，未清理。
- 当前状态：后台进程日志保存与查看功能已完成本地开发、验证和 EXE 打包，等待用户按正常远程发布流程启用新进程日志。

### 2026-09-10 初始化 GitHub 私有仓库
- 用户授权：用户确认创建 hjt1314/AdsAutomationLauncher 私有仓库，初始化 Git、提交并推送现有源码，新增忽略规则并追加项目记录。
- 修改文件：新增 `.gitignore`；仅追加 `project.md`。现有 C# 源码和 AdsAutomationLauncher.csproj 原样纳入 Git，没有修改业务代码、依赖版本或构建设置。
- 修改原因与内容：建立私有版本管理与可追溯基线；忽略 bin、obj、publish、releases、backups、IDE 个人文件、运行配置、密钥和日志，原文件保留在本地。
- GitHub 目标：https://github.com/hjt1314/AdsAutomationLauncher，创建时指定 private；关联 Issue #1，工作分支 feature/initialize-private-repository。main 的空基线提交 f36a31e 仅用于建立首次 PR 的比较基点，不代表源码版本。
- 影响范围：仅 Git 版本管理、忽略规则和项目文档，不执行程序构建、远程部署或业务服务启停。
- 昨日记录核对：现有项目日志已记录 2026-09-09 的开发与验证；初始化前没有 Git 历史，无法进一步重建此前逐文件提交差异。
- 可追溯基线：追加前的 project.md 已复制到 backups/project-before-git-init-20260910-101802.md；原备份和发布交付均保留。
- 验证计划与边界：检查待提交文件列表、忽略规则、常见凭据特征、UTF-8 和暂存差异空白，推送后核对私有可见性与远端提交；本次没有改动业务代码，不重复构建，不将历史测试结果表述为本次运行结果。
- 当前状态：私有仓库与 Issue #1 已建立，本地 Git 已初始化；完成文件检查后提交、推送并创建关联 PR，最终远端结果以 GitHub 提交和 PR 为准。
- 提交前验证结果：20 个待提交文件通过严格 UTF-8 读取和常见凭据特征扫描；预期本地目录、运行配置、个人文件与私钥样例均被忽略。.gitignore 和 project.md 的暂存差异空白检查通过；全量首次入库检查发现原有 Services/UpdateManager.cs 第 242 行注释带行尾空格，按源码原样入库范围保留，未修改业务文件。
- 远端入库结果：源码提交 c4f3626 已推送至 origin/feature/initialize-private-repository；GitHub 返回仓库可见性 PRIVATE。已建立关联 PR #2：https://github.com/hjt1314/AdsAutomationLauncher/pull/2，关联 Issue #1。提交后本地工作区干净；本条补充记录随 PR 一并入库，随后将初始化 PR 合并到 main 并核对远端状态。

### 2026-09-11 增加直接重启远端 .NET 按钮
- 修改时间：2026-09-11 12:00 +08:00；用户于本次会话明确确认此前列出的三个文件范围。
- 修改文件：`MainForm.cs`、`Services/RemotePublishManager.cs`、`project.md`。
- 修改原因：需要直接重启服务器现有 dotnet 程序，无需本地构建或重新发布业务文件。
- 内容摘要：服务行内在远程发布与运行日志之间增加“重启远端 .NET”，静态前端显示不可点击的“不适用”。重启复用进度窗口、指纹校验、SSH/SFTP 连接、WMI 独立工作进程、精确进程身份检查、目录锁、stdout/stderr 日志、健康检查、失败恢复及成功 PID/创建时间回写。仅上传请求和执行脚本，不打包、上传或替换业务文件；独立校验远端目录/DLL/参数，不要求本地源码或产物存在。
- 进程边界：要求唯一匹配的运行实例；零实例、多实例、相对 DLL 未选择身份、PID 创建时间不符、DLL 缺失或锁占用时拒绝启停。沿用 Windows 服务托管保护和无法读取 dotnet 命令行时拒绝操作的规则；断线或超时报告结果未知，不自动重试。
- 兼容与影响：原 Publish 入口保留，旧请求缺少 RestartOnly 时按原发布流程运行；未修改配置结构、凭据、依赖版本、构建配置或真实服务配置。
- 昨日记录核对：起始工作区干净，main 为 4039d8f，已合并初始化 PR #2；对应 2026-09-10 项目记录，无额外未记录的业务改动。
- 验证：最终 Release 构建 0 警告、0 错误；25 项界面/参数/日志检查、18 项本地重启检查、22 项后端发布回归、13 项前端发布回归全部通过，共 78 项。主界面截图已目视核对。修复测试发现的静态前端单元格必须加入行后才能设置 ReadOnly 的初始化异常。
- 验证限制：本机存在不可读取命令行的其他 dotnet 进程，未隔离运行时按既有保护拒绝；测试脚本将枚举限定到本轮 Fixture。本地命令宿主不允许原后台 breakaway 启动，首次失败已验证旧程序恢复；WMI 测试入口未取得最终状态。后续隔离测试副本仅移除 breakaway 标志后完成上述真实进程检查，产品标志未改。未连接真实服务器，未验证真实 SSH/SFTP、WMI 脱离启动和健康 URL 联调。
- Git Diff 摘要：MainForm.cs +34/-15；RemotePublishManager.cs +154/-125（含对既有打包及文件更新块增加条件后产生的缩进差异）；项目日志仅追加。严格 UTF-8、替代字符和 git diff --check 检查通过。
- 可追溯基线：4039d8f；修改前备份 `backups/before-remote-restart-20260911-114839.zip`。Issue #3，分支 `feature/remote-dotnet-restart`；完成验证后提交并创建关联 PR。
- 验证产物保留：`C:\Users\EDY\AppData\Local\Temp\AdsLauncherRestartVerify-20260911`，包含隔离测试源码、脚本、构建输出、截图和测试记录；测试 Fixture 已停止。按用户规则保留文件，无永久删除。
- 当前状态：功能源码及本地验证完成。自动审批拒绝向 releases 目录打包新版，理由为当前确认未明确授权发布产物；拒绝的命令未执行，旧 EXE 保留。生成新版 EXE 待用户单独批准，不执行真实服务器重启。
- GitHub 交付结果：源码提交 d042948 已推送；关联 PR #4：https://github.com/hjt1314/AdsAutomationLauncher/pull/4，等待审查，未合并 main。

### 2026-09-11 用户确认后打包远端重启版本
- 修改时间：2026-09-11 16:01:47 +08:00；用户明确回复“确认打包”，此前发布产物审批阻塞已解除。
- 产物：releases/20260911-remote-restart/AdsAutomationLauncher.exe，Windows x64 自包含单文件，121932664 字节。
- 修改范围与原因：仅生成新版 EXE 并追加 project.md，便于使用已实现的远端重启按钮；业务源码、依赖和配置无新增修改。
- 验证：dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true 成功；SHA256：558CD08FD549C532A83AF97C52F3D62B0D78BA8CFE83B294914D19F9A89FB451。
- 基线与影响：基于提交 84463a6（功能源码 d042948）；独立交付目录原先不存在，旧版本全部保留，未连接或重启真实服务器。源码既有测试结果及隔离限制沿用上一条记录，不将其表述为本次重新执行。
- Git Diff 摘要：仅追加本条项目日志，EXE 按现有忽略规则保留在本地；继续关联 Issue #3 和 PR #4。
- 中间构建产物保留于 C:\Users\EDY\AppData\Local\Temp\AdsLauncherRestartPackage-20260911，未执行删除或清理。
- 当前状态：新版 EXE 已生成，可直接使用；PR #4 等待审查，真实服务器联调尚未执行。

### 2026-09-11 精简主界面本机操作入口
- 修改时间：2026-09-11 16:07:16 +08:00；用户确认已列出的 MainForm.cs 与 project.md 修改范围，并沿用本会话明确确认的打包授权。
- 修改文件：MainForm.cs、project.md；新增本地交付 releases/20260911-remote-only-actions/AdsAutomationLauncher.exe。
- 原因与内容：移除行内本机启动、本机停止、更新文件、本地打包四列及对应点击分支；移除工具栏启动全部、停止全部、本地源码打包、打包发布包、更新服务文件五个入口及多余分隔符。同步主窗体摘要注释。
- 影响范围：仅主界面入口。远程发布、远端重启、运行日志、编辑页发布构建配置与底层方法保留；未修改配置结构、依赖和业务执行逻辑。
- 验证：隔离配置主窗体成功渲染，实际列和工具栏列表符合范围，默认窗口截图已目视检查；Release 编译和 win-x64 自包含单文件打包成功，git diff --check 通过。未连接或启停真实服务器，未重复执行此前的远端流程测试。
- Git Diff 摘要：MainForm.cs +1/-67，项目日志仅追加。Issue #5；独立分支 feature/remote-only-actions 基于 be26bf4，后续 PR 以 feature/remote-dotnet-restart 为基线，仅展示本次精简改动，依赖 PR #4。
- 可追溯与产物：修改前 MainForm.cs 和 project.md 已存入 backups 下 before-remote-only-actions 时间戳 ZIP；新交付目录原先不存在，旧 EXE 全部保留。SHA256：01D4BE8D58A2D94EB2B80CEAE164EDB78B29F30361ED151E266A742B1017C55B。
- 隔离验证及中间产物保留：C:\Users\EDY\AppData\Local\Temp\AdsLauncherRemoteOnlyVerify-20260911；未删除或清理文件。
- 当前状态：已完成界面精简、验证和新版打包，待 PR 审查。

### 2026-09-11 按 SFTP 连接分组展示服务 Tab
- 修改时间：2026-09-11 16:13:55 +08:00；用户已确认 MainForm.cs 与 project.md 范围，要求“全部”放最后，默认选择第一个服务器分组。
- 修改文件：MainForm.cs、project.md。
- 修改原因与内容：主列表增加 SFTP 分组 Tab，以服务保存的地址、端口与账号分组；地址比较忽略大小写并去除首尾空格，账号保持大小写区分。已配置分组优先，未配置 SFTP（存在时）随后，全部固定最后，各页显示数量，状态栏区分当前与全部服务数；不新增连接绑定字段或改写真实配置。
- 交互与兼容：切换 Tab 筛选列表，刷新保留分组、排序及仍可见的选中服务；编辑连接后重新分组，原分组消失时选择首个可用页。零服务显示“全部（0）”。复用同一表格并释放旧页，行内操作继续使用行 Tag；编辑与删除改用真实服务对象在全量列表中定位，避免筛选、排序后错改其他服务。
- 当前基线核对：起始分支 feature/remote-only-actions、提交 c3b1c0e，工作区干净，项目日志已记录移除本机操作入口。保留这个最新界面，不重新增加先前方案中的批量本机启停按钮；仅增加分组展示和关联定位修正。昨日 Git 初始化和今日变更均已有记录。
- 影响范围：主窗体列表呈现、编辑/删除定位及项目记录；远程发布、重启、运行日志、全量后台状态监控、导入导出行为保持原有范围，配置结构、凭据、依赖版本及构建设置未修改。
- 验证结果：dotnet build -c Release 使用独立 --artifacts-path 成功，产品 0 警告、0 错误。19 项隔离 WinForms 检查通过，覆盖地址大小写、端口/账号隔离、Tab 顺序和默认选中、筛选刷新、连接变更、排序选中、编辑/删除及取消删除、全部/空列表/仅未配置列表、静态文件重启禁用、最小窗口可见性。测试替身阻断真实配置存取、编辑弹框、删除确认和联网定时器；测试工程有两条可空引用静态警告，不属于产品代码。默认窗口和最小窗口截图已目视核对，布局及全部置后符合要求。
- 验证限制：未读写真实服务配置，未连接、发布或启停真实服务器，未将隔离状态展示作为真实服务器结果；本次未重新打包交付 EXE。
- Git Diff 摘要：MainForm.cs +79/-7，project.md 仅追加。严格 UTF-8、替代字符与 git diff --check 检查通过。
- 可追溯基线：c3b1c0e；修改前 ZIP 为 backups/before-sftp-tabs-20260911-160931.zip。Issue #7；独立分支 feature/sftp-service-tabs，PR 以 feature/remote-only-actions 为基线并依赖 PR #6。
- 验证产物保留：C:\Users\EDY\AppData\Local\Temp\AdsLauncherTabsVerify-20260911，含构建产物、隔离测试源码及默认/全部/最小窗口截图。按用户禁止永久删除规则保留，没有清理或覆盖既有交付。
- 当前项目状态：SFTP 分组 Tab 源码与本地验证完成，后续提交并建立关联 PR；真实服务端行为未改变。
- GitHub 交付结果：源码提交 5938979 已推送至 origin/feature/sftp-service-tabs；PR #8：https://github.com/hjt1314/AdsAutomationLauncher/pull/8，关联 Issue #7，以 feature/remote-only-actions 为基线，等待审查，未合并。推送前已只读核实 origin 对应同名 PRIVATE 仓库及当前账号 ADMIN 权限。

### 2026-09-11 用户授权打包 SFTP Tab 版本
- 修改时间：2026-09-11 16:18:15 +08:00；用户明确要求“打包exe”。
- 修改范围：新增本地交付 releases/20260911-sftp-tabs/AdsAutomationLauncher.exe，仅追加 project.md；业务源码、配置及依赖未修改。
- 修改原因与内容：将已验证的 SFTP 分组 Tab 功能生成 Windows x64 自包含单文件 EXE，服务器页优先、全部页最后，默认首个服务器分组。
- 版本与可追溯基线：提交 1d39c6c，功能源码提交 5938979；沿用 Issue #7、PR #8、feature/sftp-service-tabs 分支。追加前项目记录已备份到 backups/project-before-tabs-package-20260911-161747.md。
- 验证结果：dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true 成功，独立输出目录仅包含 AdsAutomationLauncher.exe，121944952 字节；SHA256：81453130017C7BED57AC30345145165A38CD3F4EA0CD5DF366DAE35165684EA8。
- 影响与验证边界：新增交付目录此前不存在，旧版 EXE 全部保留；未启动真实配置下的程序，未连接或启停真实服务器。前次 19 项隔离检查及界面核对结果仍适用于未修改的源码，不表述为本轮重跑。
- Git Diff 摘要：仅追加本条项目日志，EXE 按既有忽略规则保留在本地；无源码差异。
- 中间产物保留：C:\Users\EDY\AppData\Local\Temp\AdsLauncherTabsPackage-20260911-161747；按用户规则未删除或清理。
- 当前状态：SFTP Tab 新版 EXE 已打包完成，可供用户使用；远程联调边界不变。

### 2026-09-11 远端重启支持未运行时直接启动
- 修改时间：2026-09-11 16:26:21 +08:00；用户明确确认 RemotePublishManager.cs 与 project.md 范围，沿用本会话打包授权。
- 修改文件：Services/RemotePublishManager.cs、project.md；新增本地交付 releases/20260911-start-if-stopped/AdsAutomationLauncher.exe。
- 原因与内容：零匹配实例时直接启动服务器现有 DLL，一个实例时先停后启；零实例路径不尝试停止进程，并记录“目标程序未运行，将直接启动”。成功消息区分启动完成与重启完成。两种路径共用 stdout/stderr、process.json、执行状态、健康检查以及成功 PID/创建时间回写。
- 保护与兼容：多个匹配实例、身份不明确、DLL 缺失和锁占用仍拒绝；首次启动失败不声称恢复旧进程。普通发布入口和配置结构未改，当前 SFTP 分组及此前界面精简保留。
- 当前基线：dc5ca76，feature/sftp-service-tabs，工作区起始干净；最新 SFTP 分组及打包已有项目记录，与实际状态一致。
- 验证：22 项本地隔离真实 Fixture 检查通过，包括未运行时启动、新 PID/创建时间、日志文件、业务文件不变、首次启动失败无残留、既有重启/恢复、多实例拒绝、锁、DLL 缺失及相对路径身份校验；测试进程已停止。编译与 win-x64 自包含单文件打包成功，UTF-8 与 git diff --check 通过。
- 验证边界：沿用隔离测试脚本的进程枚举范围限制和去除 breakaway 标志适配，产品标志未改；未连接或启停真实服务器，真实 SSH/SFTP/WMI 及健康 URL 联调未验证。
- Git Diff 摘要：RemotePublishManager.cs +13/-6；project.md 仅追加。Issue #9；独立分支 fix/remote-start-if-stopped 基于 feature/sftp-service-tabs，PR 将以该分支为基线并依赖 PR #8。
- 可追溯：修改前备份 backups/before-start-if-stopped-20260911-162342.zip；新交付目录原先不存在，全部旧版保留。EXE SHA256：33EA318615A77BEDDE33F20D42260C5D5A6FC728DF73C19F6EFA797ED1221B3F。
- 临时产物保留：C:\Users\EDY\AppData\Local\Temp\AdsLauncherStartIfStoppedVerify-20260911；无永久删除或清理。
- 当前状态：调整、验证和新版 EXE 已完成，待审查与用户服务器验证。

### 2026-09-14 运行日志本地五天累计、error 筛选和模糊搜索
- 修改时间：2026-09-14 16:05 +08:00。用户已确认列出的四个文件范围，并在实施中追加模糊搜索需求。
- 修改文件：RemoteLogsForm.cs、Services/RemoteRuntimeLogReader.cs、project.md；新增 Services/LocalRuntimeLogStore.cs。
- 修改原因：原窗口每次重新读取服务器文件末尾 256 KB 并替换内容，无法在本地累计、离线保留或查询已采集的历史日志。
- 内容摘要：首次仍读取每个远端文件末尾 256 KB，后续从已落盘字节偏移分块续读；在当前用户 LocalAppData/AdsAutomationLauncher/RuntimeLogs 下，以服务器地址/端口/账号/指纹及目标目录/DLL 区分来源，再按批次、采集日期和 stdout/stderr 保存不可变 JSON 日志块。原始字节、文本、跨块编码尾片和偏移一并写入 pending，Flush 后原子改名提交；失败 pending 保留且不计入进度，重开依据最后成功提交块续读。采用文件锁避免多个窗口或启动器实例重复提交。
- 完整性：保留 UTF-8/服务器 ANSI 编码跨块半字符与跨五天边界半行；检测文件缩短或头部/偏移边界样本改变时另起记录段并保留旧段。两个标准流独立尝试，单流失败仍保存另一流并显示失败原因；没有新增字节但启动错误等元数据变化时也持久保存。
- 展示和搜索：默认展示本地采集日期今天及前四天，每页 200 行；支持全部已缓存批次或指定批次、两个输出页签、上一页/下一页/到最新页、跟随最新、暂停及复制本地缓存路径。error 按英文忽略大小写匹配，并显示前 2 行和后 20 行上下文；单独模糊搜索按忽略大小写的子串匹配行，与 error 叠加时命中行需同时满足两个条件。搜索覆盖所选范围内所有近五天缓存，不限当前页；超过 8192 字符的单行仅缩短显示，完整文本仍参与搜索且原始字节保留。
- 时序和离线：本地分页/搜索与 SFTP 采集分别调度，取消和查询版本保护防止旧结果覆盖当前条件；网络或单流失败后仍可查询已提交缓存，日期过期检查也独立于网络。窗口打开时采集，关闭后停止轮询、保留在途操作安全收尾和已有缓存，下次打开续读。全部视图自动跟踪最新批次，重启前的已跟踪旧批次有界轮转补读；待补队列最多 100 个，溢出明确提示手动补读，重开会重新检查仍在远端列表内的已缓存批次。
- 五天含义：按本地采集日期计算，不解析或声称日志真实发生时间；首次使用不会自动补齐过去五天，断线补采属于重新采集日期。超期文件仅退出默认视图，原始服务器日志和本地历史缓存均不自动删除。
- 影响范围：仅运行日志读取、缓存、窗口查询及项目文档。原 Read/ReadTail 接口保留，服务配置结构、凭据、依赖、构建设置、主列表、发布和启停执行器未修改。
- 验证结果：最终产品 Release 构建 0 警告、0 错误；34 个隔离日志场景与 65 项 WinForms 检查通过。覆盖重开去重、积压分块、截断/替换、来源与通道隔离、五天/未来日期/跨午夜、UTF-8 和 GBK 精确 256 KB 边界、跨旧块半行、未提交 pending、提交失败与双向单流失败、元数据更新、搜索上下文/分页/取消、长行全量搜索、窗口最新查询生效及暂停后查询。默认和 800×520 最小窗口截图已目视核对，操作按钮和日志区域可见。
- 性能验证：复用 1000 块、250 MiB 原始内容、2,048,000 行的隔离缓存。查询改为仅反序列化文本投影和行切片后，最新页首次约 1498 ms、重复约 905 ms，模糊搜索约 832–899 ms，error+关键词约 870 ms；单次累计分配由约 1960 MiB 降为约 505 MiB，本轮测试进程峰值工作集约 56.8 MiB。结果计数前后一致。大缓存查询仍需扫描所选五天文本，在后台可取消，不将本地耗时表述为真实服务器性能。
- 验证限制：仅使用隔离流、临时缓存和阻断联网的测试替身；未读取真实服务配置，未连接真实 SSH/SFTP 服务器，未启停或发布业务程序，未重新打包交付 EXE。
- 可追溯基线：73ebdd5，起始工作区干净；2026-09-13 无新增 Git 提交或未记录工作区变更。修改前 ZIP：backups/before-local-runtime-logs-20260914-154444.zip。Issue #11；独立分支 feature/local-runtime-log-cache，后续 PR 以 fix/remote-start-if-stopped 为基线，依赖现有 PR #10，不重写或合并其历史。
- Git Diff 摘要：RemoteLogsForm.cs 增加采集/本地查询分离、分页、搜索与补读队列；RemoteRuntimeLogReader.cs 增加有界增量读取并保留原接口；LocalRuntimeLogStore.cs 新增本地持久化与查询；project.md 仅追加。严格 UTF-8、替代字符与 git diff --check 检查通过。
- 验证产物保留：C:/Users/EDY/AppData/Local/Temp/AdsLauncherLocalLogs-20260914-154444，包含独立 build、tests、perf-review、失败恢复样本、报告和截图；按用户规则未执行永久删除或清理。
- 当前状态：源码、隔离验证和性能核对完成，准备按项目工作流提交并创建关联 PR；真实服务器联调及新版 EXE 打包尚未执行。
- GitHub 交付结果（2026-09-14）：源码提交 ac3952b 已推送至 origin/feature/local-runtime-log-cache；PR #12：https://github.com/hjt1314/AdsAutomationLauncher/pull/12，关联 Issue #11，以 fix/remote-start-if-stopped 为基线，依赖 PR #10，等待审查，未合并。
- 推送审批记录：首次组合推送/PR命令因目的地信任依据不足被自动审批拒绝，命令未执行。随后只读验证当前登录用户 hjt1314 与仓库所有者一致，仓库 PRIVATE、非 fork、账号 ADMIN，远端基线与 73ebdd5 一致；补充证据后推送与 PR 创建获准并完成。
- 最终状态：四文件范围的功能源码与项目记录已交付 PR；34 个日志场景和 65 项窗体检查通过，工作仅涉及日志功能。新版 EXE 和真实服务器联调仍未执行。

### 2026-09-14 批量发布队列、后台进度及成功自动关闭
- 修改时间：2026-09-14 17:33 +08:00。用户已明确确认先前列出的四文件范围；本次按该范围完成实现及本地验证。
- 修改文件：MainForm.cs、Services/LocalBuildManager.cs、project.md；新增 PublishProgressForm.cs。
- 修改原因：原发布和重启使用模态窗口阻塞主列表，运行中 X 被无提示拦截；多个任务缺少批量入口，后端只有 publish 目录独立而构建中间产物仍共享。
- 批量交互：主列表增加勾选、全选当前页、清空选择、发布已选、任务菜单和逐服务任务状态；选择按服务 Id 在 SFTP 筛选/排序/刷新间保留，任务使用配置深快照。默认最多两个任务执行，重复点击同一活动服务打开原任务；保留原服务器分组及“全部”置后。
- 调度与保护：按规范化服务器地址/端口及远端目录的相同或父子关系排队，账号不同也不绕过同目标互斥；前端构建源码树与其他任务的构建源或直接打包目录重叠时排队。前序冲突任务优先，避免父目录任务被后续子目录任务持续插队。执行中及排队服务不能编辑/删除，全量配置导入需等任务结束；其他主列表操作继续可用。未修改远端执行器和原有服务器文件句柄锁。
- 未知结果：远端 Pending 不算成功；同目标后续已排队任务标记未执行，不自动发布或重试，其他目标继续。新任务需先从任务菜单核查服务器结果并明确解除限制；原任务历史仍保留“结果待确认”。前端构建未确认进程结束时在当前启动器内保留原源码文件锁，登记不确定目录并阻止相同及父子目录后续构建或打包，提示确认构建进程已停止后重开启动器；不移动仍可能被写入的产物。
- 构建隔离：后端每任务 Guid 根目录下分别保存 publish 和 artifacts；dotnet publish 增加 --artifacts-path，连同共享项目引用的 bin/obj 与恢复状态一起隔离。保留 BuildPackage/BuildPublishPackage 接口、OutputDir、打包规则和已有前端失败恢复行为。
- 进度窗口：独立非模态窗体显示目标、阶段、耗时、可复制日志及跟随最新；运行中 X/后台运行仅收起，可从主列表重开，排队任务可取消。只有服务器最终成功且无本地进程身份保存提醒时自动关闭；失败、异常、Pending、身份缺失或保存失败保留并恢复可见。成功窗口释放后可从任务菜单重新查看本次日志和结果，不重新执行发布。
- 并发回写：首次指纹确认串行展示，通过主窗体切换 UI 线程，同时同步服务与任务快照指纹；成功 PID/创建时间仍在 UI 线程保存全量配置，保存失败明确提醒并保留结果窗。主窗退出可选择等全部成功后退出，任一失败/未知/提醒取消自动退出；确认框打开期间任务恰好结束也重新核查结果，避免漏退出或关掉失败窗。
- 界面验证修正：默认主窗客户区 1160×480，最小窗口 760×360；为服务、路径、命令和操作列设置最小宽度，冻结选择/服务名，任务状态紧随服务名，窄窗口通过横向滚动访问完整操作。进度窗最小 800×520，底部按钮保持可见。
- 验证结果：最终产品 Release 构建 0 警告、0 错误。47 项真实后端构建检查通过，覆盖同项目及共引用双项目同时 publish/打包、独立 bin/obj、原中间目录不变及失败不产包；17 项真实前端子进程输出流占用检查与启动器进程退出后锁释放检查通过。34 项进度窗、15 项主窗布局/滚动、4 项真实退出确认框竞态、45 项主窗队列集成检查全部通过；包括首次指纹确认、2 并行、目录顺序、取消、Pending 阻断、失败保留及双 PID 保存。最后三项源码的测试副本与仓库字节哈希一致。默认/最小尺寸截图已目视检查。
- 验证边界：主窗集成测试仅在独立源码副本替换配置目录并拦截远端 Execute/Query；真实后端/前端构建只使用本轮临时 Fixture。未读写用户真实服务配置，未构建业务仓库，未连接 SSH/SFTP、发布或启停真实服务器，未重新打包交付 EXE；不将隔离结果表述为真实服务器联调。SDK 自定义输出覆盖及地址别名/文件系统别名不在本次 Fixture 范围。
- 可追溯基线：7e36ea6，起始 feature/local-runtime-log-cache 工作区干净，与项目记录一致；昨日无待补记变更。修改前 ZIP：backups/before-batch-publish-20260914-171408.zip。Issue #13；独立分支 feature/batch-publish-progress，以 feature/local-runtime-log-cache 为 PR 基线，依赖 PR #12，不合并或改写前序历史。
- Git Diff 摘要：MainForm.cs +448/-88；LocalBuildManager.cs +38/-2；PublishProgressForm.cs 新增 305 行；project.md 仅追加。严格 UTF-8、替代字符、文件末尾换行及 git diff --check 均通过；配置结构、依赖版本和构建配置文件无修改。
- 验证产物保留：C:/Users/EDY/AppData/Local/Temp/AdsLauncherBatchPublish-20260914-171408，包含 product-build-final、build-agent、ui-agent 的独立输出、报告、源码哈希与截图；后端 Fixture 的 Guid 构建产物按已有逻辑保留在 Temp/AdsLauncherBuild。按用户要求未永久删除或清理。
- 当前状态：确认范围内的功能及本地验证已完成，准备提交并创建关联 PR；本次不包含新版 EXE 交付或真实服务器发布。
- GitHub 交付结果（2026-09-14）：源码提交 d168a02 已推送至 origin/feature/batch-publish-progress；PR #14：https://github.com/hjt1314/AdsAutomationLauncher/pull/14，关联 Issue #13，以 feature/local-runtime-log-cache 为基线，依赖 PR #12，等待审查，未合并。
- 最终状态：四文件范围实现、产品构建及隔离验证完成，GitHub PR 已建立；新版 EXE 打包和真实服务器联调仍未执行。验证产物与历史文件均保留。

### 2026-09-14 SQL 脚本文件与目录的服务器更新入口
- 修改时间：2026-09-14 17:58 +08:00。用户已确认先前列出的四文件范围，并明确只上传更新服务器上的 SQL 文件，不执行 SQL。
- 修改文件：MainForm.cs、project.md；新增 RemoteScriptUpdateForm.cs、Services/RemoteScriptUpdateManager.cs。
- 修改原因：需要在统一位置手动选择本地 SQL 文件或整个文件夹，预览后一次更新到指定服务器目录，避免逐个手工上传。
- 窗口与操作：工具栏增加“SQL 脚本更新”，读取已有 SFTP 方案，选择多个文件或整个文件夹，填写 Windows 目标目录及可编辑的 SFTP 父目录映射；显示文件数量、大小、原路径和服务器路径，更新前确认连接、目录、数量及覆盖前备份。文件夹包含全部配套文件并保留内部相对目录，不额外增加所选根目录名，空目录不上传；多文件平铺到目标目录并拒绝大小写重名，原父目录的其他文件不会入包。
- 文件完整性：预览保存只读文件清单与 SHA256；更新前及复制后复核来源内容、目录清单和暂存副本，变化时提示重新选择。复制保持原始字节与编码，读取期间保持只读共享句柄；拒绝源文件/目录及祖先重解析点、路径越界、设备名称、相对路径和工作目录位于来源内部。每次在当前用户 LocalAppData/AdsAutomationLauncher/ScriptUpdates 的独立 Guid 批次下保留 source 与 packages，无自动清理。
- 上传与保护：临时 ServiceConfig 明确使用 StaticFiles、关闭源码构建及默认/自定义过滤，并清空应用启动、进程身份和健康检查字段；复用原 RemotePublishManager 的 SSH/SFTP、指纹验证、校验、目录锁、覆盖前备份与失败恢复。原服务配置和 SFTP 方案不被该入口保存或覆盖；首次新指纹由用户确认，只记入当前窗口会话。窗口实际可编辑并展示目标父目录的 SFTP 映射，换目标后提示核对。
- 状态与交互：文件预览在后台执行，取消和版本号防旧结果覆盖；更新期间锁定来源/目标及关闭入口，显示持续日志。成功、失败和结果待确认分开；本地准备失败明确未开始上传，调用远端执行器后意外异常按 Pending 处理且不自动重试。待确认时需手工核查并明确解除限制，历史记录仍保留。同一个模态窗口跨关闭重开保留选择、日志与待确认状态。管理连接异常在窗口内提示。
- 与现有任务兼容：发布/重启任务尚未结束或存在未核查 Pending 时，脚本入口提示先处理；脚本更新 Pending 反向阻止创建新的发布/重启任务，避免绕过未知结果保护。保留现有批量发布队列、SFTP 分组、运行日志、配置结构、依赖版本和构建设置。
- 验证结果：最终产品 Release 构建 0 警告、0 错误，输出隔离至 product-build-final。53 项适配器检查、37 项新窗体检查、9 项主窗入口/状态保护检查通过。适配器测试直接使用真实 UpdateManager 产 ZIP 和现有路径/参数校验，远端 Publish 使用无网络替身；覆盖单/多文件、目录/附件/编码、同名碰撞、源或清单变化、复制期间变化、真实目录联接点、错误与 Pending 不重试。窗体验证覆盖映射、预览取消及新旧结果、成功/失败/Pending/异常、核查确认、运行时关闭保护及重复模态打开。默认 1000×680 客户区、最小 800×600 窗口及主窗口截图已目视核对，文件清单和底部按钮可见。
- 原执行器验证：从当前源码原样提取 PathHelpers、RemoteProcessLogging.Script、WorkerScript，在 Windows PowerShell 5.1.22621.4391 下执行 Backend=false，4 个场景、57 项断言通过。验证 UTF-8 BOM/GBK/UTF-16 SQL、多层目录及配套文件原字节、旧文件备份、未选文件保持、上传 PS1/BAT 内容仅复制未执行、包/文件哈希失败不更新，以及实际文件占用后旧文件恢复、新文件移入 failed-files 保留。产品脚本无测试适配；前两轮仅修正 Fixture ZIP 分隔符和 JSON 数组计数，全部旧测试产物保留。
- 验证限制：普通文件符号链接 Fixture 因当前 Windows 账号无创建权限跳过 1 项；根/祖先/后代/输出目录联接点均已实测拒绝。新窗体的上传、文件选择和系统确认框按隔离测试替身验证；主窗测试副本使用空服务列表、阻断定时查询并记录提示框调用。未读写真实配置文件、连接真实 SSH/SFTP、执行数据库 SQL、启停业务进程或打包交付 EXE，不将本地 Worker 场景表述为真实服务器联调。
- 可追溯基线：f26e759，起始 feature/batch-publish-progress 工作区干净，与刚完成的批量发布记录一致；未覆盖或混入其他任务的未提交改动。修改前备份：backups/before-sql-script-update-20260914-174107.zip。Issue #15；独立分支 feature/sql-script-file-update，PR 以 feature/batch-publish-progress 为基线，依赖 PR #14。
- Git Diff 摘要：MainForm.cs +30/-1；RemoteScriptUpdateForm.cs 新增 410 行；RemoteScriptUpdateManager.cs 新增 320 行；project.md 仅追加。严格 UTF-8、替代字符、CRLF 末尾和差异空白检查通过；四文件范围外无修改。
- 验证产物保留：C:/Users/EDY/AppData/Local/Temp/AdsLauncherScriptUpdate-20260914-174107，含 manager-tests、ui-tests、main-tests、worker-tests、product-build-final、源码哈希及报告/截图。按用户规则未永久删除或清理。
- 当前状态：四文件范围实现、产品构建及隔离验证完成，准备提交并创建关联 PR；新版 EXE 打包与真实服务器联调尚未执行。
- GitHub 交付结果（2026-09-14）：源码提交 61dfc5a 已推送至 origin/feature/sql-script-file-update；PR #16：https://github.com/hjt1314/AdsAutomationLauncher/pull/16，关联 Issue #15，以 feature/batch-publish-progress 为基线，依赖 PR #14，等待审查，未合并。
- 最终状态：四文件范围实现、产品 Release 构建及隔离验证已完成并建立 PR；主窗 9 项、新窗体 37 项、文件适配器 53 项和原 Worker 4 场景/57 项断言通过，1 项文件符号链接 Fixture 因权限跳过。全部源码与验证哈希已留档，新版 EXE 与真实服务器联调尚未执行。

### 2026-09-14 最新版 EXE 桌面交付及默认打包规则
- 用户授权：用户明确要求“打包一个最新的给我”，随后补充“每次改动默认打包最新的到桌面”。
- 后续默认规则：本项目每次程序代码改动完成且相关验证通过后，自动生成 Windows x64 自包含单文件 EXE 并复制到系统桌面，无需再次询问是否打包。桌面文件名使用 AdsAutomationLauncher-yyyyMMdd-HHmmss.exe，保留旧版，避免覆盖；仅追加文档记录不会重复触发打包。代码修改确认、Git 流程与真实服务器操作的授权边界保持原规则。
- 修改时间：2026-09-14 18:33 +08:00；修改范围仅新增交付 EXE、桌面副本并追加 project.md，无业务源码、配置或依赖变化。
- 最新基线核对：本次打包前 HEAD 为 40ac8aa、分支 feature/sql-script-file-update，工作区干净；最新 project.md 已记录 SQL 脚本文件更新（源码 61dfc5a、PR #16），与代码一致。用户要求最新版本，因此包内包含该功能及此前批量发布、后台进度、成功自动关闭和运行日志功能，没有退回旧分支。
- 交付文件：releases/20260914-183050-batch-publish/AdsAutomationLauncher.exe；桌面副本 C:/Users/EDY/Desktop/AdsAutomationLauncher-20260914-183050.exe。两个路径均为新文件，原发布目录和桌面旧文件保留。
- 打包验证：dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true 成功，独立中间输出 C:/Users/EDY/AppData/Local/Temp/AdsLauncherPackage-20260914-183050；EXE 为 122055544 字节，发布目录仅包含一个 EXE。桌面副本与源文件 SHA256 均为 1CB2F654CF094AA92C4D9E76784057EDC36E4C11F73059A26DB4360068C3F302。
- 验证边界：本轮重新执行了单文件打包和交付哈希校验，未重新运行前两项功能的业务/窗体测试，不将历史检查表述为本轮重跑；未启动读取真实配置的 EXE，未连接或启停真实服务器，未执行 SQL。
- 可追溯：追加前项目记录备份为 backups/project-before-desktop-package-20260914-183257.md；源码基线 40ac8aa、前序源码 61dfc5a/d168a02 均保留。沿用当前功能分支及 Issue #15、PR #16 记录本次最新版本交付，不改写历史。
- Git Diff 摘要：仅追加本条中文项目记录，EXE 根据已有忽略规则保留本地；严格 UTF-8、替代字符与 git diff --check 检查通过。临时输出均保留，没有永久删除或清理。
- 当前状态：最新版已打包并交付桌面；以后程序改动完成默认打包到桌面的流程已记录。真实服务器联调边界不变。

### 2026-09-14 服务器独立配置驱动的 SQL Server 批量执行
- 修改时间：2026-09-14 19:08:53 +08:00；用户确认六文件范围，明确 SQL Server、需要实际执行 SQL、连接串只能在服务器独立配置中配置。延续当日新增的代码改动后默认打包桌面授权。
- 修改文件：MainForm.cs、RemoteScriptUpdateForm.cs、Services/RemoteScriptUpdateManager.cs、project.md；新增 Services/RemoteSqlExecutionManager.cs、Services/RemoteSqlExecutionScript.cs。
- 修改原因：原入口仅更新 SQL 文件，无法完成数据库更新；本次扩展为选择文件、服务器预检、上传校验、按确认顺序执行及查询原任务。
- 交互与流程：保留本地多文件/文件夹选择及全部附件上传，在 SQL 执行顺序页只勾选 .sql 并支持上移/下移；未勾选 SQL 和其他附件仅上传。确认框完整列出连接、服务器目录、配置路径和执行顺序。界面只有目标目录、SFTP 映射、服务器配置路径，不增加数据库地址、库名、账号、密码或连接串字段。
- 配置隔离与上传：服务器读取独立 JSON 并返回 SHA256 指纹，本地不读取、下载或保存其内容；配置必须在更新目录、发布暂存目录和 SQL 执行目录之外。预检确认的 SSH 指纹与配置指纹固定用于后续阶段；上传失败、Pending、源文件变化或配置变化时不会继续发送所选 SQL。复用原上传/备份/恢复链路，执行本次上传 run 的 payload 校验副本，不读取后来可能改变的目标目录脚本。
- 执行和保密：服务器使用已安装的 Microsoft ODBC sqlcmd，连接串通过 SqlConnectionStringBuilder 在服务器解析；SQL 认证口令仅放入服务器 sqlcmd 子进程 SQLCMDPASSWORD，命令行、本地请求、记录、日志均无数据库连接内容。Windows 认证使用远端 SSH 账号身份。清除子进程继承的 SQLCMD/OSQL 配置变量，原始 stdout/stderr 有界排空后丢弃，只返回固定状态、文件名和退出码，不提供 SQL PRINT/查询结果或原始错误正文。
- 执行语义：每个文件用独立 sqlcmd 连接运行，GO 保留交由 sqlcmd 解析；不同文件不共享事务、会话变量或临时表。所有选中文件在业务执行前核对哈希、清单、路径和编码；支持 UTF-8、带 BOM 的 UTF-8/UTF-16/UTF-32，其他无 BOM 编码由服务器 InputCodePage 指定。仅支持纯 T-SQL + GO；:r、:connect、!! 等 SQLCMD 指令会在业务执行前拒绝。单文件最多 256 MiB。sqlcmd -b 在报错时停止后续脚本；已提交的数据库变更不自动回滚，文件备份/恢复不等于数据库回滚。
- 记录与未知结果：发送前先将无凭据请求持久落盘；每个请求只能发送一次，服务器 claim 与同配置文件锁/active 记录阻止重放和冲突执行。按文件记录状态，网络断开、超时或记账不确定时保留 Pending；查询仅读取原请求，不重发。人工核查也需确认原进程不再运行；记录损坏或进程身份无法核实继续阻断。追加本地记录及原子服务器状态保留历史，未自动删除。程序重开和未打开脚本窗口时主窗也检查 Pending，阻止绕过保护创建发布/重启；缺少对应 SFTP 方案时仍保留任务并允许补回连接。
- 服务器准备与用法：仅在服务器创建例如 D:\SqlRunner\sql-runner.json（放在 SQL 上传目录之外），使用 UTF-8 JSON；内容格式如下，尖括号内容仅为占位说明，不是本地连接配置：

```json
{
  "ConnectionString": "<仅在服务器填写 SQL Server 连接串，须明确实例和数据库>",
  "SqlCmdPath": "<服务器上已安装的 sqlcmd.exe 完整路径>",
  "InputCodePage": 65001,
  "QueryTimeoutSeconds": 300
}
```

- ConnectionString 支持实例/数据库、Windows 或 SQL 认证、Encrypt、TrustServerCertificate、Connect Timeout 及其 SqlConnectionStringBuilder 别名；显式包含其他连接选项会拒绝，避免静默忽略。Connect Timeout 为 1–300 秒。SqlCmdPath 必须为普通文件，位于更新/发布/执行目录之外，支持 Microsoft ODBC sqlcmd 15 或更新版本，不支持 Go 版 sqlcmd。旧版 ODBC 仅接受 Encrypt=true；只有帮助中明确提供 -N[s|m|o] 的版本支持显式 Encrypt=false（-No），不静默降低加密或放宽证书检查。工具不会安装 sqlcmd、修改系统环境或改写服务器配置。
- InputCodePage 可省略，默认 65001；无 BOM 的 GBK 文件可在服务器配置为 936。QueryTimeoutSeconds 可省略，默认 300，范围 1–86400：传给 sqlcmd -t 作为每批次查询超时，同时整文件进程等待上限为 Connect Timeout + QueryTimeoutSeconds + 15 秒；含多个 GO 批次的文件须按累计耗时设置。外部等待超时尝试停止本次 SQL 子进程并标记 Pending，仍不自动重试。
- 服务器 SSH 账号需要读取配置、执行 sqlcmd、读写脚本目标父目录，并可在配置父目录写入 .sql-runner-state-<路径哈希前缀> 状态目录。执行记录位于目标父目录的 .<目标目录名>.ads-sql-execution/<请求编号>；上传批次继续由原 .<目标目录名>.ads-publish 保留。本地仅在 LocalAppData/AdsAutomationLauncher/ScriptUpdates/SqlExecutions 保存无凭据请求身份、路径、哈希与状态。打开“SQL 脚本更新”→选择 SFTP、目标和服务器配置路径→选择文件/文件夹→核对 SQL 勾选及顺序→“上传并执行 SQL”。Pending 时用“查询原任务结果”，不要直接再次执行。
- 影响范围与 Git Diff 摘要：仅 SQL 更新执行流程、对应窗体及主窗任务保护；新增服务器执行管理器与 PowerShell 执行器。原 Update 上传接口保留，普通远程发布、运行日志、SFTP 方案结构、依赖版本、配置文件和构建配置未改。
- 验证结果：最终产品 Release 构建 0 警告、0 错误；30 项上传执行协调器、16 项主窗保护、41 项 SQL 窗体、59 项执行管理器检查通过。Windows PowerShell 5.1.22621.4391 与编译模拟 sqlcmd 共 17 个场景、214 项断言通过；前 16 场景/199 断言涵盖顺序、停止、哈希、编码、双管道输出、锁、查询、重放与超时，最后 Query/Acknowledge 自身异常必须保持 Pending 的局部修正另有 15 项针对性断言通过，没有把此前场景表述为最终源码全量重跑。管理器含两项实际 PowerShell 短命令语法检查；UI 默认/最小窗口、SQL 顺序、确认框和 Pending 按钮截图已目视检查。严格 UTF-8、替代字符、末尾换行和 git diff --check 通过。
- 验证边界：全部检查使用隔离配置、无网络 SSH/SFTP 替身、临时文件及编译模拟 sqlcmd；未连接真实 SSH/SFTP 或 SQL Server，未执行用户业务 SQL，未读取或配置真实数据库连接，不将模拟进程或 GO 原样传递检查表述为真实数据库语法/事务验证。模拟 CLI 压力输出、超时和权限范围内的进程/文件锁已实测；服务器实际安装的 sqlcmd、证书、身份及业务 SQL 仍需在用户服务器验证。
- 可追溯：分支 feature/server-sql-execution、Issue #17，以 feature/sql-script-file-update 为 PR 基线，依赖 PR #16。原代码基线 40ac8aa，工作期间接纳并保留文档提交 e70edf9 的桌面打包规则（与 origin/feature/sql-script-file-update 一致）。修改前备份 backups/before-server-sql-execution-20260914-183013.zip；追加本条记录前另保留 project.md 时间戳副本。未合并或改写历史，所有旧 EXE 保留。
- 新版交付：本轮尚未生成新版 EXE 或写入桌面。自动审批两次拒绝 package-final.ps1（均未执行），第一次认为未获明确发布授权；第二次在通过 read_thread 核对同项目任务“优化批量打包和窗口关闭”的原始 userMessage“每次改动默认打包最新的到桌面”后，仍以其他任务工具输出不足以证明当前明确授权为由拒绝。没有改用间接方式绕过。已完成源码与隔离编译，打包脚本位于本轮临时目录，待用户在当前任务明确确认后执行；桌面旧 EXE 保持原状。
- 验证和中间产物保留：C:/Users/EDY/AppData/Local/Temp/AdsLauncherSqlExecution-20260914-183013，含 coordinator-tests、main-tests、manager-tests、ui-tests、worker-tests、独立产品构建及打包目录、报告和截图。按用户规则没有永久删除或清理。
- 当前项目状态：已完成用户确认的服务器 SQL 执行功能、隔离验证及最终编译；准备按 Git 工作流提交并建立关联 PR。仅新版桌面 EXE 打包被自动审批阻断，等待当前任务明确确认；真实服务器 SQL 执行不在本次验证范围。
- 最终校验补充：暂存检查发现新执行器 C# 文件末尾多余空行，已在保留原副本后仅去掉该空行，PowerShell Content 字节内容不变；随后 Release 编译仍为 0 警告、0 错误。最终执行器源码 SHA256：D913C3011C1058BCB68F9969883E791AB7625AB08A82A17F687AD79BF6B5B82B。上文所述打包目录尚未创建，目前保留的是待执行 package-final.ps1；没有生成本轮 EXE。
- GitHub 交付结果（2026-09-14）：源码提交 ff8b678 已推送至 origin/feature/server-sql-execution；PR #18：https://github.com/hjt1314/AdsAutomationLauncher/pull/18，关联 Issue #17，以 feature/sql-script-file-update 为基线并依赖 PR #16，等待审查，未合并。六文件范围源码、最终构建、配置说明和验证记录已交付；新版桌面 EXE 仍因自动审批拒绝而未生成。

### 2026-09-18 用户确认 SQL 执行版 EXE 桌面交付
- 修改时间：2026-09-18 14:15:07 +08:00；用户在当前任务明确回复“确认”，授权本次将新版自包含 EXE 打包到桌面，前次打包审批阻塞已解除。
- 修改文件与原因：仅新增 releases/20260918-141340-server-sql-execution/AdsAutomationLauncher.exe、桌面副本并追加 project.md，交付已完成的 SQL Server 执行功能；业务源码、配置、依赖和构建设置无修改。
- 基线核对：HEAD 2efd45101c3b4021d60702a08a7aa608a001ff80，分支 feature/server-sql-execution，起始工作区干净；2026-09-17 无 Git 新提交或待补记变更。SQL 窗体、执行管理器和服务器执行器与上轮验证哈希全部匹配，包含源码 ff8b678 的实际 SQL 执行流程，数据库连接仍只由服务器独立配置提供。
- 交付路径：D:\AdsAutomationLauncher\releases\20260918-141340-server-sql-execution\AdsAutomationLauncher.exe；桌面副本 C:\Users\EDY\Desktop\AdsAutomationLauncher-20260918-141340.exe。两个目标均为新路径，全部旧版保留，未覆盖已有 EXE。
- 打包验证：dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true 成功；使用独立 --artifacts-path，发布目录仅含一个 EXE，122235768 字节；源文件和桌面副本 SHA256 均为 6861FA46726A43BA6A1131E5E3C72322BDF8C8B6F960236B40C82A5752D10BFE。打包前后再次核对三个关键源码哈希一致。
- 验证边界：本轮重新执行单文件打包和交付校验，未重复上轮业务/窗体测试，不将历史隔离结果描述为本轮重跑；未启动真实配置下的 EXE，未连接 SSH/SFTP 或 SQL Server，未执行业务 SQL。前次服务器配置与执行限制仍适用。
- 影响与 Git Diff 摘要：本地新增两个同内容 EXE；Git 仅追加 project.md，产物按既有规则忽略。修改前文档副本 D:\AdsAutomationLauncher\backups\project-before-sql-desktop-delivery-20260918-141507.md；中间产物保留于 C:\Users\EDY\AppData\Local\Temp\AdsLauncherSqlPackage-20260918-141340，没有永久删除或清理。
- 当前状态：SQL 执行版 Windows x64 自包含单文件 EXE 已交付桌面，打包阻塞已解除；沿用 Issue #17、PR #18 记录交付，PR 仍待审查，未合并。

### 2026-09-21 抓取运行日志时自动保存固定目录全文 TXT
- 修改时间：2026-09-21 15:25 +08:00；用户明确确认四文件方案，默认使用当前用户文档目录。
- 修改文件：Services/LocalRuntimeLogStore.cs、RemoteLogsForm.cs、project.md；新增 Services/LocalRuntimeLogTextWriter.cs。
- 修改原因：日志窗口单行显示与复制上限为 8192 字符，用户需要抓取时自动保存可直接打开的完整 TXT，无需手动解析 JSON 缓存。
- 保存位置与内容：默认固定为 Windows 当前用户“文档/AdsAutomationLauncher/完整日志”，本机为 C:/Users/EDY/Documents/AdsAutomationLauncher/完整日志。所有 TXT 平铺该目录，文件名按服务器/程序、启动批次、日志重置段和 stdout/stderr 隔离，并加来源哈希防碰撞；正文以 UTF-8 无 BOM 连续写入已提交缓存的 Entry.Text，保留原始换行、跨块半行、中文和长请求，不增加分页显示前缀，不受搜索、error 筛选、分页及近五天范围限制。
- 采集接入：复用已有批次 .sync.lock，每个输出流在 finally 中尝试补写，因此没有新增字节、远端读取失败或上次 TXT 写入失败时仍能恢复。JSON 提交保留为恢复依据，一侧 TXT 写失败不阻止另一通道提交。保留原三参数构造，增加显式 TXT 目录重载；测试/隔离缓存默认将 TXT 写入隔离根目录下 FullText，不污染用户真实目录。
- 恢复与保留：按输出根目录及来源隔离不可变检查点，先持久刷新 TXT 后原子提交新检查点；旧记录和失败 pending 保留。未确认尾部逐字节匹配后只补余下内容，处理写完或部分写入后中断；TXT 缺失时从已提交缓存重放，内容不一致则明确报错并保留原文件。正常轮询只读取新 JSON 正文并校验已有 TXT 长度及末尾 64 字节，不宣称对历史全文每轮校验。没有自动删除、截断或覆盖历史 TXT。
- 窗口交互：底部增加固定路径展示及“打开完整日志目录”按钮；打开窗口先离线补写已有该服务全部日期缓存，每 10 秒独立补写，暂停或网络失败时仍可重试；TXT 错误红字独立于搜索状态，成功后清除。关闭时取消待执行补写；长行提示改为引导打开全文 TXT。
- 影响范围与 Diff：仅日志保存、恢复及窗口入口，三个代码文件局部扩展，项目日志追加。现有配置、依赖、构建配置、远程发布/SQL/启停逻辑没有变化。
- 采集边界：首次仍只抓每个远端文件末尾 256 KB，并跳过起始半行，后续增量抓取；完整 TXT 指已抓取并解码的全部正文，不代表自动补齐服务器全部历史。关闭日志窗口后仍停止网络抓取，再打开续读。
- 验证结果：产品最终 Release 构建 0 警告、0 错误；日志集成 51 场景通过（原 34 + 新 17）；TXT 续写恢复专项 30 项通过；WinForms 146 项检查通过（原 67 + 新 79），默认与 800×520 最小窗口截图已目视核对。覆盖 20k/600k 长行、UTF-8/GBK 半字符、跨午夜、重开/轮询去重、离线历史补写、无新增/远端失败补偿、TXT 被占用、检查点失败、半写崩溃恢复、身份/批次/通道隔离及关闭取消。
- 真实样本验证：仅读取用户本次失败缓存的一个已提交 JSON，复制到隔离目录后调用产品离线补写，TXT 与 JSON.Text 的 UTF-8 字节完全一致（55344 字符、56364 字节），Creative 行 16024 字符、SDK 行 15943 字符及 8 帧堆栈完整；重复补写两次字节不变。未改真实缓存或真实全文目录，未联网。
- 验证版本说明：集成与 writer 测试通过后，只调整了长行引导文案、构造函数说明和新文件末尾换行，后续实际样本/UI 检查及最终产品编译覆盖相应版本；不把此前数据场景描述为文案后的再次全量执行。最终源码 SHA256：Store F5FD19FAC74264BD8410D78EFBE364136B2BF4F849CB3B7699F210127C122258，Writer 8D8B26C8E644914906F02C7BB754B4F560E36E61ADA955278FD689A0C51EDD67，Form CBC27F0C769FC9C47B51E0546309CC8B27945141165ACDD30770CF2A8424158C。
- 打包状态：Windows x64 自包含单文件 dotnet publish 已成功，EXE 位于 C:/Users/EDY/AppData/Local/Temp/AdsLauncherFullText-20260921-150339/package/AdsAutomationLauncher.exe，122252152 字节，SHA256 36BB87D26FE82A87203C22340D2A9A368A7C87E75B0D92777C5E36B8C8614B95。打包源码清单与最终代码一致。
- 交付阻塞：自动审批拒绝将该 EXE 复制到新 releases 目录和桌面，理由是本次“确认”覆盖功能修改，没有明确授权此次桌面发布；被拒绝命令没有执行，没有生成桌面或 releases 副本，也没有覆盖旧 EXE。保留已打包文件，待用户明确授权这一步后交付，不通过其他路径绕过。
- 可追溯基线：HEAD 7e2eb4b、原分支 feature/server-sql-execution，起始工作区干净，2026-09-20 无 Git 提交或待补记变更。修改前备份 backups/before-full-log-txt-20260921-150339.zip。Issue #19：https://github.com/hjt1314/AdsAutomationLauncher/issues/19；独立分支 feature/full-runtime-log-txt，PR 以 feature/server-sql-execution 为基线并依赖 PR #18，不合并或改写既有历史。
- 中间产物保留：C:/Users/EDY/AppData/Local/Temp/AdsLauncherFullText-20260921-150339，包含 product-build、package-build、package、writer-tests、integration-tests、ui-tests、报告、截图和源码哈希清单；遵守用户规则没有永久删除。严格 UTF-8、替代字符、末尾换行和 git diff --check 通过。
- 当前状态：功能实现、数据/恢复/窗体验证及 EXE 打包完成，准备提交代码并创建关联 PR；只待桌面/releases 复制授权。尚未运行读取真实配置的新版 EXE，未连接或操作真实 SSH/SFTP、数据库或业务服务。
- GitHub 交付结果（2026-09-21）：功能提交 c37c243 已推送至 origin/feature/full-runtime-log-txt；PR #20：https://github.com/hjt1314/AdsAutomationLauncher/pull/20，关联 Issue #19，基线 feature/server-sql-execution，依赖 PR #18，尚未合并。代码和验证已交付审查，桌面及 releases 的 EXE 复制仍等待用户明确授权。

### 2026-09-21 完整日志 TXT 版本桌面交付完成
- 修改时间：2026-09-21 15:31:21 +08:00；用户已对“复制到桌面和 releases 目录”明确回复“确认”，执行已授权交付，此前复制阻塞已解除。
- 修改文件与 Diff 摘要：仅追加 project.md 的交付记录；新增被 Git 忽略的 releases EXE/使用说明及桌面 EXE。产品源码未变，未重复构建已核验版本。
- 交付路径：D:\AdsAutomationLauncher\releases\20260921-153121-full-runtime-log-txt\AdsAutomationLauncher.exe；桌面副本 C:\Users\EDY\Desktop\AdsAutomationLauncher-20260921-153121.exe。两个目标均为全新路径，所有旧版保留；旧桌面 AdsAutomationLauncher-20260918-141340.exe 仍存在。
- 校验结果：复制前重新核对三个产品源码与打包清单哈希一致；源 EXE、releases 及桌面副本均为 122252152 字节，SHA256 36BB87D26FE82A87203C22340D2A9A368A7C87E75B0D92777C5E36B8C8614B95。独立只读复核两份副本及旧版存在性通过。
- 使用入口：启动本次桌面新版，打开服务运行日志窗口，点击底部“打开完整日志目录”；默认固定目录为 C:/Users/EDY/Documents/AdsAutomationLauncher/完整日志。TXT 保存已抓取正文，首次末尾 256 KB 的采集边界沿用此前说明。
- 影响与验证边界：本轮仅复制已完成验证的 Windows x64 自包含单文件 EXE 并核验交付，不运行读取真实配置的程序，不连接或操作真实 SSH/SFTP、数据库和业务服务，也未重新执行上一条记录中的业务测试。
- 可追溯基线：修改前 HEAD 3719a383e17d1fe5f2a081acb4d57e11e010988e，feature/full-runtime-log-txt 工作区干净；文档备份 D:\AdsAutomationLauncher\backups\project-before-full-log-desktop-delivery-20260921-153444.md；交付清单位于 C:\Users\EDY\AppData\Local\Temp\AdsLauncherFullText-20260921-150339/delivery.json，无永久删除或旧文件覆盖。
- 当前状态：完整日志固定目录保存功能及桌面 EXE 均已交付；沿用 Issue #19、PR #20 更新状态，PR 基线 feature/server-sql-execution，依赖 #18，未合并或部署。

### 2026-09-22 重启与更新成功后后台归档三天前运行日志
- 修改时间：2026-09-22 11:09 +08:00；用户确认三文件方案，授权服务器旧运行日志采用可恢复归档。本轮不处理本机 JSON 缓存或完整 TXT，不永久删除。
- 修改文件：Services/RemotePublishManager.cs、project.md；新增 Services/RemoteRuntimeLogCleanup.cs。
- 修改原因：每次远端 .NET 重启或更新成功后，独立执行日志保留管理，避免归档耗时或失败影响已完成的业务操作。
- 行为与 Diff：发布协调器增加后台脚本上传、成功标记及结果路径；发布执行器完成 try/catch/finally、释放发布锁后，以隐藏 WMI 进程启动 cleanup-runtime-logs.ps1。静态文件、发布失败、恢复旧程序均不触发归档。清理异常独立记录，不进入业务回滚或修改发布 status.json。
- 范围：仅当前目标目录与 DLL 哈希对应的 runtime 启动批次；process.json、stdout.log、stderr.log 全部超过服务器 UTC 当前时刻前 72 小时未写入，启动与进程创建时间也已超期，PID 查询确认不存在，且没有占用写句柄时，整批移入同卷 runtime-archive/同一DLL哈希/原批次名。原文件字节保留，不释放磁盘空间。
- 保护：每 DLL 清理锁防并发；仍存在的 PID（包括可能复用）、不完整/损坏元数据、缺时区、近期写入、未知文件/子目录、符号链接/联接点、非法目录、同名归档、文件占用、进程查询失败均保留原日志。仅规范批次目录可进入候选；移动前复核绝对路径与目录内容。Windows 在移动父目录前需关闭已用于写占用检查的子文件句柄，旧进程已确认退出，新进程使用独立批次。
- 结果和恢复：每次发布执行目录内 cleanup-status.json 保存 Queued/Running/Succeeded/Skipped/CompletedWithWarnings/Failed、归档/保留数量、异常、阈值和归档路径。恢复需确认没有同名目录后，将归档批次移回对应 runtime 目录。未新增自动永久删除或归档过期机制。
- 验证：Windows PowerShell 5.1.22621.4391 下 27 项隔离断言通过，涵盖两个完整脚本语法、过期归档及字节一致、恢复与幂等、72 小时边界、实际活跃 PID、近期写入、PID 0、DLL 不符、错误/近期时间、未知文件、同名归档、实际写句柄、并发锁、失败发布/前端、错误服务路径、DLL 越界、实际目录联接点、进程查询异常、WMI 创建失败时保持发布成功及不应触发场景。首轮发现目录移动时子文件句柄未关闭并已修正，最终 27 项通过的是修正后版本。
- 构建：初版 Release build 0 警告、0 错误；最终修正后 Windows x64 自包含单文件 dotnet publish 成功。构建配置、依赖、真实配置和业务接口未修改。
- 验证边界：没有连接真实 SSH/SFTP 或启停/发布业务程序。额外本机 WMI 独立启动测试未通过：Create 返回 0，但 15 秒内状态停留 Queued，无子进程执行记录；无业务内容的 encoded-command 诊断也未留下启动标记。直接运行相同隔离脚本成功。未断言此现象的根因，不能据此宣称服务器后台启动链路已验证。实现沿用已有独立发布进程的 WMI 创建方式，真实服务器仍需核查 cleanup-status.json；Queued 仅代表请求启动，不代表完成。
- 桌面交付：按本文件既有默认规则已新增 C:/Users/EDY/Desktop/AdsAutomationLauncher-20260922-110829.exe 和 releases/20260922-110829-runtime-log-cleanup/AdsAutomationLauncher.exe，旧版全部保留。两份与临时源包 SHA256 均为 73F26E28749DE7C4217486796971857851E19BBD29D93DD0015D346C20B4C6EB。未运行真实配置下的新 EXE。
- 可追溯基线：起始 HEAD 38ac31e、feature/full-runtime-log-txt，工作区干净；昨日三条完整 TXT 实现/交付提交均已记录，没有发现待补记变更。新建本地分支 feature/runtime-log-cleanup；修改前备份 backups/before-log-cleanup-20260922-105841.zip，文档追加前副本及代码修正前副本保存在本轮临时目录。
- GitHub 阻塞：创建任务 Issue 被自动审批拒绝，理由为尚未明确授权向未验证的 GitHub 目的地发送具体项目架构及验收内容；该命令未执行。继续本地开发，没有绕过拒绝创建 Issue、推送或 PR；等待用户授权外部工作流。
- 中间产物：C:/Users/EDY/AppData/Local/Temp/AdsLauncherLogCleanup-20260922-105841，保留隔离 Fixture、27 项断言报告、后台启动诊断、构建和打包输出；按用户规则不永久清理。
- 当前状态：三文件范围实现、归档逻辑隔离验证、最终打包及桌面交付完成；本机 WMI 后台测试和真实服务器链路未验证通过，GitHub 外部流程受阻。

### 2026-09-22 日志归档 GitHub 交付确认完成
- 用户明确确认向项目 GitHub 仓库发送本次变更说明，并创建 Issue、推送和 PR；上一条外部授权阻塞已解除。
- 修改文件：仅追加 project.md；产品源码、配置、依赖及已交付 EXE 均未改变。本轮不重复构建或业务测试。
- 交付结果：功能提交 c478318 已推送至 origin/feature/runtime-log-cleanup；Issue #21：https://github.com/hjt1314/AdsAutomationLauncher/issues/21；草稿 PR #22：https://github.com/hjt1314/AdsAutomationLauncher/pull/22。
- PR 基线为 feature/full-runtime-log-txt，依赖尚未合并的 #20，仅展示本次三文件功能及记录差异。PR 包含完成内容、27 项既有隔离验证、打包结果、已知风险与下一步计划。
- 风险与下一步：本机 WMI 后台启动测试仍未通过，真实服务器链路未验证；保留草稿，待排查启动和状态推进后复审。本次未合并、部署或操作真实服务器。
- 可追溯与验证：追加前工作区干净、HEAD c478318，文档原件已保存到 backups/project-before-cleanup-github-时间戳.md；核对远程仓库归属和前序 PR 状态，避免重复 Issue/PR，未强制推送或改写历史。
- 当前状态：代码、桌面 EXE、Issue 与草稿 PR 已交付；仅追加本轮文档记录并同步至当前分支。

### 2026-09-22 增加历史发布清理与可恢复归档按钮
- 修改时间：2026-09-22 18:11:26 +08:00；用户明确确认四文件方案，仅实现可恢复清理入口，本轮不执行真实服务器清理。
- 修改文件：MainForm.cs、project.md；新增 PublishCleanupForm.cs、Services/RemotePublishCleanupManager.cs。
- 修改原因：用户询问 C:/Web 下四个 .ads-publish 目录是否有用并希望增加清理按钮。核实它们包含发布包、回滚备份、状态及运行日志，禁止直接清空整个目录。
- 入口与操作：主窗体工具栏增加“历史发布清理”。选择服务器/服务后扫描，列表展示批次、最后状态时间、状态、可统计大小与保护原因，支持多选和最多 100 项批量归档。确认弹框显示服务器、目标、选中数量/大小及完整归档路径；后台执行时禁止重复操作和关闭，切换目标、执行结束或断线后使旧预览失效。主窗体在发布/重启进行中、结果待确认或 SQL 待确认时阻止打开清理窗口。
- 实际清理含义：仅把符合规则的历史批次同卷移动到各自 .ads-publish/history-archive/原批次名，文件字节保留、无覆盖、无永久删除。窗口和确认框明确提示同盘归档不释放磁盘空间，预计释放 0 B。需要释放 C 盘空间时仍需另行安排跨盘迁移，本轮未实现跨盘转移。恢复时应先确认无同名目录，再将整个批次移回原父目录；不自动清理归档。
- 保护边界：仅识别启动器规范批次名、请求目标匹配且状态 Succeeded、状态及全部文件均超过服务器 UTC 当前时间前 72 小时未更新的批次。保留最近两次成功发布（重启不挤占备份名额）；失败、未知、缺失/损坏元数据、活动/无效工作 PID、SQL 文件依赖、未知文件、失败恢复目录、未完成/失败/近期日志归档子任务均保留。runtime、runtime-archive、history-archive 与未知根目录不纳入递归扫描或移动。
- 并发和路径：服务端扫描/归档复用 deploy.lock；拒绝目录联接/符号链接、特殊路径及越界；执行重新扫描，并校验预览时的文件清单/长度/写入时间及请求和状态摘要，再以文件共享句柄检查写占用并复核。同卷移动前关闭检查句柄并复核源/目标绝对路径，不覆盖同名归档。保护依赖其它发布客户端遵守既有发布锁，不保证抵御恶意管理员并发替换文件。
- 连接与失败：复用既有 SSH 连接及已确认服务器指纹，不自动信任新主机，不改凭据或配置。脚本压缩后通过编码命令执行，不依赖 WMI 后台启动。断线/超时提示结果待核查，不自动重试；已移动数据可在固定 history-archive 路径核对。逐批返回成功/未归档原因，部分失败不回滚其它已归档批次。
- 验证结果：Windows PowerShell 5.1.22621.4391 下 43 项主验证及 8 项补充断言通过（共 51 项），覆盖真实临时目录移动、恢复及逐文件 SHA256、72 小时边界、最近两次备份、实际活动 PID、SQL/失败/未知保护、预览变化、目录联接、占用文件、发布锁、同名归档、重复/越界选择及部分成功。脚本测试中的初始括号语法问题只影响验证脚本，修正后通过。测试全部使用本轮新建隔离 fixture。
- 窗体验证：最终版本 31 项检查通过，覆盖多选/受保护项/空列表、目标切换失效、运行中禁用和关闭保护、默认与最小窗口布局，并使用实际压缩编码命令在 Windows PowerShell 5.1 执行隔离扫描。两种尺寸截图已目视核对，操作按钮和结果区可见；首轮截图后的修改仅将服务标签改为单行，并让结果/异常保留完整归档路径，已重新构建并复跑 31 项。
- 构建及桌面交付：最终 Release build 0 警告、0 错误；Windows x64 自包含单文件 publish 成功。桌面：C:\Users\EDY\Desktop\AdsAutomationLauncher-20260922-180955.exe；项目副本：D:\AdsAutomationLauncher\releases\20260922-180955-publish-history-cleanup\AdsAutomationLauncher.exe。两份均为新路径，全部旧版保留；大小 122350456 字节，SHA256：5E41D7030D8C3419B5535FB33747585C0F5B4C607DBD5843A094657A0CBBCBAD，与临时源包一致。交付前确认三个源码哈希与打包前清单一致。
- 影响与 Diff 摘要：仅新增清理管理器/窗体及主窗体按钮和阻塞检查，项目日志追加；既有发布/启停/运行日志/SQL 实现、配置、依赖、构建设置不变。严格 UTF-8、替代字符/异常问号及 git diff --check 通过。
- 可追溯基线：起始 HEAD 9471041，feature/runtime-log-cleanup 工作区干净；昨日变更已记录，无待补记项。修改前备份 backups/before-publish-cleanup-20260922-174828.zip；独立分支 feature/publish-history-cleanup，Issue #23：https://github.com/hjt1314/AdsAutomationLauncher/issues/23。PR 以 feature/runtime-log-cleanup 为基线，依赖尚未合并的 #22。
- 验证边界：没有读取真实服务配置运行新版 EXE，没有连接 SSH/SFTP、归档真实服务器文件、执行 SQL 或启停业务服务；保留真实服务器验证边界，不能把隔离检查当成生产验证。
- 中间产物：C:\Users\EDY\AppData\Local\Temp\AdsLauncherPublishCleanup-20260922-174828，含脚本 fixture、验证报告、截图、源码哈希、构建/打包和交付清单，按用户禁止永久删除规则保留。
- 当前状态：四文件功能、隔离验证和桌面版本交付完成，准备提交并建立关联草稿 PR；真实服务器由用户扫描核对后按窗口确认执行归档。
- 最终提交检查补充：修正两个新增源码文件的末尾多余空行后，git diff --cached --check 通过；仅换行变化，业务逻辑未变。使用 package-build-final/package-final 重新 publish 成功，最终 EXE SHA256 与上述桌面/releases 副本完全一致，无需再次复制。最终源码清单位于 source-hashes-final.json，隔离业务检查未因纯换行变化重复执行。
- GitHub 交付结果（2026-09-22）：功能提交 2e9b84f 已推送至 origin/feature/publish-history-cleanup；草稿 PR #24：https://github.com/hjt1314/AdsAutomationLauncher/pull/24，关联 Issue #23，基线 feature/runtime-log-cleanup，依赖 #22。未合并、部署或执行真实服务器清理；桌面版本交付完成。


### 2026-10-15 13:42:06 +08:00 发布手动重试与 SSH 限流有界重连
- 用户确认：保留手动重试按钮，同时增加 30、60、120 秒间隔的自动重连，最多重试 3 次。实现与打包已授权，真实服务器安装/配置/业务发布未授权，本轮未执行。
- 直接原因与边界：此前两条任务均被服务端 Exceeded MaxStartups 拒绝，00:09 尚未构建，00:18 构建退出码 0 并打包 221 文件后连接失败。本轮仅缓解明确握手限流，不认定异常来源已排除。
- 桌面共享源修改：Services/RemotePublishManager.cs；新增 Services/SshStartupRetry.cs。仅发布预检及上传前建连接入重试；每次释放失败 SSH/SFTP 整组连接再等待，每个间隔增加 0～3000 毫秒随机延迟，3 次重试共最多 4 次尝试。支持 SSH.NET 2025.1 ProtocolError 与分行 PacketDump；密码、主机指纹、普通超时/断线及未识别响应不重试。既有连接测试、运行状态、日志、SQL、清理和重启入口不扩大重试范围。
- 网页修改：独立 ads-launcher-frontend-git 下 app/git-panel.tsx、app/dashboard.tsx；新增 tests/publish-retry-ui.mjs。任务记录和失败详情增加手动重试；先重新查询原任务，仅 failed/expired 发布可进入确认，pending/running/succeeded/已移除服务不允许。沿用原发布接口、新 UUID、当前配置/授权/关联/在途任务保护。原任务与日志保留；重新读取原分支的当前提交，变化时显示原/新提交，确认后重新构建发布，不承诺沿用原提交或旧包续传。
- 测试文件：独立 Agent local-agent/SelfTest.cs 接入新增 local-agent/SshStartupRetrySelfTest.cs。相关 project.md 与 local-agent/project.md 仅追加本条。原 Web/Agent 功能、依赖版本、接口契约、数据库结构、密钥、实际配置、系统环境未修改。
- 验证：桌面和 Agent Release build 均 0 警告/0 错误；最终自包含 Agent 359 项自检通过；真实本机回环 TCP + SSH.NET 六项握手分类通过；Chrome/Playwright 合成数据浏览器 24 项通过，覆盖前后端/本地发布、两处入口、原分支、提交变更、旧任务保留、双击幂等、新鲜任务状态校验、未知结果保护、关联变更、导航竞态及手机操作可达性。默认 1366×768 与 390×844 截图已目视核对，无页面横向溢出。
- 构建范围：/launcher 独立服务器最终生产构建 .selfhost-next-20261015053326373（含 TypeScript）及相关 ESLint 通过。直接通用 tsc 命令发现原有 Sites 生成 build/sites-worker.ts 的 ExecutionContext/隐式 any 与 vite.config.ts 引用缺失 .openai/hosting.json；改用项目既有生产构建的聚焦 tsconfig 验证当前独立服务器源码，没有改动 tsconfig 或依赖。
- 追溯：桌面起始 HEAD 103de7c，工作区干净，新分支 feature/publish-startup-retry，Issue #26 https://github.com/hjt1314/AdsAutomationLauncher/issues/26。独立 Web 起始 HEAD 27c2a6d，有既存未提交功能变更，本轮完整保留；新分支 feature/publish-retry，无 GitHub remote，不向不对应仓库提交网页源码。开始副本、原 Web dirty patch/status、每文件本轮 Diff、源码 SHA、报告、截图及打包输出保留在 C:/Users/EDY/.codex/visualizations/2026/10/15/01a13dec-9417-7ff1-acd0-bfd0d141d901/publish-retry-20261015，没有永久清理。
- 当前状态：本机实现、验证、Web＋Agent 更新包准备完成；未安装服务器、未重启真实组件、未调整 sshd/账号/安全组、未重发任何业务发布。此次连接重试不保证服务端限流原因已消除。桌面共享源 GitHub 交付结果另行追加。

- 最终更新包：C:\Users\EDY\.codex\visualizations\2026\10\15\01a13dec-9417-7ff1-acd0-bfd0d141d901\publish-retry-20261015\AdsLauncher-PublishRetry-20261015.zip，72504401 字节，3351 文件，SHA256 8ff1adadcf9f0a47c117fd99c049eb06e47e9b95bd339c43eaa52547ac7a6711。包含 Web、最终自包含 Agent、依赖许可、使用说明、verification.json 与逐文件 SHA256SUMS；ZIP CRC 与每个实际解压流 SHA 均通过。无运行配置/数据库/DPAPI/密钥，旧版本与所有失败验证夹具保留；服务器安装仍需另行确认。

- GitHub 交付核验：桌面共享源功能提交 f3ca6230eb97110757dfbd5a0907ec0da42b8dc3 已推送 origin/feature/publish-startup-retry；草稿 PR #27 https://github.com/hjt1314/AdsAutomationLauncher/pull/27，关联 Issue #26，基线 main=103de7c。PR 三文件为 RemotePublishManager.cs、SshStartupRetry.cs、project.md，87 行新增/5 行移除，未合并。独立网页源码无 remote，仅保留本轮差异与交付包；13 个既存 Web Diff 段已逐项核对完全未变。此补充仅文档记录，不改已验证程序或 ZIP。


### 2026-10-15 18:04:11 +08:00 固定 main 的后端一键发布与增量 SQL 升级
- 用户授权：已先说明文件范围及实施方案，用户明确确认；只发布本次变更影响的后端服务，包含共享库传递依赖。运行分支固定 main，比较提交 SHA，原有发布入口保留。
- 功能摘要：生成不可变计划，按环境/仓库/服务目标保存成功基线；同版本与首次发布需确认。完整扫描 SQL，增量与仅扫描脚本由 main 内清单明确登记。所有构建和程序配置备份完成后，核对并备份固定 SQL 实例/数据库，再顺序升级和发布。无增量也预检并备份数据库。每个服务可独立重试，发布失败重用原包，构建失败只重建失败项。启动请求发出前持久记录服务器目录；Pending 只查原请求，不重放业务动作。
- 数据库与兼容：服务器自带 ADO.NET，凭据只在服务器 SQL 配置读取；迁移与其成功记录同事务，已提交增量不自动回滚。发布台 SQLite 新增 0007 和三个发布批次/重试/成功版本表；目标业务库仅在真正执行增量时才建立 __AdsLauncherMigrations。需停采集、破坏性或未登记 SQL 会阻断自动流程，不能提前宣称支持。
- 备份实测修正：真实隔离文件系统复现程序含同名 release-backup-manifest.json 时的清单冲突；改为 files 子目录保存程序字节，元数据独立。最终 12 项实测通过，覆盖同名文件/嵌套文件字节、占用、联接点、租约归属及可恢复归档。全部旧候选、失败夹具和备份保留，未永久清理。
- 验证：最终桌面 Release 0 警告/0 错误；最终 Windows x64 自包含 Agent 392 项自检；后端真实路由与 SQLite 隔离协议 60 项、原 Git 协议 221 项；真实 Windows PowerShell 解析/SQL 契约 23 项，真实执行器配模拟 ADO.NET 10 项；Chrome 新面板 15 项及原 Dashboard 发布重试 24 项。1366×768 与 390×844 截图已检查；生产 Web 构建 .selfhost-next-20261015095427727、TypeScript 与聚焦 ESLint 通过。通用 HTTPS 协议入口因未配置隔离 URL/CA 被自身保护拒绝启动，未关闭 TLS，也未改向生产环境。
- 验证边界：未连接真实 SSH/SQL Server，未执行业务 SQL、安装服务器、启停真实服务或恢复业务数据库；模拟事务不等于真实数据库语法/权限验证。实验账号、实际库名、独立备份目录及恢复到新测试库的演练仍需一次性核实。
- 交付：C:\Users\EDY\.codex\visualizations\2026\10\15\01a13dec-9417-7ff1-acd0-bfd0d141d901\backend-release-20261015-1705\AdsLauncher-BackendRelease-20261015-v2.zip；72939069 字节，3385 文件，SHA256 1923d148519fc6d598399aa0e4dfaddfd5c6601380223cc6bbbf59391be2f7c7。包含 Web、最终 Agent、24 份本轮源码/测试/说明、许可、使用说明与验证清单；ZIP CRC 和每条解压流 SHA256 均已核对。不含运行配置、数据库、密钥或 DPAPI；旧版和失败候选保留。首个候选仅因依赖文件早于 1980 的 ZIP 时间戳被中止，新候选只规范归档元数据，未改原文件时间或字节。
- 追溯与影响：共享启动器从 d4ff855、干净工作区建立 feature/backend-one-click-release，Issue #28 https://github.com/hjt1314/AdsAutomationLauncher/issues/28，依赖 PR #27；独立 Web HEAD 27c2a6d，已有未提交内容完整保留，同名独立分支无 remote，不向启动器混入网页源码。修改前副本、原 dirty patch/status、逐文件差异、报告和中间产物位于 C:\Users\EDY\.codex\visualizations\2026\10\15\01a13dec-9417-7ff1-acd0-bfd0d141d901\backend-release-20261015-1705。不改实际配置、依赖版本、构建脚本或系统环境。
- 当前状态：实现、本机验证和更新包已完成；服务器尚未升级。Web/Agent 要一起升级，并在实际 Agent state-dir 登记 backend-release.json 与服务器独立 SQL 配置，完成实验演练后才可验收独立发布。共享模块准备按 Issue #28 提交草稿 PR，最终 GitHub 结果另行追加。
- 本仓库修改文件：Services/RemotePublishManager.cs、Services/RemoteDatabaseUpgradeManager.cs、Services/RemoteDatabaseUpgradeScript.cs、project.md；Web/Agent 完整文件清单在独立项目记录及 changes.md，二者共 27 份文件（含三份仅追加项目记录）。

- GitHub 交付补充（2026-10-15 18:08:32 +08:00）：共享模块功能提交 5d942de099831013e9709405062b070216da853c 已推送 origin/feature/backend-one-click-release；草稿 PR #29 https://github.com/hjt1314/AdsAutomationLauncher/pull/29，关联 Issue #28，基线 feature/publish-startup-retry，依赖 #27，未合并。PR 包含三个共享 C# 文件和追加项目记录；独立 Web/Agent 无 remote，源码随 V2 更新包交付。原有未提交内容保留。
- 最终补验：Windows PowerShell 5.1 实际驱动配模拟 ADO.NET 复跑 10 项通过，另加 1 项确认无迁移仍备份并 VERIFYONLY、不创建迁移历史、不执行增量。夹具 AdsBackendSqlDriver-9534a59558cc4358bbcf3db35763093c；没有真实数据库连接。此补充只追加项目记录，已验证程序和 V2 ZIP 未改。实际服务器安装、SQL 配置和发布/恢复演练仍待核实后执行。

### 2026-10-16 17:52:56 +08:00 Agent 构建副本和历史文件保留管理
- 用户确认：构建独立包完成后删除下载源码和依赖；已结束任务历史发布包、程序回滚备份和已退出进程日志保留 48 小时，本次明确允许限定范围永久删除。实现文件范围已说明并得到“确认”；不扩大至数据库、配置、密钥、状态或当前运行程序。
- 修改文件：共享 Services/LocalBuildManager.cs、RemotePublishManager.cs、RemotePublishCleanupManager.cs、RemoteRuntimeLogCleanup.cs；独立 Agent 的 AgentRunner.cs、GitSource.cs、BackendReleaseRunner.cs、JobJournal.cs、SelfTest.cs、BackendReleaseSelfTest.cs、README.md，新增 AgentArtifactRetention.cs、AgentArtifactRetentionSelfTest.cs；三个 project.md 仅追加追溯记录。
- 行为：校验 ZIP 全部条目和哈希、释放构建锁后删除本任务 source/source.zip、源码依赖和受控临时构建目录；多服务先保留全部独立包和必要 SQL，再清理共享源码。后端重试重新下载原固定 SHA，不重复成功 SQL。成功发布可移除不再依赖的远端 payload。
- 保留期：空闲约每 10 分钟清理；新记录从真实任务结束起计 48 小时，旧记录首次安全观察后等待完整 48 小时。远端只清当前配置实际使用的目标、明确结束批次和已确认恢复的失败数据。日志从首次确认进程已退出且停止写入起至少 48 小时；活跃、Pending、文件占用、路径链接及未知内容保护，清理错误不改变业务结果。保留收据、计划、状态快照、SQLite/WAL/SHM、配置与密钥；桌面原 72 小时可恢复归档保持。
- 验收：最终自包含 win-x64 Agent 2026.10.16.1 实际执行 568 项自检通过，含真实前端/后端构建后删除源码、解压保留包并运行后端程序。PowerShell 5.1 真实目录 43 项、构建/回调/长 stdin 17 项通过；48h边界、旧记录、运行/Pending、链接/占用、状态持久化、原SHA重试、不重放SQL、超过1000批次及停机保护均覆盖。独立交叉审查无新增确定问题。服务器只读 SSH stdin 中文与长输入验证通过。
- 编译基线：独立 Agent 的既有 V5/manual-sql 代码依赖匹配共享源码；使用 backend-release-pathfix 工作树 Models/Services 的独立副本，加本轮四个共享文件，通过 LauncherSourceRoot 显式指定。未修改旧工作树或默认构建配置，未以缺少 V5 SQL 重载的旧 D 目录源码替代。Agent EXE SHA256=D82368374F8A31DD3818B73107FEB50E466D495683560BE41E7BACAF7F20743B。
- Git与交付：feature/agent-artifact-retention，Issue #38 https://github.com/hjt1314/AdsAutomationLauncher/issues/38。保留全部原有未提交工作；独立 Agent 无 remote，本轮差异与完整编译源码随 delivery 交付。配套 Web 沿用 V5 的 /launcher 构建并逐文件校验，不以原服务器旧 Web 假定兼容；不适用 localhost 根路径专用 TestAgent。
- 服务器边界：只读发现 63 个源码任务目录（59 succeeded、3 failed、1 Pending）；未完成精确递归容量统计。旧 Web构建、安装升级备份、pnpm工具、当前运行 node_modules 和站点哈希资源未按年龄删除。尚未安装新版、重启生产进程、执行真实清理或发布/SQL；没有宣称已释放服务器空间。真实账户权限、配置、首次清理与生产恢复流程仍待目标环境验收。
- 可追溯与恢复：14 份修改前原件及哈希位于 C:\Users\EDY\.codex\visualizations\2026\10\16\01a143ec-669b-7e53-bc9a-931be3239761\before-retention，验证夹具和报告保留。delivery 含 Agent、字节一致 V5 Web、源码、聚焦diff、SHA256清单和说明；旧包全部保留。程序可用旧包回退，但已超过48h永久删除的数据无法靠程序回退恢复。

- 最终清理更新包（2026-10-16 17:54:19 +08:00）：C:\Users\EDY\.codex\visualizations\2026\10\16\01a143ec-669b-7e53-bc9a-931be3239761\AdsLauncher-AgentRetention-launcher-20261016-v1-r1.zip，75269810 字节，SHA256=51624c3ee30cdff4c44e7b5f0c20de459b8664a38ec0af12b1a2c1e67dbcf07f。全部 3432 个 ZIP 文件的解压流 SHA256 与逐文件清单一致，无运行配置/数据库/密钥。聚焦 patch 已在14份修改前原件副本实际应用，连同2个新文件逐项内容核对通过（git apply --ignore-space-change，兼容原换行）；Agent 568、文件系统43、构建/stdin17项通过。包内文档为打包时快照，之后仅追加本条；未改包内容，未部署或清理服务器。

- GitHub结果（2026-10-16 17:54:48 +08:00）：共享代码提交 ff7f7aa58b9690ba193cf3bb995a3704614e5766、交付记录 df3c9c9c1b2d3fbe0e1362cbbed5ff8683d4d8e4 已推送 feature/agent-artifact-retention；草稿 PR #39 https://github.com/hjt1314/AdsAutomationLauncher/pull/39，基线 feature/backend-one-click-release，关联 Issue #38。PR头、远程分支与本地HEAD已核对一致，未合并；Agent完整源码与聚焦差异随包交付，未将无remote独立仓库既有dirty改动混入共享PR。服务器仍未更新或清理。


### 2026-10-16T18:58:34+08:00 Launcher 内存优化与临时源码可恢复归档
- 用户授权：用户确认“按这个实行”，按已说明方案完成实现、隔离验收与更新包；本轮未获生产安装/业务发布授权，不连接或修改真实服务器。
- 追溯：Issue #46，独立 feature/launcher-memory-budget 工作树；起始 e6a0a328b6f8a02c582026e6e956b007297c2a21。实际 Web/Agent 以已部署 ManualRelease 完整源码为基础，共享代码使用该版本匹配源；保留原目录已有修改，不混入未安装的自动永久清理。
- 文件：共享 Services/LocalBuildManager.cs、Services/RemotePublishManager.cs；独立 Web 的 app/git-panel.tsx、app/api/overview/route.ts、lib/agent-store.ts；Agent 的 AgentRunner.cs、BackendReleaseRunner.cs、GitSource.cs、JobJournal.cs，新增 BuildWorkspaceArchive.cs；相关 SelfTest、JournalMemorySelfTest、BuildWorkspaceArchiveSelfTest、sqlite 和浏览器检查；项目记录仅追加。产品源码和精确差异在本任务 memory-optimization/source-manifest.json 与 changes.patch，完整匹配源码随更新包提供。
- 内容：ZIP 流式哈希；构建日志仅保留64KiB/1024条内存尾部，完整文件保存在运行账号LocalAppData/AdsAutomationLauncher/BuildLogs；长行分块读取。构建单节点、禁持久编译服务器，开始前可用内存至少max(2GiB,物理内存25%)，不足最多等2分钟，预算计入构建超时。此检查不是运行中硬限制。
- 历史：活动/Pending保持驻留，终态详情缓存最多20条；ACK追加落盘后释放日志，历史按需读取，旧完整收据保留、重启防重复执行。工作台轮询只取摘要/步骤，打开单任务再加载完整日志。
- 源码：每个新任务含后端失败重试重新全量下载原固定SHA；同批次共享本次下载。独立包校验且SQL输入固定后，同卷移动本次源码及受控中间产物到可恢复归档，不永久删除，不碰运行程序、数据库、配置、密钥或收据；成功SQL不重跑。归档失败保留原件且不改变发布结果。
- 验收：最终Agent自包含Release编译成功，自检684项；SQLite129、主动解除120、手动SQL72、后端94、Chrome33、实际编译Web包HTTP38项通过。两轮实际.NET/Node最小项目构建/打包/归档/使用产物12项通过，已观察子进程均退出。日志/超时/准入29项通过。相同73条历史夹具托管留存12485992到1285296字节（约下降89.7%）；不作为真实服务器RSS或业务构建峰值。
- 交付：更新包定位本任务 memory-optimization，Web路径/launcher、Agent保留manual-sql-v1/publish-release-v1。完整备份、失败夹具及验证产物保留，未永久清理；最终ZIP哈希在后续交付记录。
- 当前状态与影响：影响构建调度/日志内存、历史任务读取及源码存放；原业务SQL、发布/恢复规则和运行配置不变。尚未在D:\AdsLauncherServer安装，真实业务构建峰值、目标账户权限、在线发布和系统重启验收未完成。

### 2026-10-16 19:24:31 +08:00 内存优化部署前定点结束卡住任务
- 用户补充授权“部署把正在发布得设置为失败”。现场仅一条活动Git发布：a419663c-e3bc-4a27-b89d-84e03309f695，Ads.Api - ecs2-dev。原Worker PID12636已退出、原任务目录无status.json，业务API PID16716/创建时间未变，未把缺失结果视为发布成功。
- 原Administrator通过本机控制管道drain暂停领取，完整备份SQLite、目标行及原收据至D:\.AdsLauncherMemory-20261016-01a14451\recovery-backup，再核对PID/路径/创建时间停止旧Agent11872；追加sequence8失败收据并定点更新任务，原日志/收据前缀保留，其余139条任务完整行SHA256仍为632918814c6fb35c6a9462350f01a3b2cc6730979cdcf88fa6b7156f23a36a76。
- 19:13:40现场回执：任务failed、活动队列为空；原Web/业务API/Nginx继续运行，没有自动重发或执行业务SQL。
- 部署完整包已本地验证：336377055字节、SHA256=73d9675b30b44c351f0381d15d6f4ea520d57c933da41fe25ae9ebeb7ed96fd5。仅传输6214951字节差量，服务器按新清单组装52883份Web/Agent文件；当前在逐文件校验，尚未替换运行程序。
- 服务器暂存D:\.AdsLauncherMemory-20261016-01a14451；本地deployment目录保留脚本/差量/回执。顺序单文件校验较慢，改为8路有界文件哈希；旧准备助手均已停止，原文件与失败/中间证据保留。最终部署验收另行追加。
### 2026-10-16 19:45:38 +08:00 内存优化版本服务器部署完成
- 用户授权：部署内存优化版本，并将唯一卡住的发布任务设为失败；之后要求加快部署。目标仍为 47.242.21.57 的 D:\AdsLauncherServer，入口 https://yonw.club/launcher，原 Administrator 账户，APP_BASE_PATH=/launcher、端口18080。
- 交付：完整包336377055字节，SHA256=73d9675b30b44c351f0381d15d6f4ea520d57c933da41fe25ae9ebeb7ed96fd5；传输6214951字节差量并复用原安装文件，在切换前已逐项验证52883个Web/Agent文件。新Agent DLL SHA256=C74145F66F0E48D7E32E4493D2E4101ED4872C853B6C118467E2FA06B9EEBC3A；EXE SHA256=6941CE02F795D00F7FD6C3787ED69849928BA1983C548B94632A6B5EC4544FA2。
- 数据与恢复：13809个data文件复制至D:\.AdsLauncherMemory-20261016-01a14451\backup\data，Robocopy零失败；完整相对文件集合与长度比较完成。逐文件SHA先串行后8路，仍受小文件I/O限制，按加速要求在未切换程序的检查点安全停止校验助手，改为再次验证源与备份中的关键配置/密钥哈希、两份SQLite完整性及全部140条任务的完整行哈希后继续。整份数据备份的逐文件SHA未完成，不宣称全面备份哈希验收通过。旧web/agent同卷保存在backup，原data未替换、未永久删除。
- 启动验收：19:45:38现场部署状态complete，46项服务器检查全部通过。包括实际程序哈希、原配置与Nginx主配置、九项既有迁移、SQLite完整性/外键、140条原任务含日志/输出完整行、D盘Host/后端/Agent唯一进程、原Agent ID及六项能力、真实TLS登录页与实际CSS/JS、匿名API鉴权。没有新增业务验收任务。
- 任务与运行：a419663c-e3bc-4a27-b89d-84e03309f695保持failed，原日志与收据保留，不自动重试。原Agent ID仍为server-8464465b109e4ecca11cffbc2b70aa68，心跳新鲜、无写入阻断，验收通过后通过控制管道恢复接单；原业务API PID16716与Nginx PID4572的路径和创建时间不变，未重启业务服务。
- 浏览器验收：真实Chrome在1366x768和390x844检查登录页，输入框与按钮完整、无横向溢出；仅出现预期未登录会话401，无页面JavaScript异常。截图与记录在本任务memory-optimization/deployment/browser，初次测试脚本的Windows参数引用错误单独保留，修正后实际浏览器检查通过。
- 范围与限制：仅替换服务器web/agent程序，沿用runtime/scripts和运行配置；当前由AdsLauncher.MemoryWeb.20261016.01a14451任务运行，无开机触发器。未执行真实业务发布或SQL、未登录执行业务操作、未验证操作系统重启或实际业务构建峰值；内存准入不是运行中硬上限。已实现流式哈希、日志上限、历史按需加载和源码可恢复归档，不能以本地89.7%夹具结果宣称线上RSS同幅下降。
- Git与追溯：Issue #46、feature/launcher-memory-budget、草稿PR #48。仓库本轮部署Diff仅追加project.md；完整匹配源码、聚焦差异、脚本、原始失败记录和最终verification.json均保留在本地任务目录及服务器D:\.AdsLauncherMemory-20261016-01a14451。回退前先暂停接单并保存当前data，只恢复程序；旧Agent重试新版本归档过的批次前需恢复对应源码。
- 现场收尾补充：最终Host PID10156、后端PID15048、Agent PID10996；140条任务完整行SHA256=f470595feec6d720a10f1aaa40cb72f6b414004c3e690fad42093cf9e4937a0f，验收新增任务0。9个本轮临时计划任务已通过原生schtasks禁用，当前MemoryWeb运行任务保留；Agent空闲工作集88520KiB（约86.4MiB），仅单次快照，不代表构建峰值。完整服务器回执已取回deployment/server-final-receipt.json，程序与数据备份保留。SSH PowerShell辅助查询曾超时，最终以原生读取的JSON与退出码0的禁用回执核验，未把超时当成安装失败。

### 2026-10-16 20:50:04 +08:00 取消构建前物理内存门槛并交付 Agent 更新包
- 用户授权：本会话确认取消物理内存限制，并回复“确定”确认 LocalBuildManager.cs、对应构建验证程序和 project.md 的范围；授权仅本地修改、打包和验收，本轮未更新服务器、未重试真实发布或 SQL。
- 修改文件：当前部署版本对应工作树 Services/LocalBuildManager.cs；配套 bounded-build/tests/Program.cs；本文件。主目录既有 project.md 未提交记录保留，只追加本条。
- 直接原因：现场失败任务 2d83b2ad-62d6-45a2-8904-418c255f3676 在 19:48 可用物理内存 2294 MiB，低于规则要求 4095 MiB；等待 120 秒后失败，尚未开始构建或上传。
- 修改与影响：移除前后端两处内存准入调用及其专属 Windows 查询/等待实现，共删除产品代码 54 行；不再依据空闲 2 GiB/总内存 25% 阻止构建。保留 64 KiB/1024 条日志尾部、完整日志落盘、单节点与禁持久编译服务器、19 分 30 秒构建超时、构建失败阻止上传及前端失败恢复。public API、配置、依赖、数据库及业务发布规则未改变。验证程序移除六项旧门槛测试，其余23项保留。
- 源码与编译：基线 61097e937565d448875053320c2489eaa450df13，独立分支 fix/remove-build-memory-gate，Issue #51 https://github.com/hjt1314/AdsAutomationLauncher/issues/51。首次直接使用 Git 工作树全量共享代码编译时发现既有 SQL Execute 重载与已部署 Agent 不匹配，未改 SQL 代码；最终以之前实际交付包中的配套共享/Agent源码重建，只套用本次 LocalBuildManager.cs，逐文件比对确认唯一产品源码差异。原件、失败日志、匹配编译源及精确差异均保留。
- 实际验收：最终自包含 Windows x64 Agent 编译成功，684 项离线自检通过；23 项实际构建/日志/超时/前端失败恢复检查通过；最终 DLL 两轮真实 .NET/Node 构建、打包、可恢复归档及产物使用共12项通过，观察到的构建子进程均退出。最终 DLL 无 WaitForBuildMemory/NativeMemoryStatus，日志上限与超时常量核对通过。独立复核未发现遗漏的物理内存拦截。
- 最终包：C:\Users\EDY\.codex\visualizations\2026\10\16\01a144aa-2b21-7721-9175-8f66d091266f\remove-memory-gate\AdsLauncher-Agent-NoMemoryGate-20261016.zip，54506250 字节，SHA256=a121e311eec536e96d03344098a0ecbfbf24c49f876a6305b4351b1375e58bbb。1104 个文件全部解压流哈希/CRC通过；从最终ZIP提取Agent后再次684项自检通过，DLL哈希06800AF4AB63E771FEF4EAC06D48285D2A7B45CF48E0DCCEE03EC466F7EA43A3。
- 交付与恢复：仅提供 Agent、匹配源码、验证记录、许可证与使用说明，无自动安装或清理脚本。将来目标为 57 的 D:\AdsLauncherServer\agent，沿用原账户与data/配置/SQLite/密钥/状态。更新前应等待队列空闲、暂停接单并保留完整备份；回退只恢复程序，保留当前数据及任务收据。Web/runtime/scripts无需变动。
- 验收边界与当前状态：本地实现和最终包验收完成；尚未在57服务器安装、验证低物理内存下的业务构建或执行真实发布/SQL，线上仍是旧门槛。全部本轮验证产物及原件保留在上述 remove-memory-gate 目录及相关日志目录，没有永久删除。
- GitHub交付：功能提交 ac4927d1ff293efe7cb1e23eff8a71853eb95758 已推送 fix/remove-build-memory-gate，草稿 PR #52 https://github.com/hjt1314/AdsAutomationLauncher/pull/52，基线 feature/launcher-memory-budget，关联 Issue #51；远端分支与 PR 头已核对一致。未合并、未更新服务器。

### 2026-10-16 21:29:22 +08:00 57 服务器取消内存门槛 Agent 更新完成
- 用户明确授权“直接更新上去”，执行目标为47.242.21.57的D:\AdsLauncherServer\agent。沿用原Administrator和D:\AdsLauncherServer\data\agent-state；Web/runtime/scripts、业务API及Nginx未替换或重启，运行配置、依赖和数据库结构未变。
- 交付与实际变更：沿用上述最终ZIP（SHA256 a121e311eec536e96d03344098a0ecbfbf24c49f876a6305b4351b1375e58bbb），仅DLL和PDB字节变化；275个Agent文件完整匹配新清单后可恢复切换整个agent目录。最终DLL SHA256=06800af4ab63e771fef4eac06d48285d2a7b45cf48e0dccee03ec466f7ea43a3，进程PID14452，创建时间2026-10-16T13:27:50.8084578Z。
- 停机与恢复边界：先确认无queued/running/pending任务，通过控制管道drain和stop正常退出旧Agent，不强杀业务进程；新Agent通过原账户--server-check，以独立触发器为空的NoMemoryGateAgentV3计划任务运行原run-component.ps1 -Component agent。验收前保持暂停，验收后resume并将本次启动脚本改为默认接单。四个已完成/旧尝试临时任务已禁用，没有添加系统重启触发器。
- 备份：D:\.AdsLauncherNoMemoryGate-20261016-01a144aa-v3\backup，保留完整旧agent目录、SQLite一致性快照、配置、凭据/密钥、Agent收据/状态及日志共200份关键数据文件和哈希清单；SQLite integrity_check及143条任务完整行哈希通过。git-sources、build-workspace-archive、tools、update-backups及update-stage保持原地不动，未纳入本次关键状态副本，不宣称整份data全量备份。回退只能恢复程序并沿用当前data/状态，不能覆盖任务收据。
- 实际服务器验收：在可用物理内存2395.10MiB（约2.34GiB，低于原4095MiB门槛）时，使用最终已安装DLL完成两轮.NET/Node小项目构建、打包、可恢复归档及产物使用，共12项通过。143条任务完整行SHA256=de1c14db906930ddbc46e06c93d09504f9656804f1a6ed5bf10b76c2ee47c749，保持不变。新心跳、原Agent ID、六项能力、无写入阻断、accepting=true、pending=false及空活动队列核验通过；登录页HTTP200。
- 首次尝试及修正：第一次服务器12项功能已经通过，但旧验收宿主在自身退出前把其conhost.exe算作残留，触发保护回退。保留原失败、旧程序和全部回执；第二次只修正外围验收时机，不改产品DLL。仅对该特定终检异常，要求两轮各6项、最终DLL哈希匹配，并在宿主真正退出后逐一按PID和创建时间检查全部19个观察子进程。最终19项均已退出，宿主不存在，补充回执通过；没有将其它异常或真实残留当成功。
- 进程边界：Web Host PID10156、Web后端PID15048、业务API PID16716、Nginx PID4572的路径与创建时间前后完全一致。没有重试用户真实发布、执行真实业务SQL或修改原任务状态；本轮验证仅使用隔离小项目，不代表真实大项目的峰值内存验收；系统重启未验证。
- 追溯：本地deployment/completion-proof.json已取回服务器最终回执，服务器证据位于D:\.AdsLauncherNoMemoryGate-20261016-01a144aa-v3，包含prepared/status/completion、原始失败和supplemental-validation。前两次准备/回退目录和本轮文件均保留，无永久删除。关联Issue #51、PR #52；本次仓库Diff仅追加部署记录，产品源码与已验收包未再次修改。

### 2026-10-16T22:33:42+08:00 发布主流程解除归档阻塞并增加主动终止
- 用户授权：明确要求本版暂不做增量比对、更新到57，并确认新增取消范围和按计划更新。取消按钮针对发布任务，不用于停止正常业务服务；本次授权不自动终止此前真实发布。原任务41d0c9de-1185-4061-aa0d-63c2b8452573已于22:01自然成功，没有人为改写其状态。
- 依据：原前端构建21:43打包完成，同步源码归档遍历约4.1万个依赖文件后才开始SFTP/SSH，22:01完成发布。新流程打包后直接上传，仍全量下载固定最新SHA、完整构建和发布，不增加版本文件增量比较。
- 源码边界：沿用实际NoMemoryGate Agent及匹配Web源码。工作树fix/publish-flow-cancel基于781a81af；Issue #53。桌面仓库RemotePublishManager含未部署自动清理变更，本次没有用它覆盖线上匹配源。23个产品/测试文件的清单、前后SHA256和完整补丁位于deliveries/publish-flow-20261016，最终ZIP包含完整source。原主目录已有project.md修改保持不动。
- 修改：Web新增取消路由与发布/历史操作入口；独立心跳控制返回取消请求，排队取消原子结束、执行中先持久化意图。Agent按任务传递取消令牌，Windows JobObject确认整个构建进程组退出；远端按独立批次key合作终止并恢复，确认退出才写failed/cancelled，不明确继续pending。自然完成与取消竞争保持原终态；取消待确认后手动解除的同步兼容已补验。
- 发布后维护：归档及后端租约清理进入持久化串行空闲队列，仅处理已终态任务；租约优先、校验原配置revision及releaseId。半写请求隔离不拖住后续队列，停机最多等待维护5秒，未确认结果保留请求；不改原发布结果。所有构建包、日志、备份及失败夹具可恢复保留，无永久清理。
- 验收：Release编译0错误0警告；原离线684项；最终ZIP提取Agent发布流程37项；最终后台维护21项；两轮真实.NET/Node构建/打包/归档/产物12项。Web真实取消路由SQLite112、原解除120、SQLite129、Chrome取消21/旧重试24、最终/launcher包HTTP62项。类型/ESLint和实际Web构建通过。
- 实际网络：使用最终DLL 792f9c804cbad1e631e5b7612e1e335310656c1a1b59743a280bc236f2a6d865，在57全新C:/Web/.LauncherPublishFlowFixture-d43062d07766429d9bd8c9c9c18ad1ab测试SFTP上传中取消、SSH执行中取消及取消后完整发布；三阶段通过，产物SHA256一致。未触碰业务目标、未新增真实业务发布任务或SQL。
- 包：AdsLauncher-PublishFlow-Cancel-20261016.zip，339165608字节，SHA256 aca66dd31f7912301fc0f72085c9cc1ce3528c045d4c7678f810d7f89494533f；53951文件，52887个Web/Agent负载文件，全部ZIP解压流哈希和CRC通过。源码补丁+1868/-143行；新增仅验收与可复现交付文档。配置、依赖和数据库迁移未变。
- 当前状态：服务器包已上传并在D:/.AdsLauncherPublishFlow-20261016-90a89e暂存展开；尚未在本条记录时完成切换。部署脚本要求数据库和Agent双重空闲、正常stop、关键状态/SQLite备份与旧Web/Agent同卷保留，再验证原账户与两轮同SQLite启动。最终现场结果另行追加。实际业务大负载和操作系统重启未验收。

### 2026-10-16T23:21:14+08:00 57服务器发布流程与主动终止版本更新完成
- 用户授权与范围：沿用本轮确认，更新47.242.21.57的D:\AdsLauncherServer\web及agent。原Administrator、/launcher、nginx 127.0.0.1:18080、SQLite及Agent状态目录保持一致。未自动终止旧真实发布，原41d0c9de-1185-4061-aa0d-63c2b8452573已自然成功。
- 最终交付：339165608字节完整包，SHA256 aca66dd31f7912301fc0f72085c9cc1ce3528c045d4c7678f810d7f89494533f；已安装Agent DLL SHA256 792f9c804cbad1e631e5b7612e1e335310656c1a1b59743a280bc236f2a6d865。实际程序与最终包一致，新增publish-cancel-v1，共7项能力。
- 安装过程：首轮系统解压600秒超时，尚未停机或切换；保留partial后采用8路有界续装。逐文件强制刷盘版偏慢，核验未有update-status/backup且距离展开完成仍超过1000文件后，仅停止精确安装助手PID6300，再用正常流关闭及全量内容校验版本续装。53953项全部通过后，PowerShell 5.1按CP936读取无BOM脚本使中文注释吞掉后续Node命令，入口返回空退出码；程序尚未被替换，改为纯ASCII独立入口启动冻结安装器，没有重做解压。原文件、两版尝试及失败证据保留，无永久删除。后续完整校验全部52887个Web/Agent文件，再进行正常停止、备份及同卷目录切换；没有在业务发布中启用增量比较。
- 备份与恢复：D:\.AdsLauncherPublishFlow-20261016-90a89e\backup保留完整旧web/agent和207份关键状态文件、配置及SQLite一致性副本。原data未替换；git-sources、build-workspace-archive、packages、tools、update-backups/update-stage保持原地，不宣称整份data全量备份。回退须先空闲/暂停，保存当前状态，只恢复旧程序并沿用当前数据，不能覆盖任务收据。
- 安装预检修正：全部52887个文件SHA通过后，旧检查将Agent14452的系统控制台子进程18880误作活动发布任务，停止在切换前。实际核对其为C:\Windows\system32\conhost.exe且创建于Agent后195毫秒；V4仅将名称、系统路径、直接父Agent及启动时间窗同时匹配的控制台分开记录，其余所有子进程仍阻止切换。复用刚完成的完整SHA回执，重新核对全文件集合/长度及核心SHA，并重哈希原校验开始后改动的文件；原失败日志原样移入install-v3，无再次展开或修改产品代码。
- 服务器实际验收：最终安装Agent发布流程37项、后台维护21项、两轮.NET/Node构建/打包/归档12项通过。相同SQLite的两轮实际启动检查分别47、47项通过，包含原账户、最终程序哈希、编译的/launcher取消路由、READY、TLS登录与真实JS/CSS、匿名API拒绝、心跳及7项能力。最终accepting=true、activeJob为空、pending=false、storageFailed=false。
- 历史终态预检修正：V4将8条历史expired记录误列为活动任务，未进入暂停/切换。源码确认expired仅由排队任务超过接收期限产生，属于未执行终态；V5只修正外围检查，将succeeded/failed/expired视为终态，queued/running/pending及NULL/未知状态继续阻断，9项实际SQLite状态检查通过。原144条任务一行未改，原失败回执保留在install-v4；最终产品包未改动。ZIP共53953项，其中53951项内容文件及2项元数据，澄清前条内容文件计数。
- SQLite备份修正与恢复验证：V5在校验备份数据库时生成了备份侧launcher.sqlite-shm，随后误与源库临时共享内存做字节比较，触发失败，尚未切换程序。自动恢复旧程序及接单成功；再次实查144条任务完整行哈希不变、原核心哈希匹配、业务API/Nginx原PID与创建时间不变。V6仅在外围备份清单中排除精确根目录SQLite临时WAL/SHM文件，仍保留这些文件和主库完整性/外键/行哈希验证；实际WAL夹具验收后重试。V5失败备份、原计划、before/status/events保留于install-v5，V6计划覆盖当前恢复入口，各新启动入口采用独立前缀。
- 数据与进程：144条原任务完整行SHA256=5f35aa0aee13e67892e398f7abdd13e782502599013df4b6d9c9073544c4e0a0，原迁移及SQLite完整性/外键检查通过，未写入业务任务。原业务API PID16716、Nginx主PID4572及worker PID16636的路径与创建时间不变。最终Launcher进程信息见server-verification.json；当前入口任务AdsLauncher.PublishFlow.AdsLauncherPublishFlow-20261016-90a89e.v6-web-round-2，原Launcher入口、临时恢复入口及第一轮验证入口已禁用，未新增开机触发器。
- 仓库追溯：Issue #53，PR #55 https://github.com/hjt1314/AdsAutomationLauncher/pull/55，分支fix/publish-flow-cancel，功能提交36c23972111ff3f2f451a642e6f3cc24ccb6b8c9。本轮仓库增加现场回执与本追加记录，完整文件清单/补丁在deliveries/publish-flow-20261016，原主目录未提交改动保持不动。
- 验收边界：真实SSH/SFTP隔离目录上传取消、远程执行取消、取消后完整重发三阶段通过。未触发真实业务发布或SQL，未验证操作系统重启、真实大项目峰值负载及生产登录后人为点击；对应按钮与API在独立真实浏览器/SQLite中验收通过。通用全工作区tsc既有Sites类型问题仍在，自托管范围类型检查与最终构建通过。
- 安装收尾：8个本轮临时安装/验收任务已逐一禁用并核对XML，当前正式启动任务保留。任务日志、旧程序和临时文件全部保留，没有永久删除。


### 2026-10-17T00:20:01+08:00 SQL上传执行修复及57 Agent定点更新完成
- 用户授权：确认两执行脚本、SqlExecutionProcessSelfTest.cs、SelfTest.cs注册及project.md范围，验证后仅更新57 Agent；另一任务实际安装验收完成后才开始。本轮未替换Web/runtime/scripts，未改配置、凭据或依赖，只读SQL且未重做建表/整库备份。
- 基线与文件：已安装发布取消版792f9c804cbad1e631e5b7612e1e335310656c1a1b59743a280bc236f2a6d865，Git 5f328b35302017d0059e96e638d4ae13514fc4ad。修改Services/RemoteSqlExecutionScript.cs、RemoteDatabaseUpgradeScript.cs，Agent新增local-agent/SqlExecutionProcessSelfTest.cs并在SelfTest.cs注册；两测试文件与哈希/格式清单在deliveries/sql-execution-20261016。取消/维护源码与基线字节一致；保留已部署CRLF边界归一。产品Diff +44/-11。
- 修复及影响：简单sqlcmd开关不加多余引号，值按Windows规则转义；中文/GBK产品版本识别保留低版/Go拒绝和加密规则；状态落盘/输出统一Success/Pending。同一次原子替换仅对IOException32/33有界重试20次、间隔100ms，不重发SQL，其他错误仍停止；ADO提交后状态保存不明确保持Pending。影响SQL执行器与状态持久化，无业务SQL/结构变更。
- 现场追溯：第一轮只读2899d4148b6742f6bef753d4619d8775文件exit0而落盘StateUnavailable，仅核实结束后Acknowledge，未伪造成功或重放。真实服务器隔离fixture证明SFTP保持读取句柄时File.Replace返回32、释放后同一pending替换成功；原请求吞掉底层异常，机制复现不等同该请求原异常码的直接记录。诊断超时、外围记录文件名冲突和第一轮失败证据保留。
- 最终包：AdsLauncher-SqlExecutionFix-20261017-R2.zip，53339746字节，SHA256 fb6f29cfdc48d6c7324a9e7c3a17fbf8e442d69c40f250ce0fd1fb19fa86feb3；334项ZIP CRC及逐项流SHA通过，275个Agent文件仅DLL/PDB改变。最终DLL 8f2b31093d7b5a93829fa4d2dfa601f2473a3112452ed13e74bc29efc7534550。目标D盘AdsLauncherServer的agent按drain/正常stop/同卷保留旧目录更新；Administrator及原state-dir的--server-check通过。PID17960，accepting=true、activeJob为空、pending=false、storageFailed=false，7能力含publish-cancel-v1。
- 数据和恢复：原Agent在D盘.AdsLauncherSqlFix-20261016-a5d8196f/backup/agent，第二轮程序与217份关键数据、一致性SQLite在同名-r2/backup；原data不替换，不是整份data全量备份。144条任务完整行SHA 5f35aa0aee13e67892e398f7abdd13e782502599013df4b6d9c9073544c4e0a0不变；9项迁移、完整性/外键和配置哈希通过。Web4380/18652、业务API16716及nginx4572/16636的路径/创建时间不变。回退先暂停空闲、保存当前data、正常stop，仅恢复程序并沿用最新状态/收据；全部原件可恢复保留。
- 真实SQL：新请求7fec45959f8c499886a15dd654b4b211的服务器原status为Succeeded/Success=true/Pending=false，readonly-final-verify.sql退出0；上传runner/request/输入SQL SHA与最终DLL和本地文件一致。独立查询EDY_DEV确认dbo.LauncherSqlSelfCheck_20261016_A5D8196F四列零行及迁移launcher_sql_selfcheck_20261016_a5d8196f，SHA 2DFD8A3667A322392F29BE1741F225D130F4A830C8E19C5FC3A7EEC4A9AD4749。原4375e77f21a94423abc9c1cff9d4cbc4建表于2026-10-16T15:13:00Z成功，D盘SqlBack/LauncherSelfCheck-20261016-a5d8196f的backend-4375e77f21a94423abc9c1cff9d4cbc4.bak仍12841372160字节；原COPY_ONLY/CHECKSUM和VERIFYONLY通过，本轮只读元数据，未重新备份或恢复。
- 验收情况：最终包本地769/取消37/维护21通过；服务器已安装DLL的SQL定向85、维护21、实际SSH/SFTP上传取消/远端取消/随后全量发布三阶段通过，隔离目录C:\Web\.LauncherSqlFixCancel-509c4be3719947fba63aee7525f472ad。TLS登录200、实际CSS/JS200、匿名API401通过。服务器全量769及取消CLI在既有2秒PowerShell读取异常夹具超时，未得到预期异常，明确未通过；未修改范围外代码或隐藏失败。登录后Web手动SQL点击（manual-sql注册未新增）、OS重启、真实业务发布及数据库恢复演练未执行。
- 追溯：Issue #54，fix/sql-execution-compatibility，基于PR #55最终源码；主目录已有未提交内容保留，仅追加日志。本地证据C:\Users\EDY\.codex\work-output\launcher-sql-fix-20261016-a5d8196f，核心SQL自检成功记录.json、native-sql-receipt.json、server-verification-final.json、deployment-r2/collect-final-receipt.cjs.result.txt。后续自动检查已PAUSED，不再自动执行SQL/备份/部署。包内source为打包时快照，本追加记录在包外，不改变已验收程序。

- 安装收尾补充：本任务10个临时安装/诊断/验收计划任务已禁用，当前启动任务 AdsLauncher.SqlFix.AdsLauncherSqlFix-20261016-a5d8196f-r2.agent 保留Running且无触发器；原Web启动任务不变。对应helper-tasks-finished.json保存实际回执。

- Git交付补充：代码与现场证据提交4c61e2a10c6248beb478a7bea981cde3917b26a6；交付收据仅移除传输附加的文件末尾空行，JSON解析验收通过，不影响已部署程序。

- PR交付：草稿PR #56 https://github.com/hjt1314/AdsAutomationLauncher/pull/56，基线fix/publish-flow-cancel（PR #55），功能提交4c61e2a10c6248beb478a7bea981cde3917b26a6、收据整理372fbc7ce44349eb79e9749934b2d227a23099c3均已推送核对；Issue #54已补今日结果、限制、下一步及PR链接。本条只追加交付记录，不改变包和现场验收。

### 2026-10-17 01:50 +08:00 网页 SQL 预检失败定位与环境登记补齐（验收进行中）
- 用户反馈“sql 上传还是失败了”，并明确为网页发布。只读核对现场任务99687a8a-f897-4c1e-99c3-5dc95f776092（01:37预检）及268c96fa-32b9-40da-bde9-5de9ce54112c（01:38查询）均Failed；Agent只保存plan.json和task.lock，尚无state文件。缺少manual-sql.json及backend-release.json导致ReadEnvironment在实际预检之前抛异常，外层显示通用配置错误；未发送用户SQL。
- 按用户此前已明确确认的两份配置新增授权，补齐遗漏的D:\AdsLauncherServer\data\agent-state\manual-sql.json。映射DEV分组db184b78-93ec-4ffe-a415-c95a53fd8892及Ads.Api服务6ff9c4d18d0c4357b05721a16c30cfad，沿用D:\AdsLauncherServer\data\sql-runner.json；目标iZyuvp8t0uyqweZ\SQLEXPRESS、EDY_DEV，备份目录D:\SqlBack。使用排他创建、原文件不存在保护，未覆盖配置；读回SHA256=3e6ba6e8d504b87174809128c858ee55d32f4c27c65459e7aa9663ba3b354d31。
- 程序及SQL连接配置哈希前后不变，未重启、未替换Web/Agent、未改账户权限、未备份或执行业务SQL。本轮产品源码Diff为0，项目文档只追加；本配置不含密码，继承原状态目录权限。恢复需先确认无在途SQL，再将本轮新增文件可恢复移动留档，不覆盖其它文件。
- 网页现场验收：登录后实际进入SQL脚本/DEV/Ads.Api。Chrome扩展未开放本地文件URL，自动本地文件选择被阻止；改用网页从main选择同名20261015_check_report_archive_schema.sql，仅请求预检，不确认执行。01:48网页返回“有在途或待确认任务”；独立查询确认01:46:42启动的git-publish任务ef5c5575-455e-41f6-86a8-5358dc661577仍Running，因此尚未建立新的预检job，未中断或更改该发布。
- 当前状态：配置缺失已修复；网页主流程验收尚待现有发布结束后继续。不能声称网页上传/SQL执行已成功。证据位于C:\Users\EDY\.codex\work-output\launcher-sql-failure-20261017-0140，保留原失败任务及所有诊断结果。沿用Issue #54、fix/sql-execution-compatibility及草稿PR #56。
- 01:54 配置收尾：备份位置改为前次成功且已有SQL服务专属权限的D:\SqlBack\LauncherSelfCheck-20261016-a5d8196f；未改变ACL或执行备份。调整前新建登记保留为manual-sql.before-verified-backup-20261017-0154.json（SHA 3e6ba6e8d504b87174809128c858ee55d32f4c27c65459e7aa9663ba3b354d31），最终manual-sql.json SHA=6a7262354454de23ba5513b5d94fff32dbba2203d14ea616dcc9c46b9b9c53f5。Sql-runner及Agent DLL哈希保持不变，原两条SQL失败记录保留。
- 阻塞深入核对：将当前发布ZIP哈希35f6d673b7c49a206545e16c5bf7b717c92560f541bfec23451163bfea7dc0b8绑定到唯一远端请求C:\Web\WebDev\.ads-automation.ads-publish\20261017-014652-03311c89b084。01:54:44目录尚无status.json、备份或解压结果，启动PID8652已退出，也无指向该唯一目录的PowerShell工作进程；Agent journal仍remote-publish/running。脚本语法和静态账户/目录权限检查通过，尚无直接启动错误，不能宣称发布成功、正常进行或已失败。
- 验收边界：服务器登记格式/目标/读回哈希/继承ACL通过；登录后的网页流程实际操作已执行，预检被另一条在途发布阻断，整体SQL网页验收未完成；本地文件上传另受Chrome扩展文件URL权限限制。没有执行用户SQL、再次建表、重复整库备份、修改原任务状态或重发请求。已向用户提出是否允许使用网页“终止发布”处理这一条阻塞任务的独立确认；回复前不终止。现场截图web-preflight-blocked.png与blocking-publish-task.png、final-registration-check.cjs.result.txt及audit目录证据已保存。
### 2026-10-17 02:15 +08:00 人工结束阻塞发布并完成网页SQL预检验收
- 用户明确允许终止ef5c5575-455e-41f6-86a8-5358dc661577并核对。通过真实登录网页点击该任务的终止发布/确认终止，取消请求08f94384-6090-4bde-b128-1dc585440119在远端写入cancel-request.json；两分钟后无远端终态，原任务按设计转Pending，未据此宣称远端取消成功。
- 独立核对原执行器和按唯一目录匹配的工作进程均不存在，远端仍无status.json、备份或预解压目录；业务API16716及另外7808/9092/11100的路径与创建时间全部未变化。随后按同一终止授权使用官方“解除待确认”表单，填写真实核查理由并确认；审计任务eff5fef3-17ef-4f03-a895-71b9a0c09add于02:08完成Succeeded，原发布记为Failed。队列清空、pending=false、storageFailed=false；保留原发布结果未知说明和全部包/日志，未重发或改写为成功。
- 通过登录后的Web SQL脚本/DEV/Ads.Api，从main提交5784c046fc92c6be822b6b77ca55cc0832ad8078读取20261015_check_report_archive_schema.sql并新建预检b946cc75-719b-4d9c-9482-cca964f6b017；02:13:52独立确认job=Succeeded，state-00000002.json=ready，网页显示“预检通过”。26680字节输入SHA256=4a50036544c0560bacef8ee855831e8de74a2fa2531f828908083e75eb34663d，与原失败上传文件完全一致。
- 实际验收：实例iZyuvp8t0uyqweZ\SQLEXPRESS、EDY_DEV、D:\SqlBack\LauncherSelfCheck-20261016-a5d8196f及sqlcmd执行器预检通过；最终manual-sql.json SHA=6a7262354454de23ba5513b5d94fff32dbba2203d14ea616dcc9c46b9b9c53f5。无sql-execute或SqlTicket；仅Prepare产生备份票据，预期bak不存在，目录仍仅保留此前4375请求的12841372160字节备份。未执行所选SQL、未再次建表/备份、未重启或替换程序。
- 验收边界：本轮网页从main读取相同SQL并成功预检已通过；浏览器本地文件选择仍受扩展文件URL权限限制，没有通过本地选择控件重新上传。预检不代表所选SQL语句执行成功；原先ADO.NET建表/迁移和只读执行证据仍按前述记录，不重放。当前任务队列为空；原发布Failed是人工终止记录。
- 文件与追溯：本轮产品代码Diff=0、服务器配置沿用前条记录，仓库只追加project.md。截图publish-release-complete.png及web-sql-preflight-success.png；独立证据audit/release-observe-20261016180820677.cjs.result.txt、audit/sql-preflight-result-20261016181350413.cjs.result.txt均在launcher-sql-failure-20261017-0140。继续关联Issue #54、PR #56；无永久删除。

### 2026-10-17 02:36 +08:00 手动SQL取消同步备份与独立定时备份（实施及验收中）
- 用户明确确认“每日完整＋每2小时差异”，允许在已确认文件范围修改并更新57 Web/Agent；另补充确认app/dashboard.tsx仅修改一处旧备份文案。保留既有发布终止能力和后端一键发布的备份流程，不重放旧SQL。
- 基线：47.242.21.57的D:\AdsLauncherServer，原Agent DLL 8f2b31093d7b5a93829fa4d2dfa601f2473a3112452ed13e74bc29efc7534550；使用已交付发布取消版本Web和SQL修复配套共享源码，未用主目录混合代码覆盖。Issue #57，feature/manual-sql-scheduled-backup，工作树C:\Users\EDY\.codex\worktrees\sql-scheduled-backup\AdsAutomationLauncher。原主目录既有未提交内容保留。
- 文件：local-agent/ManualSqlRunner.cs、ManualSqlPlan.cs、ManualSqlSelfTest.cs，app/manual-sql-panel.tsx，app/dashboard.tsx（仅一处文案），deployment/Invoke-DatabaseBackup.ps1、Register-DatabaseBackupTask.ps1、MANUAL-SQL.md，tests/database-backup.ps1及本日志。独立Web源码在本任务source/web，不属于桌面项目同名路径；Git交付将保留聚焦源码/差异与清单。
- 变更：新手动SQL直接上传后发送一次SQL请求，不调用同步备份；持久化scheduled-backup-v1标记，旧ready需重新预检，旧Pending仅查询原票据。保持目标/哈希/配置校验、15分钟有效期及错误停止。独立SYSTEM计划任务每2小时触发，按新加坡日期每日首轮普通完整、后续差异；CHECKSUM、VERIFYONLY及备份头/历史/基线LSN与GUID一致才记成功。旧备份不自动删除，低空间或基线异常保留证据并停止该轮。
- 本地验收：Agent最终自包含发布编译通过并800项自检；Web最终/launcher构建和手动SQL路由/SQLite72项通过；备份脚本Windows PowerShell5.1最终19组199项通过，含原生TaskScheduler XML及真实SqlConnectionStringBuilder构造。初轮现场发现非法XML ServiceAccount枚举、CIM导出默认值省略导致误报、ApplicationName属性适配错误，均保留原版/原失败记录后在已授权文件内最小修复。
- 当前现场：独立计划任务已注册并读回AlreadyExists/Unchanged；首次元数据前失败未写备份，已核实并修复。新Invoke已实际通过目标实例/EDY_DEV元数据读取并再次启动同一计划任务作首次备份验收。Web/Agent仍在新stage准备完整负载，尚未切换；不宣称部署或备份验收完成。
- 恢复与边界：程序切换前须空闲/暂停、保留旧Web/Agent和关键状态/SQLite一致性副本，原data和任务不替换。旧请求1203a8e3-8e9b-4bab-b28a-9bf29eeaae65已于02:23:15成功，不能取消已完成SQL，不回滚或重发。Chrome扩展文件URL权限仍拦截本地上传验收，已请求用户开启；最终现场结果另行追加。
- 02:56 现场补充：SYSTEM 备份任务已完成首次 Full（02:35:48–02:44:50，13,549,488,640 字节）与 Differential（02:46:47–02:47:06，94,226,944 字节，18.208 秒），两者 Succeeded/Success=true/Verified=true。CHECKSUM、VERIFYONLY及独立 HEADERONLY/msdb/文件尺寸/完整基线 LSN=1818000001975900141、GUID=22B0633D-EB40-4FA5-9333-7149CE1CDF9B匹配通过；未做恢复演练。旧备份保留，下一触发04:31:56+08。证据 backup-verification-final.json。
- 最终运行包 AdsLauncher-ManualSql-ScheduledBackup-20261017.zip 共338,259,061字节，SHA256 1d20bbfa64b568dc7bb1542b0ab2cb9bad844f2b5c2a2f46e1a92fc380ce1b72；53,187个文件的CRC/流SHA通过。程序尚未切换，正在校验服务器stage-r2的52,887个文件。实测机器CPU争用、该准备器Priority=BelowNormal且5.5秒CPU/IO全零；精确绑定PID/启动时间/父子命令后仅将本任务Node19252和PS5304调为Normal并读回，未改业务进程/全局配置/安全软件。完整文件校验标准不变；Chrome文件URL权限用户已开启，真实网页上传验收待更新完成后执行。
### 2026-10-17 04:20 +08:00 定时备份版Web与Agent安装完成，网页SQL验收待浏览器连接
- 已于03:29:23在47.242.21.57完成D:\AdsLauncherServer的Web/Agent更新；准备与切换前两次52,887文件完整SHA均通过，同卷目录rename后安装核心哈希通过。保留旧Web/Agent及247份关键状态与SQLite一致性副本，原data不替换，不是整份data全量备份。原150条任务完整行哈希、13项关键配置/runtime/scripts哈希一致，完整性及外键检查通过。
- 最终Agent DLL=a01e0b1a7b2490fb633886a268acdcbef6e87fb69afb0c82ff2564a4794798a2，PID16512；WebHost15776/backend18052，build目录.selfhost-next-20261016183134962，BUILD_ID=d8KdApgfK-tPOSsNWF2AL。原账户--server-check为CHECK_OK，安装后取消37/维护21/实际构建12项通过，同一数据库两轮启动均49项通过，7能力含publish-cancel-v1，最终恢复接单。完整现场证据final-installed-verification.json。
- 安装收尾：本任务3个prepare/update临时计划任务已禁用并读回Disabled；独立预演任务也已禁用。最终Web启动任务AdsLauncher.ScheduledBackup.AdsLauncherScheduledBackup-20261017-r2.web-round-2保留；数据库备份任务XML未变化，SYSTEM/Enabled/Ready/LastResult0。没有永久删除。
- Git交付：独立分支feature/manual-sql-scheduled-backup，提交85b7397ca413c4ab8affc7b8765af55ee40bd853已推送，草稿PR #58 https://github.com/hjt1314/AdsAutomationLauncher/pull/58，基线fix/sql-execution-compatibility，关联Issue #57。独立Web源码在deliveries保存聚焦文件/清单，完整可运行包及源码仍在本任务工作输出目录；不以桌面项目混合源码覆盖。
- 验收未完成项：用户已开启文件URL权限，但恢复浏览器控制后原标签页及新验收标签页出现Debugger unattached/导航超时，尚未选择或提交本次readonly-web-acceptance.sql，也没有新SQL成功记录。已请求重新连接Chrome扩展；不以本地测试或旧1203/4375成功记录代替新版网页上传验收。未做OS重启及数据库恢复演练。
- 用户另报03:35后端发布353f5bff-2dd4-4117-bcb6-8d14af924c9e超时。04:06只读确认原PID16984不存在、原目录无status/备份/解压；用户已04:02主动解除为Failed。BOM/完整SHA/WinPS5.1 ParseFile均通过。另一个前端0b306b9d-f517-444b-aa55-aecddc2c76de已04:10成功，未干预或重发。新Issue #59跟踪独立后端启动故障；隔离Baseline/Prefix均WMI返回0但无回执且进程退出，不能据此归因编码或Add-Type。仅诊断目录写入，未修改或部署范围外产品代码、配置或业务数据；产品修复文件范围尚未申请/授权。
### 2026-10-17 04:34 +08:00 两小时定时触发与最新差异备份验收
- 本轮仅追加证据和文档，产品源码、已部署程序、配置、权限及业务数据未修改。Git Diff 范围为本日志与 deliveries/manual-sql-scheduled-backup-20261017/automatic-backup-verification.json；源代码和最终运行包哈希沿用04:20记录，未重新打包或更新服务器。
- AdsLauncher.DatabaseBackup.EDY_DEV 于04:31:57由计划触发，04:32:01开始、04:32:23完成，RunId=20261016T203201364Z-aa9e3c2e988142d48a4b3d1c5f7341be，Differential/Succeeded/Verified，670616064字节，用时22.2761173秒。没有手动触发本轮或重放SQL。
- 独立只读验收17项全部通过：D盘文件尺寸、msdb备份集11、HEADERONLY、CHECKSUM标志及完整基线备份集9的LSN=1818000001975900141、GUID=22B0633D-EB40-4FA5-9333-7149CE1CDF9B一致；任务Ready/LastResult0，下一触发06:31:56。VERIFYONLY由该轮执行脚本完成，未额外恢复或重复备份。旧备份保留。
- 浏览器：用户明确允许改用Chrome DevTools，已成功连接其独立浏览器；当前仍为发布台登录页，等待用户自行登录。readonly-web-acceptance.sql哈希BA7DB638869472E261C2AFFB7C2AA2500C93E0109B8DDB100F42A7B747BD207C未变，尚未上传或执行，网页主流程验收仍未完成，PR #58继续草稿。
- 后端发布Issue #59独立核查：隔离WMI链捕获拒绝访问/exit5，同账户SSH直运行exit0；现有原生Prepare/Commit单次隔离启动成功且回执在SSH返回后完成。具体系统原因及完整发布未确认。已向用户请求RemotePublishManager.cs、PublishFlowSelfTest.cs、project.md和仅57 Agent更新的独立范围确认；答复前不修改产品代码、不重发原发布。
- 追溯：工作输出backup-automatic-0432-verification.json及diagnostics/collect-backup-automatic-0432.cjs.result.txt；关联Issue #57、草稿PR #58。验收已通过安装和定时备份；未完成网页上传执行、未做系统重启及数据库恢复演练。原件与全部失败记录保留，无永久删除。

### 2026-10-17 10:20 +08:00 网页本地上传SQL成功记录独立验收完成
- 用户已自行登录DevTools独立浏览器，并明确确认后端启动修复文件范围和仅57 Agent更新；新后端修复独立Issue #59、fix/backend-native-worker-start处理，本轮SQL成功记录不重发任何请求。
- 只读核实用户04:34:49提交的本地上传计划7d7e6a85-e72f-4191-8069-15321ef06b89（source.kind=upload），04:36:07执行任务4863ab1a-cbcb-4b3a-8eee-1a177d88f87d于04:36:44成功；文件20261017_report_readonly_probe.sql，2118字节，SHA256=455d7276988e94e7c0dd41fbbf5452d992bcc030f8b2c289fd1ef8a2938632d0。计划内容、上传服务器文件、上传manifest和实际执行inputs/000000.sql逐字节SHA完全一致，内容检查为只读诊断。
- 原生SQL请求36825b460b114361920a73b71c9512e0的原status为Succeeded/Success=true/Pending=false、文件ExitCode=0；Web实际打开该原任务显示执行成功并保存截图。策略scheduled-backup-v1；预检生成但未使用的备份请求2f1602c5f9f44f5889426296ebc7f40a无status、无对应backend备份文件，确认本次执行没有同步备份。没有将磁盘上的备用票据误当备份已执行。
- 当前安装DLL仍a01e0b1a7b2490fb633886a268acdcbef6e87fb69afb0c82ff2564a4794798a2，独立SQL只读查询确认EDY_DEV原自检表仍4列0行；定时备份历史继续正常，未再次建表或重放旧SQL。
- 验收情况：当前版本Web本地上传、预检、实际SQL执行、原回执、文件身份及不同步备份9项核对通过；该操作由用户自行完成，本任务进行独立只读验收，没有把未提交的readonly-web-acceptance.sql冒充已执行。未做OS重启及数据库恢复演练。最新09:32后端任务d8185e43-bec0-4f69-b48c-dee655fc8a0c仍Pending，不擅自解除、终止或重发。
- 文件与Diff：产品源码和运行包未变；仅追加project.md、deliveries/manual-sql-scheduled-backup-20261017/web-sql-verification.json及web-sql-success.png。工作输出web-sql-success-0436.json、web-sql-success-0436.png及diagnostics原始结果可追溯；关联Issue #57、PR #58，原主目录既有改动保留，无永久删除。

### 2026-10-17 10:36 +08:00 后端原生启动修复与Agent更新（现场验收进行中）
- 用户明确确认Services/RemotePublishManager.cs、local-agent/PublishFlowSelfTest.cs及project.md，验证后仅更新57 Agent。Issue #59，独立分支fix/backend-native-worker-start，基于当前SQL定时备份分支5ba1bdd。当前桌面仓库同名执行器与已安装独立Agent配套源不同，沿用既有交付方式，在匹配源快照内最小修复并在deliveries/backend-native-start-20261017保存两份最终源码/聚焦补丁/修改前后SHA，不覆盖混合桌面源码。
- 变更：后端以SFTP上传原生启动helper及短SSH入口，复用现有Initialize-CapturedLaunch、Prepare/Commit；保存原PID+创建时间、阶段和双流。首次状态前退出/身份或响应不明保留Pending与原票据，及时提示启动日志，不自动重发、不伪造Failed。静态前端异常分类、完整WorkerScript、PathHelpers、QueryForRelease及取消逻辑保留。无配置、依赖、公共接口、数据库结构变更。
- 文件和Diff：两授权产品源文件加本日志；产品源SHA=c4dd456c3036d211a2ae9b4987b0de786f291051b35e9397446a169189edb594，测试源SHA=99336a24ec4c906e77dc388945ccfb9ac9d75ecbaa8770de543554e6c2c15fff。聚焦修改约产品+180/-21、测试+224，完整匹配源仅此两文件改变；其余交付文件为清单、验证和恢复说明。
- 最终自包含Windows x64 Agent的800项完整、59项发布流程及21项维护检查实际通过；275文件仅DLL/PDB变化，DLL=6e92289d98ce955039e83178bd80d3f82df4cb2d9a90917bc2ee1851653bd232。最终R2 ZIP为53,419,939字节、351文件，SHA256=2c331ae49e6d07f66dbac301f04ac4119512bd72c5fac3f5fa8eb99231f5a615，CRC/流SHA及275程序清单全部通过。原有agent/前缀manifest保留，部署使用仅去固定前缀的127940633741d53850999b7d48d6a0ad6699f315ba65e50e17d9bd762a704ae1清单，程序字节不变。
- 运维助手：41项本地夹具通过。首次安装调用在任何维护任务/claim/drain/stop前因实际EDY_DEV任务名下划线被校验拒绝；独立确认原Agent仍accepting、旧DLL、162任务完整行SHA不变。保留原7助手及原包后仅补任务名下划线校验，新增12项真实未改动plan schema测试通过，旧失败和所有证据保留。R2包仅该助手修正，未重编产品。
- 当前现场：D:\.AdsLauncherNativeStart-20261017-6d5304767b394833已完整校验旧/新275文件，正常Administrator维护任务于10:34启动；目前处于原关键状态/一致性SQLite备份阶段，尚未完成新Agent功能验收。更新仅对agent正常stop/同卷保留旧目录换包；Web、数据、配置和备份任务保持。唯一原Pending d8185e43-bec0-4f69-b48c-dee655fc8a0c及其55110字节收据SHA4c82467daafbeb89a16498cc5130af5cf113bce652ba4c321f6274840a7c9486必须保持，禁止解除/终止/重放。
- 验收边界：本地最终包通过，服务器最终安装与实际yonw_club的隔离DotNet成功/首状态前退出场景尚在进行，不能宣称后端发布已修复可用。预备固定隔离根C:\Web\WebDev\.LauncherBackendStartAcceptance-f0e64a3481e743c68ef59e79a768b1c9，验收工具读取服务凭据仅在服务器原账户内存中使用，不下载或输出。原业务请求不重发，未做业务SQL/整库备份、OS重启或数据库恢复演练。
- 恢复：保留本stage旧agent、关键状态和SQLite副本；仅恢复程序并沿用当前data/原票据，不覆盖历史或自动清理。工作输出C:\Users\EDY\.codex\work-output\launcher-backend-native-start-20261017，包内源为打包时快照，本后续状态记录在包外追加。所有旧版、失败及诊断证据保留，无永久删除。

### 2026-10-17 10:47 +08:00 后端原生启动修复安装与隔离现场验收完成
- 57的D:\AdsLauncherServer\agent已于10:36:41完成程序切换，10:42:52恢复accepting=true。最终PID10700、创建时间1792204579550、新DLL SHA256=6e92289d98ce955039e83178bd80d3f82df4cb2d9a90917bc2ee1851653bd232；原Administrator --server-check为CHECK_OK。275程序文件安装后完整核对通过，WebHost15776/backend18052、业务进程及原定时备份任务定义保持。
- 实际主流程：在唯一隔离根.LauncherBackendStartAcceptance-f0e64a3481e743c68ef59e79a768b1c9，使用实际yonw_club账户与最终安装程序集完成SFTP上传、四文件SHA、原生worker、文件备份替换、DotNet启动及10秒稳定检查；请求20261017-103757-2e8381f76bfa为Succeeded，用时35.663秒。应用PID17120、正确账户/工作目录/中文stdout和stderr均独立核对；验收后仅按其PID+创建时间+完整命令匹配停止该隔离应用，已确认原实例退出。
- 故障路径：独立请求20261017-103840-149525924504的隔离worker在首状态前真实exit9，约启动后9秒提示Pending，保留中文stderr和原身份；连续两次仅查询原票据均Exited，executions.txt只有1次且无伪造status。该预期Pending为通过项，不是正常成功发布，未自动重发。
- 数据保护：原162条完整任务行SHA=bd373eebe7d93e1687fd412d7d4dabc864600d58e098a9c7b35da71822d82bb4、全部journal、配置/受保护文件哈希和两个原任务XML一致；SQLite完整性/外键通过。原d8185e43-bec0-4f69-b48c-dee655fc8a0c的55110字节收据SHA4c82467daafbeb89a16498cc5130af5cf113bce652ba4c321f6274840a7c9486未变，仍Pending并阻止新业务操作。没有解除/终止/重放，已单独请求用户授权解除；当前成功证据不代表这条业务发布成功。
- 收尾：4个本stage任务均已禁用；Agent启动任务仍Running但Enabled=false，未停止其进程。首次收尾SSH45秒超时发生在已禁用3个任务之后，只读逐项核实剩余maintenance-verify原XML完全匹配，再仅禁用这一条。中间读比对助手误用路径canonical函数，在变更前报错并修正为原XML SHA比较；原失败保留。未重跑整套收尾、未删除任务或文件。10:46:31最终只读10项核对通过，新Agent同身份/心跳正常、accepting=true、pending=true。
- 文件与Diff：最终产品修改仍仅匹配独立Agent的Services/RemotePublishManager.cs（补丁+182/-23，Git最小对齐+180/-21）及local-agent/PublishFlowSelfTest.cs（+224/-0）；追加project.md。deliveries补充server-verification.json、independent-runtime-proof.json和README最终记录；上次交付补丁仅转换零上下文以通过diff格式检查，程序内容不变。完整WorkerScript、原票据查询、取消与SQL定时备份源码保持；桌面混合工程同名文件不覆盖。独立本地复核通过。
- 影响与恢复：仅后端外层启动/早退识别及相应测试，无配置、依赖、公共接口或数据库结构变更。可恢复副本在D:\.AdsLauncherNativeStart-20261017-6d5304767b394833\backup，包含旧agent、283项关键数据和一致性SQLite，不是完整data备份；恢复程序必须沿用当前data及原票据。运行包R2字节和已记录SHA不变，后续验收证据在包外追加。
- 验收情况：本地最终包800/59/21、部署助手41+12、服务器275文件及实际隔离成功/提前退出均通过。原业务发布未重发，旧Pending解除仍需用户授权；未做OS重启、数据库恢复演练。SQL此前04:36网页本地上传原请求已成功并无同步备份，本轮不重放SQL。Issue #59，fix/backend-native-worker-start；最终证据工作输出final-installed-verification.json及deliveries内同名摘要可追溯，无永久删除。

- Git交付收尾：功能及首批现场验收提交5b6ac4b14daad07ba2839ef0dcaf6968a34eb6b4已推送并核对远端SHA；PR #60 https://github.com/hjt1314/AdsAutomationLauncher/pull/60 已创建、已附当前任务，基线feature/manual-sql-scheduled-backup，关联Issue #59。独立复核确认最终两份服务器证据逐字节相同、10项保护检查通过、无凭据字段/私钥泄露。当前原Pending解除授权尚未收到，保持原状态；PR未合并。

### 2026-10-17 10:54 +08:00 用户授权解除09:32旧发布待确认并验证队列恢复
- 用户明确回复“允许解除这条待确认，保留核查说明”。10:51再次只读确认d8185e43-bec0-4f69-b48c-dee655fc8a0c原目录无status、无匹配进程，原收据仍55110字节及原SHA；通过已登录网页官方“解除待确认”表单一次提交核查原因，没有调用重试、终止或远端命令。
- 解除审计任务f6c4a7dd-edeb-4fd0-a742-3599304f5f21于10:52:57完成Succeeded；目标任务行政标记Failed，原因明确“原远程结果仍未知，未确认发布成功”，原记录、脚本和发布包保留。此状态不代表远端发布失败已获证明，也不代表远端取消成功。审计目标、原因、服务和Agent均与回执一致。
- 10:54:06独立只读8项验收通过：原journal完整55110字节前缀SHA不变，Sequence10追加至11并绑定ReleaseJobId，最终97626字节；其余151份原receipt字节和161条原任务完整行SHA6330f09318a9fbf9a29ff8686537996c1757790ceac4082c1d9c5c543a8ed57d不变。总163条仅新增1条审计任务；队列空、pending=false、accepting=true、storageFailed=false，Agent10700同创建时间且心跳正常。
- 网页实际验收：显示“已解除待确认/已完成”，返回SQL脚本DEV/Ads.Api后旧阻塞提示消失、文件选择入口已启用，原04:36上传SQL成功结果仍显示。未上传或执行新SQL、未重放原业务发布；原远端仍只有4份原文件且无status/匹配进程。
- 文件与Git Diff：仅追加project.md、deliveries/backend-native-start-20261017/pending-release-verification.json并更新README当前状态；产品源码、配置、交付程序包均零差异，无重新部署。证据pending-release/before.cjs.result.txt、after.cjs.result.txt、ui-after.txt及verification.json保留，沿用Issue #59与PR #60。此前安装验收记录是解除前快照，不覆盖其历史Pending证据；当前状态以本条为准。
- 影响范围仅人工任务登记与解除写阻止；全部原业务发布/SQL和D盘备份保留。验收无未通过项；未执行新业务发布、SQL、OS重启或恢复演练，本次解除不需要这些操作。无永久删除。

- 记录措辞补充：本轮“未调用远端命令”仅指官方解除分支未发送执行、停止或重放业务发布的远端命令；本任务使用SSH进行了上述只读文件/进程/数据库状态核验。
