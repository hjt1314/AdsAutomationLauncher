# 发布流程与主动终止

关联 Issue #53。发布继续使用固定的最新提交和完整构建包，不做增量文件比较。移除打包到上传之间的同步归档等待，归档与后端租约清理成为串行空闲维护。普通发布和 Git 发布可请求取消；收到请求不等于停止，必须确认本任务进程组或远端执行器已停止才写终态，结果不明保留 pending。

## 源码边界

本项目现有 Web/Agent 随交付包维护。此次沿用线上 NoMemoryGate Agent 和配套 Web 源码；仓库桌面端 RemotePublishManager 还含未部署的自动清理代码，不能用其替换线上匹配源。本目录 changes.patch 提供相对于实际部署源码的完整、可复现变更，source-manifest.json 提供前后 SHA256。完整匹配源码在最终 ZIP 的 source 中，未将无关桌面代码混入本次交付。

changes.patch 为 LF 归一化的审阅差异。运行 apply-source-patch.py，传入包含 shared-launcher/web 的实际基线目录和一个全新输出目录；脚本先验证 beforeSha256，在副本中应用补丁，再按 source-formats.json 恢复最终换行格式并核对全部最终 SHA256。它不会修改基线。不能直接将此补丁套到不匹配的桌面端源码。

## 修改文件

- shared-launcher/Services/LocalBuildManager.cs
- shared-launcher/Services/PublishCancellation.cs
- shared-launcher/Services/RemotePublishManager.cs
- shared-launcher/Services/SshStartupRetry.cs
- shared-launcher/Services/UpdateManager.cs
- web/app/api/agent/sync/route.ts
- web/app/api/tasks/[id]/cancel/route.ts
- web/app/dashboard.tsx
- web/app/git-panel.tsx
- web/lib/agent-store.ts
- web/local-agent/AgentRunner.cs
- web/local-agent/BackendReleaseRunner.cs
- web/local-agent/BackgroundMaintenanceSelfTest.cs
- web/local-agent/BuildWorkspaceArchive.cs
- web/local-agent/FrontendGitBuild.cs
- web/local-agent/GitSource.cs
- web/local-agent/GitSourceSelfTest.cs
- web/local-agent/JobJournal.cs
- web/local-agent/Program.cs
- web/local-agent/PublishCancellationSelfTest.cs
- web/local-agent/PublishFlowSelfTest.cs
- web/tests/publish-cancel-ui.mjs
- web/tests/publish-cancel.mjs

共 23 个产品/测试文件，源码补丁 +1868/-143 行；配置、依赖版本及数据库迁移没有变更。

## 验收与影响

- 原离线自检 684 项通过；最终 ZIP 提取的 Agent 发布流程 37 项通过。
- 最终 Agent 后台维护 21 项通过，覆盖坏队列记录、pending 门控、配置变更、串行及停机后恢复。
- 两轮实际 .NET/Node 构建、打包、归档与产物使用 12 项通过；部署还会在原 Administrator 下验证最终安装包。
- Web 取消 Route/SQLite 112、原手动解除 120、SQLite 129、Chrome 取消 21、原重试 24、最终成品 HTTP 62 项通过。
- 57 独立 C:/Web/.LauncherPublishFlowFixture-d43062d07766429d9bd8c9c9c18ad1ab 实测：SFTP 上传取消、SSH 远端合作取消、取消后完整重发均通过，重发文件 SHA256 一致。
- 未执行真实业务发布或 SQL。实际业务负载性能、操作系统重启不在本次验收中。
- 影响范围是 Launcher 发布任务生命周期、取消控制和发布后维护；停止按钮不用于停止正常业务服务，不取消 SQL 批次。
- 完整包 SHA256 与字节数见 delivery.json。程序回退只恢复旧 Web/Agent，继续使用当前配置、SQLite、密钥和 Agent 收据。

服务器更新结果、备份位置和启动校验记录会追加到 project.md。

## 服务器安装结果

57已于2026-10-16T15:20:30.806Z完成安装。原账户、原SQLite两轮启动分别47/47项通过，最终Agent37/21/12项现场功能检查通过，接单已恢复。144条原任务及迁移保持不变，业务API和Nginx原进程未重启。

完整旧程序和关键状态备份：`D:\.AdsLauncherPublishFlow-20261016-90a89e\backup`。现场回执见server-verification.json；真实隔离SSH/SFTP三阶段验证见remote-cancel-verification.json。安装过程中的超时、续装、暂存文件和日志均保留。未执行真实业务发布/SQL、系统重启或生产登录后人为点击。

PR：https://github.com/hjt1314/AdsAutomationLauncher/pull/55（基于PR #52）。
