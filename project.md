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

### 2026-10-19 14:07 +08:00 桌面后端发布原生启动修复与57隔离验收完成
- 授权与范围：用户先要求验证SFTP并澄清是“请求新的文件不行”，提供Ads.Api - ecs2桌面日志；说明文件/方案后明确回复“批准修复并做隔离验收”。本次仅修改Services/RemotePublishManager.cs及追加本记录，Issue #64，独立fix/57-desktop-worker-start分支，基线e6a0a328b6f8a02c582026e6e956b007297c2a21。修改前Manager、完整project.md及原工作区patch保存在本任务before-desktop-fix；已有project.md和未跟踪deliveries内容保持，不混入本任务产品差异。
- 原请求事实：20261019-124603-ef5059babb3b已构建/打包221文件、上传100%，WMI返回worker PID11092后20分钟超时。原D:\AutoAds\.ads-automation.ads-publish\20261019-124603-ef5059babb3b现存4个原文件、无status.json且11092不存在；不能确认原业务发布成功或精确历史退出原因，不自动重放、解除Pending或伪造Failed。原package.zip为16,114,150字节，本机/远端/请求预期SHA256均8D8E6C97E3C2299100CA0FAC392E521E87ADD9A352794B18F79B7DEC1B212632。
- 故障证据：两个账户SSH/SFTP重新连接通过，sftpuser在独立D目录CreateNew上传与实际读回SHA一致。同原WMI方式运行截断至首次Report的安全脚本时，新探针进程8488实际ExitStatus=0xFFFFFFFF且无首状态，此退出码只属于该新探针，不赋给历史11092。WMI CMD对照可whoami为1001且读取D脚本exit0，但PowerShell -Command/-File均exit5、stderr“拒绝访问”；同账户SSH直接运行同脚本成功。故障定位于WMI上下文的PowerShell启动或极早期初始化，具体ACL/token/安全产品限制未确诊；安全事件窗口未取得归因证据，未更改系统权限或策略。
- 内容与Diff：Manager局部+182/-22，后端通过SFTP上传launch-worker.ps1并用短SSH入口调用，复用已有CapturedLaunch的标准流隔离、Prepare暂挂、保存PID+创建时间、Commit放行；保留worker-startup身份/阶段/双流。新增原worker身份和退出探测，响应缺失/畸形、身份不明、已创建或已尝试Commit均保留Pending、不重试；只有明确未创建且未Commit才允许Failed。保留MainForm旧“远程发布任务已启动”前缀、全部公开API、静态前端直接SSH分支和完整WorkerScript/PathHelpers字节，无配置、依赖、数据库结构或业务文件修改。独立只读审查无发布阻断项，UTF-8与git diff --check通过。
- 最终包：仅31份已跟踪桌面源的隔离快照构建，未纳入未跟踪deliveries，Release自包含win-x64构建0警告0错误。最终274程序文件129,456,757字节；AdsAutomationLauncher.dll SHA256=A23F7148769E0C53EF2B85795F49CC01FDF6337915D6300FB7E234C3782E3A3B。交付ZIP另含使用说明共275项54,523,273字节，全部条目解压SHA与最终程序清单一致；ZIP SHA256=D9EE702BD2BF6AD3CA90025A564117AFF9B894F1C523F43AE5A14FE194E0A2E2。包位于本任务delivery\AdsAutomationLauncher-20261019-native-worker-win-x64.zip，须完整解压后退出旧版再运行，不能只复制EXE；当前旧桌面实例及文件未替换。
- 实际验收：最终交付DLL真实反射14项回执/身份/PID复用/畸形响应保护检查通过，五份最终DLL生成脚本Windows PowerShell5.1解析零错误。57真实sftpuser账户、全新D:\AutoAds\.DesktopNativeAcceptance-ef5059-78b4e1c2完成首Report安全脚本成功；首状态前退出场景保持Pending、连续两次仅查询原进程、executions.txt=1、中文stderr保留、无伪造status。完整public Publish原入口于14:05:09至14:05:50耗时41.328秒成功，请求20261019-140509-123c6ad5c99c：四个fixture文件上传/目标SHA、旧dat备份、Native worker提交身份、DotNet应用10秒存活及中文stdout/stderr均通过。应用账户SID1001/正确sftpuser、D工作目录和DLL全路径独立收据确认；只按PID10464+创建时间2026-10-19T06:05:37.1501950Z+完整命令停止自造程序，原进程退出确认通过。
- 保护与边界：验收前后原请求4文件、服务器3份有效配置及本机services.json哈希全部保持；原请求仍无status/11092，不证明原Ads.Api业务可用。本次没有真实业务发布、SQL、Agent/Web升级、全局配置写入或永久删除。未配置fixture HTTP健康接口，因此仅证明10秒进程稳定；未重放原业务主流程、未替换或启动新WinForms界面。现有清理器白名单尚未识别launch-worker.ps1/worker-startup，会保守保留这些历史批次；日志清理子任务原WMI启动也未纳入本次两文件修复，不能宣称这些维护路径已修复。
- 证据与状态：C:\Users\EDY\.codex\work-output\server57-publish-20261019-ef5059-78b4e1c2包含原脚本/历史事件/隔离对照、desktop-build最终包清单、acceptance/results/verification.json与精确停止收据、protected-files-comparison.json及交付哈希。辅助构建desktop-build-artifacts、独立验收输出和服务器自造诊断目录均保留，无不可恢复清理。验收情况：本次桌面后端发布启动及上述隔离主流程/故障保护通过；原业务发布与维护归档边界如上未执行/未覆盖，待用户退出旧版后使用新包；准备仅本任务Manager与新增记录的聚焦提交和草稿PR，不合并。

- Git交付补充：功能提交06d0baa0766fba81a4a3582fb00fd39c4e15aa87已推送fix/57-desktop-worker-start；草稿PR #66 https://github.com/hjt1314/AdsAutomationLauncher/pull/66，基线feature/agent-artifact-retention，关联Issue #64。PR范围及远端功能SHA已核对，独立复核确认仅本任务Manager和新增记录，原dirty历史与并发Issue #65记录未混入。Issue今日完成/下一步/限制已更新：https://github.com/hjt1314/AdsAutomationLauncher/issues/64#issuecomment-6260863203。未合并或替换旧桌面实例，交付DLL与已验收ZIP字节不变。

### 2026-10-23 19:00 +08:00 桌面服务进程命名及独立停止入口
- 用户授权：已说明八文件清单和方案后，用户明确“确认”。Issue #67，分支 feature/named-process-stop，基线 bdf873527a3a5308cf48d3744a6d496f03ca25dc。起始 project.md 有 352 行新增/1 行移除，deliveries/ 未跟踪；本任务保留这些既有内容，仅提交本轮新增记录。昨日无新提交，未发现需要补记的昨日源代码差异。
- 修改文件：MainForm.cs、ServiceEditForm.cs、Models/ServiceConfig.cs、Services/LocalBuildManager.cs、Services/RemotePublishManager.cs、Services/RemoteRuntimeMonitor.cs、Services/RemotePublishCleanupManager.cs、project.md。
- 修改原因及内容：增加可选 ProcessName 和已确认 InitialExecutablePath；命名模式构建启用 UseAppHost，并在本次新 ZIP 中从目标 DLL 的 apphost 复制命名 EXE，拒绝缺失、非 Windows/绑定不匹配或包内同名冲突。原源码目录、DLL 名称及旧配置不改。发布/重启按设置启动命名 EXE 或原 dotnet DLL，状态按完整 EXE 路径/DLL 参数及 PID+创建时间匹配，改名后跟踪已记录原实例，旧身份变化要求重新选择。
- 停止入口：主表每行增加“停止服务”，复用队列、冲突检查、指纹、原生后台工作进程和远程目录锁；确认提示目标及请求中断影响，只结束唯一匹配进程，已停止返回成功，静态文件不适用。停止不构建、不更新业务文件、不执行启动或失败恢复启动；身份不明、多实例、被托管、目录锁和结果未知保持保守处理。停止记录按控制操作识别，不当作发布。
- 影响与 Diff：仅桌面后端发布/启停、状态识别、配置字段和表单；七个源码文件合计 +238/-49，project.md 仅追加本记录。未修改产品项目文件、依赖、系统环境、真实配置、凭据、数据库或生产服务。此前 Agent/Web 未升级，不宣称网页入口已支持新功能。
- 修改前完整已跟踪文件及原始 patch 在 C:\Users\EDY\.codex\visualizations\2026\10\23\01a1684e-eff1-7711-9907-7ad0b0647e2e\named-process-stop\before 与 before.patch；所有失败回执保留。实际验收发现暂挂进程 WMI 元数据尚未完整会误判存活，已恢复用创建时间判断存活并在停止前核对可用路径/命令行、就绪后读取最终路径。测试包装器另有 PowerShell 通用参数冲突、JSON 自动日期转换和 Win32 泛型回调签名错误，均修正重测；后者曾弹出 Microsoft .NET 错误，用户报告后读取该测试进程窗口确认。用户也提及原启动器报错但未提供具体异常，随后反馈新窗口不再报错；不能据测试修复认定原版问题已定位。
- 验收：产品 Release 构建 0 警告0错误；19 项命名打包/配置/路径/PID检查、8 项真实 WinForms 窗口/取消/保存/静态禁用/最小尺寸检查通过；13 个实际 Windows 工作脚本场景按预期成功或拒绝，覆盖命名启动/停止/重复停止/重启、同名其他目录不受影响、改名后旧实例停止、旧 DLL 启停、权限不可读、缺失 EXE、多实例及锁保护。完整隔离发布另验证旧 DLL 被停止、api.exe 存活、全部文件SHA、原文件备份及无关文件保留。最终交付 DLL 实际调用源码构建和命名打包等6项检查通过，导出的工作脚本与已验收脚本字节完全一致。
- 验收边界：本机存在两个不可读命令行的非本任务 dotnet 进程，原脚本全局枚举保守拒绝已验证；成功路径的唯一脚本适配为只枚举本任务根目录中的进程，实际 CreateProcess/WMI终止/文件/日志未模拟。未连接真实 SSH/SFTP、未验生产账户/目录权限/业务健康、未在真实配置下启动最终交付EXE；UI副本仅重定向配置路径。目标环境验收未完成，不宣称生产可用或零bug。本任务测试进程已按创建时间/命令行/专属路径结束，全部证据保留。
- 交付：C:\Users\EDY\.codex\visualizations\2026\10\23\01a1684e-eff1-7711-9907-7ad0b0647e2e\named-process-stop\delivery\AdsAutomationLauncher-20261023-named-process-stop-win-x64.zip，275 个文件，ZIP SHA256 073A156F88B47F807CB9D11212CC8CFC202D80A692EEC3505160731F38897760；逐条目SHA与交付清单一致。最终 AdsAutomationLauncher.dll SHA256 32DDF49449B840B1349B396DE091C99448C3640AAFB9C4C9A3B7CBB0A5C6E585。完整解压使用，不只替换EXE；旧实例/目录未替换。额外源构建临时目录 C:\Users\EDY\AppData\Local\Temp\AdsLauncherBuild\f7c710d3d0e242eab220e77029214cb0 保留，无永久删除。
- 当前状态：本地实现及上述隔离验收完成，准备提交本轮八文件差异和草稿PR，后续目标账户SSH/业务健康联调仍待授权；不部署、不合并。

- Git交付补充（2026-10-23 19:05 +0800）：功能提交 deb2af58abf98acc2a4ae8c3ab0177f1c3716076 已推送 feature/named-process-stop；草稿 PR #68 https://github.com/hjt1314/AdsAutomationLauncher/pull/68，基线 fix/57-desktop-worker-start（依赖 #66），关联 Issue #67。远端功能 SHA 和八文件范围核对通过，原有未提交历史及 deliveries/ 未混入。Issue 今日完成/下一步/验收限制已更新 https://github.com/hjt1314/AdsAutomationLauncher/issues/67#issuecomment-6363439657。交付包、DLL 和源码保持已验收字节；本地隔离验收完成，目标环境验收未完成，不合并、不部署、不替换原实例。

### 2026-10-23 21:08 +08:00 桌面进程名称默认跟随服务名称
- 用户授权：说明七文件清单、自动跟随/手动覆盖/改名后原实例启停方案后，用户明确“确认”，并确认重新打包到桌面。Issue #69，分支 feature/auto-process-name，基线 f2ba505cdd8c2942a61ee7b475926cee04cccca7，依赖前轮 PR #68。起始 project.md 的 +352/-1 历史与未跟踪 deliveries/ 保留，不纳入本轮提交。
- 修改文件：MainForm.cs、Models/ServiceConfig.cs、ServiceEditForm.cs、Services/LocalBuildManager.cs、Services/RemotePublishManager.cs、Services/RemoteRuntimeMonitor.cs、project.md。
- 原因及方案：用户希望服务名 api 直接生成 api.exe，不再额外填写进程名。统一从服务名解析空进程名，使用配置副本，避免自动结果被固化为手动覆盖；显式进程名保持优先。状态缓存、任务配置核对及回执保存纳入有效进程名称，防止发布过程中改名后写入旧任务身份。源码发布沿用 apphost；界面展示自动/自定义名称并支持清空恢复自动、保存重开。
- 兼容与影响：名称允许文字、数字、空格、点、横线与下划线，支持中文/数字开头，最多64字符，保持路径、保留设备名、dotnet、扩展名及尾随字符限制；非法名称明确提示。改名只在下次发布生效，自动模式重启沿用唯一运行实例或已确认路径；旧 DLL 启停兼容，即使新名称文件已存在也优先重启原实例。身份不一致、多实例、缺失自定义EXE和锁保护保持。仅桌面后端发布/状态/编辑受影响，未升级网页或Agent、修改依赖/配置/数据库/生产服务。
- Diff：六个源码文件 +81/-34；project.md 仅追加本记录。修改前已跟踪文件和差异保存在 C:\Users\EDY\.codex\visualizations\2026\10\23\01a1684e-eff1-7711-9907-7ad0b0647e2e\auto-process-name\before 与 before.patch，可按文件恢复；原有工作保持。
- 实际验收：产品 Release 构建 0警告0错误，自包含 win-x64 发布成功；31项解析/旧配置/自动空值保持/缓存失效/显式覆盖/实际源码构建/命名ZIP/路径身份检查通过。15个真实Windows场景覆盖旧DLL重启和停后启动、自动api完整发布、改名后原实例重启/停止/停后启动、中文与空格名称完整发布、显式覆盖、异目录同名隔离、身份变化/非法名/缺失EXE/多实例/目录锁拒绝；两次完整发布的文件哈希、备份、无关文件保持通过。12项实际WinForms预览/清空覆盖/非法名保存拒绝/保存重开/按钮可达/改名回执保护通过，截图已检查。测试辅助代码7条nullable编译警告不在产品中；UI控制台中文按系统编码输出，结构化UTF-8验收结果和界面中文正常。
- 最终交付核验：最终DLL重新运行31项检查及源码构建，通过；其导出工作脚本与已执行脚本逐字节一致。ZIP共 275 文件、52911269 字节，全部条目哈希一致；ZIP SHA256 C2FBC0BFB67AD932A9FA06C2C6C5EBCED1639E17FE300182A84B3EA492940F0F，DLL SHA256 2FD872A0B8D4F92853023DF9F22ED2882F11CB7DDF74A8934BF50C5F99F712B6。已复制完整程序和ZIP到 C:\Users\EDY\Desktop\AdsAutomationLauncher-20261023-auto-process-name-win-x64（及同名.zip），新增“服务发布启动器-自动跟随名称-20261023.lnk”，275文件及ZIP再核对通过，旧文件零覆盖，未启动原配置下的交付EXE。
- 验收边界：成功的工作脚本场景只限制进程枚举范围到本任务目录；实际原生启动、WMI终止和文件操作未模拟。原脚本全局枚举遇不可读dotnet命令行的保守拒绝也已验证。UI副本仅重定向配置路径。未连接真实SSH/SFTP，未验目标生产账户权限/业务健康，目标环境验收未完成；本地自建测试进程已按路径/创建时间/命令行核对后结束，UI测试已退出。
- 证据保留：C:\Users\EDY\.codex\visualizations\2026\10\23\01a1684e-eff1-7711-9907-7ad0b0647e2e\auto-process-name；源码构建临时目录 C:\Users\EDY\AppData\Local\Temp\AdsLauncherBuild\0d79cce71dfc4423ab5905995e1abfae 和 C:\Users\EDY\AppData\Local\Temp\AdsLauncherBuild\4d5a257843904c798dcce1d4faccc341。按用户禁止永久删除规则均保留。当前状态：自动跟随名称已实现并完成上述本地验收及桌面交付，准备聚焦提交/草稿PR，不合并或部署。

- Git交付补充（2026-10-23 21:10 +08:00）：功能提交 c1ca9b7597385f565bd734e8e1cf07c4ca5057aa 已推送 feature/auto-process-name，草稿PR #70 https://github.com/hjt1314/AdsAutomationLauncher/pull/70，基线 feature/named-process-stop（依赖 #68）。远端SHA及七文件范围核对通过；Issue #69 今日完成/下一步/限制已更新 https://github.com/hjt1314/AdsAutomationLauncher/issues/69#issuecomment-6365644266。最终桌面程序与ZIP保持已验收哈希，旧版保留；未合并、未部署。原 project.md +352/-1 与 deliveries/ 保持未暂存。

### 2026-11-09 +08:00 启动器低频 SSH 无效子进程自检
- 授权：用户确认将 57、77 的 SSH 自检接入既有“检测诊断”，启动器开启后每 2 分钟自动检查，连续 3 轮异常且复核确认无效后结束；随后要求 EXE 程序也提交远端。范围为 MainForm.cs、SshSelfCheckForm.cs、Services/RemoteSshSelfCheckManager.cs、本文及独立发布目录 deliveries/20261109-ssh-selfcheck。没有修改服务连接、凭据、依赖、构建配置、数据库或 OpenSSH 配置。
- 实现：每主机每轮仅一条固定指纹 SSH 连接，正常仅读取 sshd 累计 CPU/精确创建时间；3 个完整 110–300 秒间隔均达到 70% 单核才进入复核。初次建基线后约 6 分钟可能触发。忙碌、失败、暂停恢复、时间间隔异常、配置/PID/创建时间变化均重置连续证据；不重叠、不阻塞 UI。发布/重启/停止进行中或结果待确认、SQL 窗口打开或 SQL 结果待确认时跳过。
- 保护：固定服务器机器名、当前 sshd 服务直属子进程、标准 System32/OpenSSH 路径、精确 -R 命令、SYSTEM 身份、无子任务、无其他活动 SSH 连接；持有原句柄并在3秒内再次校验身份、无所有IO增量及持续高CPU后才终止。Windows可能把会话TCP归主服务，不能只看候选PID无连接；另有连接就保守跳过。当前检查链和监听主服务保护，每台每轮最多一个，失败/未知不自动重试终止。示例：4核机器某进程连续约6分钟每轮占单核70%以上，无会话无任务且全部守卫通过才处理；正常SFTP上传或任务执行会保留。
- 入口：原“检测诊断”新增SSH页，原本地进程诊断保留独立页，展示周期、下次时间、原因和最近150条记录；暂停/恢复仅当前会话有效。关闭诊断窗继续，退出启动器停止。审计按天追加至LocalAppData/AdsAutomationLauncher/ssh-self-check，处理前意图强制落盘；不可写则暂停，不自动清理旧日志。
- 验证：隔离Release构建0警告0错误，自包含win-x64发布成功。最终包DLL执行21项检查通过，其中原生组合包含13个真实进程/套接字/专属测试进程场景，覆盖精确身份、PID复用、错误身份拒绝终止、真实已持句柄终止、活动连接保护和异常输入。57、77各3轮真实采样完成（约2分钟间隔），最终包另完成真实采样；两台原生父进程/TCP探测可执行，实际主服务均返回ProtectedProcess/Skipped，没有终止线上进程。隔离WinForms已检查暂停/恢复、原诊断页和关闭，主窗最终EXE另行验收回执补充。
- 性能：最终正常采样主体57/77耗时111/33ms；PowerShell累计CPU含启动分别5125/453ms。按4核120秒折算约1.1%/0.1%整机CPU，只是短样本且不含完整SSH/安全软件开销，不能称零开销或长期保证。初版Get-Process自动加载成本已改用System.Diagnostics进程API；不为此改变既有10秒业务状态检查。
- 失败和修正：首次直接仓库构建因覆盖默认排除项包含既有obj而失败，改为只复制已跟踪源码及本任务新文件到仓外构建，没有改项目配置或删除旧产物。Windows PowerShell5.1压缩流构造语法和远端cmd的8191字符限制已在真实执行中发现并修正；最终压缩命令上限8000，真实两台通过。早期无主窗口的隔离UI不出现在窗口清单，改为可见隔离宿主验证；本任务3个遗留UI助手按路径/命令及精确创建时间核对后退出，未停止用户旧启动器。
- 发布物：ZIP含275文件，54,548,820字节；SHA256=0A267F864019AA8F038E7A633DD1763EDA388A4C89982EB311D6B75DBE4DD839；DLL SHA256=1D816A4AD6D58564216FE7A9D83C2577CE29F5B05B42B2BD030A7539E63FF1D9。ZIP解压全部文件逐一SHA核对一致，敏感配置/私钥文件排除。包内使用说明以及独立files.sha256/package.sha256一起交付；必须完整解压运行EXE，不能只拷EXE。
- Git及保留：当前feature/auto-process-name，起始HEAD74e1790；fetch后与origin同分支一致。原project.md的352新增/1删除及既有deliveries未跟踪内容保留，仅暂存本任务追加文档与明确文件；未创建Issue/分支/PR、合并或强推，推送回执另存。本轮未发现2026-11-08提交，无依据编造昨日变更。仓外证据D:/CodexTaskArtifacts/launcher-ssh-selfcheck-20261109，含源码前像、构建失败/成功日志、真实验收、ZIP核对及最终包；按可恢复规则保留，不永久删除。
- 服务：仅桌面启动器需更新；Api、Back、Job、Meta、Web无需更新。服务器无安装计划任务、部署、业务重启或SQL写入。旧启动器保留，下载完整新包并退出旧版后使用；启动器退出后不会继续巡检。
- 验收边界：用户已手动结束现场异常，未复现生产异常自动终止，长期防复发未验收；实际终止只针对本任务专属本地测试进程。不声称OpenSSH内部根因已修复，权限不足/另有会话可保守跳过。
- 最终EXE补充验收（2026-11-09 11:51–11:54 +08）：从上述已核对ZIP解压出的自包含AdsAutomationLauncher.exe真实启动，原20条服务加载正常；通过原“检测诊断”进入SSH页，未点击检查按钮即在11:53:06/08分别完成57/77采样并显示下一轮11:55:08。实际PowerShell CPU含启动5125/500ms，主体耗时114/45ms。随后通过界面正常退出测试实例，旧桌面启动器仍在；原services.json前后SHA256完全一致，未发起业务发布/停止/SQL。222旧服务器状态仍显示连接失败，未调整指纹、不属于57/77自检范围，不将其作为本功能恢复成果。


### 2026-12-03 下载期间的本地记录（原文保留）
以下为源码检出前初始化的本地记录，描述当时的未完成状态；最新状态见后续下载完成记录。

# 项目状态

- 项目：AdsAutomationLauncher
- 目标目录：D:\Lanuncher
- 来源：https://github.com/hjt1314/AdsAutomationLauncher
- 默认分支：main
- 远端 HEAD（下载前查询）：103de7c123d3f3fda558c0278fbb1ed5bb06d29c
- 当前状态：下载未完成；存在初始化的 .git 和未完成的传输文件，尚无有效本地 HEAD，源码尚未检出。尚未构建或测试。

## 变更记录

### 2026-12-03（Asia/Shanghai）首次下载与文档初始化
- 修改前状态：目标目录为空，无 project.md，无可检查的昨日项目改动。
- 用户确认：将仓库直接下载到 D:\Lanuncher，保留 Git 历史；缺少项目文档时初始化。
- 文件范围：Git 克隆生成的 .git 元数据和未完成传输文件；新增 project.md。
- 原因和摘要：尝试克隆和 fetch，遇到传输超时、early EOF、TLS 握手失败；最后一次重试无有效进展，已停止。
- 影响范围：仅本地下载目标目录；未修改仓库业务代码，未修改系统环境或持久化网络配置，未发布。
- 恢复依据：原目录为空；当前不是完整仓库，不应视为可运行项目。后续先完成 fetch 和 main 检出；检出前检查远端是否自带 project.md，避免覆盖。


### 2026-12-03 仓库下载完成
- 修改时间：2026-12-03 16:18:42 +08:00。
- 用户授权：确认将仓库下载到 D:\Lanuncher，并在首次失败后要求再次尝试。
- 修改前状态：本地无有效 HEAD，源码尚未检出；仅有未完成 Git 数据和初始化的项目文档。此前原文完整保留于上一节，另有副本 .git/download-record-20261203.md。
- 来源：https://github.com/hjt1314/AdsAutomationLauncher.git；分支 main；检出提交 103de7c123d3f3fda558c0278fbb1ed5bb06d29c。
- 文件范围：下载仓库跟踪文件与 Git 历史；仅对 project.md 追加本地下载记录及完成状态。远端文档原文保留。
- 原因和摘要：首次重试低速超时，后续连接出现 TLS 错误；使用仅对命令生效的 HTTP/1.1、OpenSSL 和低速超时设置后 fetch 成功，已检出 main 并跟踪 origin/main。未持久化这些网络参数。
- 验证：git fsck --full 通过；追加前工作区干净，HEAD 与 origin/main 一致。未构建、运行程序或执行发布。
- 影响和 Diff 摘要：仓库业务代码、项目配置和依赖与远端一致；本地差异仅为 project.md 追加记录。
- 路径说明：上文 D:\AdsAutomationLauncher 及旧用户目录是原开发环境历史；本次本地项目目录为 D:\Lanuncher。
- 昨日核对：本地首次访问前为空目录，没有本地昨日改动需要补记；远端既有历史原样保留。
- 当前状态：源码和 Git 历史下载完成，可在 D:\Lanuncher 继续工作；构建与运行环境尚未验证。

### 2026-12-04 将最新分支快进到 main
- 用户已确认：将 feature/auto-process-name 的最新代码推送到 main，保留本地下载记录并追加操作记录。
- 修改前基线：本地及远端 main 为 103de7c123d3f3fda558c0278fbb1ed5bb06d29c；本地只有 project.md 下载记录未提交。完整修改前文档保存于 .git/project-before-main-update-20261204.md。
- 昨日检查：2026-12-03 下载和文档初始化已记录；无其他未记录的本地代码或配置修改。
- 更新方式：本地 main 已快进 14 个提交到 387272359a0afb53c06c535cd8a7388fcf7b654d，与已核验的远端 feature/auto-process-name 相同，保留原提交历史。
- 文件清单：MainForm.cs、Models/ServiceConfig.cs、ServiceEditForm.cs、Services/LocalBuildManager.cs、Services/RemoteDatabaseUpgradeManager.cs、Services/RemoteDatabaseUpgradeScript.cs、Services/RemotePublishCleanupManager.cs、Services/RemotePublishManager.cs、Services/RemoteRuntimeLogCleanup.cs、Services/RemoteRuntimeMonitor.cs、Services/RemoteSshSelfCheckManager.cs、Services/SshStartupRetry.cs、SshSelfCheckForm.cs、project.md，以及 deliveries/20261109-ssh-selfcheck/ 下 ACCEPTANCE.md、AdsAutomationLauncher-20261109-ssh-selfcheck-win-x64.zip、README.md、files.sha256、package.sha256。
- 内容和影响：同步现有分支中的发布、数据库升级、运行日志清理、进程命名、SSH 自检及交付包；基线到目标为 19 文件、2230 行新增、201 行删除及新增二进制包。本次未额外修改业务实现、依赖或项目配置。
- 文档处理：远端文档与本地下载记录均完整保留；本地记录保持未提交，不包含在本次代码推送中。
- 当前状态：本地快进完成，准备普通推送 main；不强制推送、不改写历史。未执行构建、运行或部署；历史验证结果不视为本机重新验证。
- 推送完成核验（2026-12-04 09:04:53 +08:00）：普通 push 成功；重新查询 GitHub 确认 main 与 feature/auto-process-name 均为 387272359a0afb53c06c535cd8a7388fcf7b654d。本地 main 同步；代码树一致，唯一未提交变更为 project.md 本地记录。

### 2026-12-04 补充仓库首页 README
- 修改时间：2026-12-04 10:54:28 +08:00。
- 用户已确认：新增中文 README.md，追加 project.md，并将这两个文档提交、推送到 main；不修改业务代码。
- 修改前状态：main 为 387272359a0afb53c06c535cd8a7388fcf7b654d，根目录无 README.md；project.md 包含尚未提交的下载与 main 更新记录。此前记录原样保留，本次一并纳入文档提交。昨日变更已在下载记录中记载，无新增待补记项。
- 修改文件：新增 README.md；仅追加 project.md。
- 原因及摘要：为仓库首页提供用途、主要功能、Windows/.NET 环境、发布包及源码启动方式、基本操作、配置存储和目录说明。明确 SSH 自检限定服务器且可能终止异常子进程、同盘归档不释放空间。
- 核对依据：Program.cs、MainForm.cs、AdsAutomationLauncher.csproj、ConfigStore、RemotePublishManager、RemoteSshSelfCheckManager、RemoteDatabaseUpgradeManager 和既有交付说明。
- 影响范围：仅文档；未修改实现、接口、数据库、依赖或配置，未运行程序或连接业务服务器。
- 恢复依据：原始跟踪文档可从上述基线提交读取；本地既有记录保留在追加段落及 .git/project-before-main-update-20261204.md 备份中。
- 当前状态：文档已编写，待差异和链接核对；本机缺少 Git 提交姓名及邮箱，已向用户请求本次提交署名，不修改 Git 配置。
- 提交准备补充（2026-12-04）：用户再次要求推送 main；已通过已登录 GitHub 账号核验身份，采用 hjt1314 与其历史提交使用的 56643121+hjt1314@users.noreply.github.com，仅对本次命令生效。README 本地链接、编码和暂存差异检查通过；此次只提交 README.md 与 project.md，随后普通推送 main 并查询远端核验。

### 2026-12-09 服务复制功能实施
- 用户确认三字段方案：名称、本地发布文件目录（源码模式为源码目录）、服务器发布目录；其他发布配置继承。
- 基线：main / d0b9d64，起始工作区干净；2026-12-08 未发现本地遗留改动。补记：README 文档已于 2026-12-04 随 d0b9d64 推送 main，前文待提交状态为历史记录。
- 文件：MainForm.cs 新增复制入口和保存逻辑；新增 ServiceCopyForm.cs 三字段窗口与校验；project.md 追加记录。未修改模型、依赖、项目配置。
- 实现：生成新 GUID，独立复制过滤规则与发布设置，清除旧 PID/创建时间/可执行文件绑定，自定义进程名清空以跟随新服务名；保留原发布模式及连接等参数，取消不修改配置，保存仅新增配置不自动发布。
- 验证进行中：Release 构建及仓外隔离配置/UI 检查，不使用真实配置或连接业务服务器。源码恢复基线为 d0b9d64；新增窗口在该基线不存在。
- 完成时间：2026-12-09 12:18:21 +08:00。Release 构建 0 警告、0 错误；19 项隔离检查通过，覆盖配置独立性、唯一 ID、源码/已有文件/前端模式、继承设置、进程命名及绑定清除、非法输入、取消和保存按钮；默认与最小窗口截图已核对。
- 测试证据：C:\Users\12198\AppData\Local\Temp\LauncherCopyVerify-922faade0a3d457c9e5df047308b9b55，保留隔离测试源码、截图及打包输出。测试仅构造测试配置、实例化复制窗口；未启动真实主窗体、写入实际服务配置或连接服务器。
- 按既有默认交付规则完成 win-x64 自包含单文件打包，桌面新文件：C:\Users\12198\Desktop\AdsAutomationLauncher-20261209-121821.exe；SHA256：71F409015791BBBB04EF12E56FC6918DB0FC1FA29B6CE89F164A673F74F7EAB1；源包与桌面副本一致，旧文件保留。
- 当前状态：三文件功能实现及本地验证、桌面交付完成，代码尚未提交或推送。Git Diff 摘要：主窗体新增复制入口和保存处理，独立新增三字段窗口，项目记录仅追加；原服务配置与原发布逻辑保持不变。
- 分支更新准备（2026-12-09）：用户要求更新分支；远端 main 与本地基线均为 d0b9d64，无新增远端提交。本次提交范围限定 MainForm.cs、ServiceCopyForm.cs、project.md，沿用已验证的 19 项检查及构建结果，普通推送 main，不改写历史。

### 2026-12-09 CPU/GPU 历史监控实施
- 用户确认：按服务器连接采集服务 CPU/GPU，天/周/月展示，只保留最近一个月；仅启动器运行时采集，关闭期间留空。补记：服务复制功能已于本日随 c2a4857 推送 main。
- 修改前基线：main / c2a4857，工作区干净；昨日无待补记本地改动。
- 文件范围：MainForm.cs 接入每分钟采集与资源监控入口；Services/RemoteRuntimeMonitor.cs 增加内部匹配结果重载，沿用现有识别规则；新增 ResourceMonitorForm.cs、Services/RemoteResourceMonitor.cs、Services/ResourceHistoryStore.cs；project.md 仅追加。
- 实现摘要：复用已保存指纹和 SSH 认证，同连接合并只读采样；CPU 使用进程累计时间增量除以逻辑核心数，GPU 使用 Windows GPU 引擎计数器按最忙引擎展示，不支持时留空。按服务及发布目标区分历史，保存名称/百分比/状态，不保存命令行、密码或凭据。
- 图表：最近 24 小时/7 天/滚动一个月，分钟/15 分钟/小时平均曲线；缺失或超长间隔分段，不跨断线连线，保留有效样本峰值供表格及悬停显示。数据存于 LocalAppData/AdsAutomationLauncher/ResourceHistory，UTC 存储、本地时区显示。
- 保留策略：按 UTC 当前时间 AddMonths(-1) 清理，仅处理专用目录的规范监控历史文件；检查绝对路径边界、符号链接/联接点，文件锁串行访问，多实例争用时跳过并提示。关闭期间无清理进程，下一次启动/读取时清理过期数据。
- 当前状态：初版 Release 构建 0 警告、0 错误；正在进行隔离采样计算、匹配、图表和历史保留测试。未连接真实服务器，未安装代理或服务器计划任务，未修改项目配置/依赖/原业务启停流程。
- 最终验证（2026-12-09 12:44:26 +08:00）：26 项仓外隔离检查通过，覆盖滚动一个月精确截止、闰年月底、旧文件/临时文件清理、无关文件保留、未来时间拒绝、多实例锁、目录联接拒绝、重启后过期清理、CPU 核心换算/基线/PID 重用/计数回退、GPU 最忙引擎及同引擎汇总、不支持与空闲区分、原进程识别兼容、聚合平均/峰值/缺口、短暂重启会话断线及天周月界面。
- 本机 Windows PowerShell 实测采样脚本成功：16 逻辑核心、288 个进程、431 条 GPU 引擎实例、CPU 总占用计数可读；仅输出计数摘要，未保存本机命令行或访问业务服务器。真实 SSH 服务器权限、GPU 驱动及长期负载尚未联调，不能将本机采样等同线上验证。
- UI：默认和最小尺寸的天/周/月截图已检查，表格以颜色标识曲线，显示最新值、平均值、峰值及数据状态。追加实例会话标识防止重启后跨缺口连线；重复打开监控窗口会激活已有窗口。短暂的测试脚本语法及颜色计算编译错误已修正，最终构建成功。
- 验证证据：C:\Users\12198\AppData\Local\Temp\LauncherResourceVerify-9910dcb46b494e05927e8478ed563558，保留测试源码、临时数据和截图；程序源码及匹配逻辑均未针对真实配置进行远端操作。Release 构建无警告/错误，最终 win-x64 自包含单文件打包成功。
- 桌面交付：C:\Users\12198\Desktop\AdsAutomationLauncher-20261209-124426.exe；SHA256：E23D963D00641DB0C7C1FD007BFE8E302A4572E363F72E42C8C4E9671D26DC16；源包与桌面副本一致，旧版保留。
- 影响与 Diff：6 个文件（MainForm.cs、Services/RemoteRuntimeMonitor.cs、ResourceMonitorForm.cs、Services/RemoteResourceMonitor.cs、Services/ResourceHistoryStore.cs、project.md），仅新增监控、复用匹配结果、主窗体接入及追加记录；未修改模型/数据库/项目依赖/凭据/部署逻辑。仅清理专用监控目录中的规范历史与临时文件，不改现有运行日志保留策略。
- 当前状态：功能实现、26 项隔离验证和桌面交付完成；源码尚未提交或推送，远端 main 仍为服务复制提交 c2a4857。监控随启动器运行，关闭时不采集也不执行清理，再次启动/读取时清理过期数据。

### 2026-12-09 增加中文使用帮助
- 修改时间：2026-12-09 13:04:07 +08:00；用户已确认仅新增帮助文档、补充 README 入口和追加项目日志。
- 修改前状态：HEAD/main 为 c2a4857，CPU/GPU 监控的 6 文件变更尚未提交；本轮保留这些既有改动，不修改其代码。根目录此前无帮助文档.md；README 为既有用途介绍。昨日检查结果沿用本日记录，无新的未记录昨日修改。
- 修改文件：新增 帮助文档.md；README.md 添加帮助链接、复制/资源监控简介及历史发布包版本说明；project.md 追加本条。
- 内容：13 节操作手册，覆盖首次使用与路径、SFTP 认证/指纹/映射及方案套用、后端/前端两类服务与两种发布模式、复制/编辑/删除、批量任务/启停/运行日志、CPU/GPU 天周月监控、SQL 上传执行和服务器配置格式、历史可恢复归档、SSH 自检、配置迁移与常见问题。
- 核对与边界：按当前窗口及服务代码核对字段和按钮；明确导入替换列表、SQL 已提交变更不自动回滚、归档不释放空间、运行日志五天展示与监控一个月保留分别处理、连接方案修改需重新套用。示例均为示意服务器/路径，没有实际凭据。监控章节对应本地新增功能，不宣称旧发布包包含它。
- 验证：README 与帮助文档的 20 个链接/目录锚点及 UTF-8 文本检查通过；SQL 示例按现有服务器配置字段核对；仅文档改动，不重复构建、不运行程序或连接服务器、不重新打包。
- 恢复与 Diff：README 原版可从 c2a4857 读取；帮助文档此前不存在；项目记录仅追加，保留前序监控记录。当前文档和此前监控代码均尚未提交或推送。
- 拆分提交（2026-12-09）：用户明确要求分开提交到 main；已将 CPU/GPU 监控源码及对应记录提交为 b83c98e（6 文件），帮助文档、README 及本节记录作为独立文档提交。提交前远端 main 为 c2a4857，无新提交；保留全部既有日志，不改写历史。本轮无代码改动，沿用既有 26 项检查及构建结果；两次提交完成后普通推送并核验远端。

### 2026-12-09 GitHub 授权与按服务 Actions 发布实施
- 用户已确认：采用 GitHub App 设备码授权；每个服务选择账号、仓库、固定分支、工作流和仓库项目文件/目录，触发 Actions 发布并查询状态。实际构建、服务器密钥和部署由工作流处理。
- 基线：main / ef63ba386a1be56470ccccc7123a546782a123f7，开始时工作区干净。补记：监控 b83c98e 和帮助文档 ef63ba3 已分别提交并推送 main；昨日核对沿用本日记录，无待补记改动。
- 文件范围：Models/ServiceConfig.cs；新增 Models/GitHubPublishSettings.cs、Services/GitHubAccountStore.cs、Services/GitHubRunStore.cs、Services/GitHubApiClient.cs、GitHubAccountForm.cs、GitHubServiceForm.cs、GitHubPublishForm.cs；MainForm.cs、ServiceEditForm.cs、ServiceCopyForm.cs 接入；README.md、帮助文档.md 和本日志同步说明。
- 实现：独立 DPAPI 账号存储，设备码授权无需 Client Secret；服务绑定兼容旧配置且复制不共享实例；浏览仓库、固定分支和项目目录；检查默认/固定分支工作流；请求前持久化任务并原子认领，不自动重试 POST；已知运行按 ID 查询，响应丢失须人工核查，阻止同服务/同目标重复请求。
- 边界：不自动安装 GitHub App、不创建或修改实际 Actions 工作流，不传递 SFTP 密钥，不执行真实发布；不改 .csproj、依赖版本、数据库和系统设置。凭据到期后重新授权，不保存刷新令牌；关闭启动器不会取消 GitHub 运行。
- 当前状态：源码实现进行中，待构建、隔离 HTTP/持久化/UI 验证及桌面单文件打包；本轮未提交或推送。恢复依据为上述基线，新增文件在基线中不存在；历史记录全部保留。
- 验证完成（2026-12-09 14:17 +08:00）：Release 构建 0 警告、0 错误；51 项隔离检查通过，覆盖旧配置兼容、输入映射与非法路径、DPAPI 密文和过期、重授权稳定账号引用、跨实例去重及发送前持久化、固定分支请求体、运行 ID 精确关联、HTTP 204/403/500/断网状态、禁止重复 POST、断电中间状态、完成状态解锁、错误分支拒绝、分页、设备授权 slow_down/取消/过期/拒绝、文件锁与损坏文件保留、编辑取消和深复制、导出无令牌及四个窗口默认/最小尺寸渲染。
- UI 复核：调整授权窗口使取消按钮固定可见后，8 项配置/窗口检查再次通过；截图已目视核对。验证过程仅使用仓外测试数据及模拟 HTTP，无真实 GitHub 令牌、仓库变更或服务器操作；分页模拟脚本初版匹配条件已修正，产品分页代码未受影响。
- 证据目录：C:\Users\12198\AppData\Local\Temp\LauncherGitHubVerify-555b31e84108453cb425ad08d2974f15，含隔离测试源码、数据、窗口截图和 publish 产物。14 文件 UTF-8、帮助目录锚点及 git diff --check 通过；未启动真实主窗体或修改用户服务配置。
- 打包：win-x64 自包含单文件发布成功，按既有交付规则生成新桌面文件，旧文件保留。实际 GitHub App 安装、设备授权和业务工作流仍待用户配置联调，未宣称真实部署已验证。
- Git Diff 摘要：共 14 文件；新增 7 个 GitHub 模型/API/存储/窗口文件，修改主窗体、服务模型、编辑和复制共 4 个接入文件，更新 README、帮助文档、project.md 共 3 份文档。原 SFTP 路径保持，仅增加同服务 GitHub 待处理任务的互斥检查；无 .csproj、依赖、数据库或系统环境改动。
- 当前状态：本地实现、隔离验证、说明文档及桌面交付完成；修改尚未提交或推送，HEAD/main 仍为 ef63ba3。授权凭据不随服务导出；工作流负责实际构建与部署，未自动创建或执行工作流。
- 桌面交付：C:\Users\12198\Desktop\AdsAutomationLauncher-20261209-141715.exe；SHA256：49F27E581576EFB33CD240D09AF0BFFBC0CF1F5300B4F13AE766C119E3A39B6A；大小 122891128 字节，源包与桌面副本一致。
- 提交交付（2026-12-09）：用户明确要求推送到 main。提交前 fetch 核验本地 HEAD 与 origin/main 均为 ef63ba3，无远端新增提交；本次范围限定上述 14 文件，沿用已完成的构建、51 项隔离检查及 UI 复核结果。采用普通提交和推送，不改写历史；推送后核验本地与远端提交一致。测试目录、凭据、运行配置及桌面 EXE 不纳入源码提交。

### 2026-12-09 自用 GitHub 本机网页授权
- 用户已确认网页同意后自动完成授权，并说明没有域名、仅自己使用。沿用已确认的授权改造，采用启动器内的本机回调，不新增公网后端项目，不修改 .csproj 或依赖。
- 修改前基线：main / 9cd963cb613272ab319694edb8d84665cb9b21c4，工作区干净；补记上一版 GitHub 功能已推送并核验 main。昨日检查沿用本日记录，无未记录改动。
- 文件：GitHubAccountForm.cs 增加网页授权及 App 配置入口，保留设备码备用；Services/GitHubApiClient.cs 增加授权码兑换；新增 GitHubAppSettingsForm.cs、Services/GitHubAppSettingsStore.cs、Services/GitHubLoopbackAuthorization.cs；更新 README.md、帮助文档.md；project.md 仅追加。
- 实现：自有 App 的 Client ID/Client Secret 首次在本机设置，按 Client ID 隔离保存，Secret 使用当前 Windows 用户 DPAPI 加密；沿用已有账号 ID 与服务绑定。本机只在授权期间监听 127.0.0.1 固定可配置端口，默认回调 http://127.0.0.1:43821/github/callback；使用随机 state 与 PKCE，限制回调路径/Host/方法/长度，取消、失败和超时后关闭监听。浏览器不显示令牌或授权码。
- 影响：仅 GitHub 授权入口和专用 App 配置，不改变服务发布工作流、SFTP、CPU/GPU 或数据库逻辑；不把 App 密钥写入源码、服务导出或 EXE，不修改防火墙、系统环境或 GitHub App 实际设置。
- 当前状态：实现完成待构建和隔离 HTTP/回调/UI 验证；真实 App Client ID/Secret 尚未配置，不执行实际授权、Actions 发布或业务服务器操作。恢复依据为上述提交，新模块在基线中不存在。
- 验证完成（2026-12-09 15:27 +08:00）：Release 构建 0 警告、0 错误；48 项隔离检查通过，覆盖 App 密钥 DPAPI/同 ID 保留/不同 ID 隔离/端口校验/清除范围/损坏配置保留、旧账号引用复用、真实本机 TCP 回调收发、随机 state 和 PKCE 对应、错误 state/重复参数/路径/Host/方法拒绝、8 KiB 请求上限、响应不回显授权码、单次 HTTPS 兑换、拒绝授权、等待或半开连接时取消、端口占用、浏览器启动失败、监听释放和可读 OAuth 错误。
- UI：授权窗口和首次配置窗口的默认/最小尺寸截图已核对；修正状态区随窗口剩余空间布局后，5 项 UI/配置检查再次通过。App 密钥不会回填为明文；取消设置窗口保留旧配置；文件 UTF-8、帮助锚点及 git diff --check 通过。
- 测试边界和证据：仅在回环地址使用隔离测试数据、模拟 GitHub HTTP；未调用真实 GitHub 授权或 Actions，没有实际 App 密钥，不连接业务服务器，也未启动主窗体的巡检。测试源码、配置、截图及 publish 产物保留于 C:\Users\12198\AppData\Local\Temp\LauncherWebAuthVerify-5dea7f485c434d6492c0b6786d0d0155。五分钟等待上限由代码设置；取消路径已实测，没有运行五分钟空等待测试。
- Diff 与影响：8 文件，2 个现有授权代码文件局部修改，新增 3 个 App 配置/窗口/本机回调模块，更新 3 份文档；服务模型、工作流触发、SFTP、项目文件和依赖未改动。实际配置需由用户在程序中填写并在 GitHub 登记同一回调地址，真实授权仍待该配置后联调。
- 当前状态：本地实现、构建、48 项隔离检查及 UI 复核完成，win-x64 自包含单文件已交付；尚未提交或推送，本地 HEAD/main 仍为 9cd963c。旧 EXE 保留，无 App 密钥或测试数据进入源码。
- 桌面交付：C:\Users\12198\Desktop\AdsAutomationLauncher-20261209-152714.exe；SHA256：88A6C801782FA75A9FEF8ECBFF9799C62415BEC8CE0D3F53C95CD4D7AB716BDC；大小 122915704 字节，源包与桌面副本一致。
- 提交交付（2026-12-09）：用户要求“推送到 mian”，按既有目标 main 执行。提交前 fetch 核验 HEAD 与 origin/main 均为 9cd963c，无远端新增提交；提交范围为上述 8 个文件，沿用已完成的构建、48 项隔离检查和 UI 复核结果。普通提交与推送，不改写历史；随后查询远端提交并核验工作区。测试数据、运行配置、密钥和桌面 EXE 不纳入提交。

### 2026-12-09 自检修复 1：配置损坏保护与空列表保留
- 用户授权：分别修复自检问题，并分别提交、推送到 main；起始基线 d51538f，本地与 origin/main 一致且工作区干净。前序本机授权已推送，昨日核对沿用本日记录。
- 文件：Services/ConfigStore.cs、Program.cs、project.md。区分文件缺失与损坏/不可读；空列表 [] 正常加载，只有两处文件都不存在时生成默认服务。启动读取失败显示可读提示并停止，不覆盖损坏文件。
- 保存：先校验所有原文件，再写同目录 pending 文件；每个现有目标通过 File.Replace 原子替换，并保留 services.json.<UTC时间>-<唯一ID>.bak。相同内容不重复写入或备份；便携配置仍优先，写入中断留下 pending 供核查，不自动删除数据。
- 验证：Release 构建 0 警告/0 错误；16 项仓外隔离检查通过，覆盖首次初始化、空列表重载、备份内容、无变化不重写、主配置/便携配置损坏、写前双目标校验、有效便携优先、空便携优先、null 根节点和不可读路径。证据：C:\Users\12198\AppData\Local\Temp\LauncherAuditFixVerify-95a0858620c24e7caad54843ec206e9c。
- 影响与恢复：只改变配置 I/O 保护和启动错误展示，配置结构、服务业务逻辑、依赖及服务器均不变；源码恢复基线 d51538f，运行配置可由新生成备份恢复。隔离测试未读写实际服务配置。
- 当前状态：第 1 项修复验证完成，单独提交并普通推送 main；其余修复随后分别处理，最终统一生成包含全部修复的桌面 EXE。

### 2026-12-09 自检修复 2：配置空值校验与监控异常恢复
- 修改前基线：cebdf1f；第 1 项配置保护已独立提交并推送 main。本项按用户授权单独处理。
- 文件：Services/ConfigStore.cs、Services/RemoteResourceMonitor.cs、MainForm.cs、project.md。
- 内容：加载、保存和导出统一检查服务项、Publish/GitHub 对象、过滤列表及字符串字段的显式 null；旧配置省略字段仍使用默认值，缺失 Id 仍自动生成。导入先校验并保存成功，再替换内存服务列表，失败不注入异常对象。监控快照移入 try/finally，配置异常也释放忙碌状态并报告下轮重试。
- 验证：当前源码构建成功；17 项隔离检查通过，覆盖各层 null、旧配置兼容、重复 Id、非法导出、原文件保留、快照异常后的忙碌释放和下一次成功采样，以及空列表兼容。实际服务配置、SSH 和 GitHub 均未访问；监控测试使用仓外独立历史目录。
- 影响与恢复：仅配置边界校验、导入更新顺序和监控失败恢复；不修改模型字段、业务参数、依赖和服务器。源码恢复点 cebdf1f；测试证据沿用 LauncherAuditFixVerify-95a0858620c24e7caad54843ec206e9c 目录。
- 当前状态：第 2 项验证完成，独立提交并普通推送 main，后续任务继续分别处理。

### 2026-12-09 自检修复 3：GitHub 历史任务可恢复与配置操作互斥
- 修改前基线：7d6e2c1，第 2 项已独立推送 main。本项按用户授权处理任务记录失去入口的问题。
- 文件：MainForm.cs、GitHubPublishForm.cs、Services/GitHubRunStore.cs、帮助文档.md、project.md。
- 内容：删除服务前检查该服务未结束 GitHub 任务；导入替换前检查全部未结束任务，确认对话框后再次核对。新增“GitHub 任务”全局窗口，无需原服务存在即可查询历史；服务窗口同时显示相同发布目标的旧记录。任务名称包含原服务名，按记录中原仓库/授权查询。
- 恢复：未知运行继续采用关联 ID/核查无运行；已有 ID 但原运行无法查询时，可在明确人工确认远端已结束后标记 acknowledged，保留记录且不伪装为发布成功，不停止远端任务。全局窗口不提供触发发布按钮。
- 验证：Release 构建 0 警告/0 错误；14 项隔离检查通过，覆盖服务/全局互斥、无关服务不阻塞、删除遗留记录检索、同目标阻塞与核查后恢复、修改目标后保留原历史、全局窗口无发布入口、记录保留和损坏文件保守阻止。两个窗口最小尺寸截图已检查；未触发真实 GitHub 请求或发布。
- 影响与恢复：仅任务检索、配置操作保护和人工核查入口，原发布请求和结果判断不变；源码恢复点 7d6e2c1，历史 runs.json 不自动删除。证据沿用 LauncherAuditFixVerify-95a0858620c24e7caad54843ec206e9c。
- 当前状态：第 3 项验证完成，单独提交并普通推送 main。

### 2026-12-09 自检修复 4：刷新 GitHub 选项保留服务绑定
- 修改前基线：207ef86，第 3 项已独立推送 main；按用户授权修复读取列表意外清空已选配置。
- 文件：GitHubServiceForm.cs、project.md。程序刷新 ComboBox 选项期间暂时屏蔽联动清空，保留已有仓库、固定分支、工作流和项目路径；真实用户更换仓库/分支仍按原规则清空依赖项。先枚举选项再修改控件，避免枚举失败留下半更新状态。
- 验证：8 项真实创建句柄并显示窗口的隔离检查通过，覆盖重复刷新、选项缺失不擅自切换分支、空列表保留、枚举异常后恢复，以及真实仓库/分支修改联动；当前源码 Release 编译通过。测试目录沿用 LauncherAuditFixVerify-95a0858620c24e7caad54843ec206e9c，未请求真实 GitHub API。
- 影响与恢复：仅窗口选项刷新，不改变绑定模型、校验规则或发布流程；恢复点 207ef86。固定值已被远端删除时保留原值，仍由现有配置检查和发布前校验提示错误。
- 当前状态：第 4 项完成，独立提交并普通推送 main；接下来按用户明确同意升级 SSH.NET，作为第 5 个独立提交。

### 2026-12-09 自检修复 5：SSH.NET 安全版本升级及完整交付
- 修改前基线：8eb5820，第 4 项已独立推送 main。用户明确同意将 SSH.NET 2025.1.0 升级到 2026.0.0，并作为第 5 个独立提交；本项仅修改 AdsAutomationLauncher.csproj 的该依赖版本及追加 project.md。
- 原因：NuGet 扫描原版本报告 GHSA-q939-rpr3-3284、GHSA-mggc-4xg6-vcxf 两项高危公告，官方标记修复版均为 2026.0.0。公告涉及 ScpClient，本项目实际使用 SshClient/SftpClient，未发现 ScpClient 调用，未宣称已经证明本项目 SFTP 路径可利用。官方资料：https://github.com/sshnet/SSH.NET/releases/tag/2026.0.0 、https://github.com/sshnet/SSH.NET/security/advisories/GHSA-q939-rpr3-3284 、https://github.com/sshnet/SSH.NET/security/advisories/GHSA-mggc-4xg6-vcxf 。
- 验证：还原成功，Release 构建 0 警告/0 错误，无需修改现有 SSH/SFTP 调用；包含传递依赖的 NuGet 漏洞扫描当前未发现易受攻击包。升级后重新运行网页授权 48 项、GitHub 功能 51 项、资源监控 26 项，及本次配置持久化 16 项、空值/监控恢复 17 项、任务恢复 14 项、下拉刷新 8 项，共 180 项隔离检查全部通过。
- 测试边界：使用仓外临时目录、模拟 GitHub HTTP、本机回环回调及测试窗口，不读写真实服务配置、不启动主窗体、不连接业务 SSH/SFTP、不执行真实授权或 Actions 发布。生产服务器兼容性仍需实际连接验证；漏洞扫描结论以当前源公告为准。
- 桌面交付（2026-12-09 19:42:54 +08:00）：win-x64 自包含单文件打包成功，包含全部五项修复；C:\Users\12198\Desktop\AdsAutomationLauncher-20261209-194254.exe，大小 123161977 字节，SHA256 0DBC704637FDC999966D559511DEF626823D4DBBCFF0BE9976B38668732F937C。源包和桌面副本哈希一致，旧 EXE 保留。
- 影响与恢复：本提交影响 SSH.NET 运行库，不改变 .NET 目标版本、业务配置、DTO、数据库或发布流程；源码恢复点 8eb5820，上一版 EXE 保留。测试与打包证据位于 LauncherAuditFixVerify-95a0858620c24e7caad54843ec206e9c 及前述各功能验证目录，不纳入 Git。
- 总体 Diff：四项功能修复涉及 Services/ConfigStore.cs、Program.cs、Services/RemoteResourceMonitor.cs、MainForm.cs、Services/GitHubRunStore.cs、GitHubPublishForm.cs、GitHubServiceForm.cs，帮助文档同步任务恢复说明；第五项仅升级项目依赖，每次记录均追加保留。前四提交为 cebdf1f、7d6e2c1、207ef86、8eb5820。
- 当前状态：五项实现、180 项隔离检查和统一桌面交付完成；本项独立提交并普通推送 main，随后核验远端 SHA 和工作区状态。
