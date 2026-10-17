# 手动 SQL 与定时备份变更

关联 Issue #57。基于 57 已部署的发布取消与 SQL 修复配套源码，修改独立 Web/Agent 源码；本目录保存受影响文件，不是桌面项目的直接源码替代。

- 手动 SQL 新计划直接上传后执行，旧计划和 Pending 请求不能重放。
- 独立 Windows 任务按新加坡日期每天首次完整备份，后续每两小时差异；验证成功才登记基线。旧备份不自动删除。
- 后端一键发布原有备份流程、运行配置、依赖与业务数据库结构未改变。

本地验证：Agent 自包含发布及 800 项自检；Web /launcher 构建和 SQL 路由/SQLite 72 项；备份 Windows PowerShell 5.1 共 199 项。现场结果见 project.md 后续记录和单独收据。没有把这些离线检查当作真实备份或 Web SQL 成功证明。

完整源码和可运行包存放在当前任务工作目录 launcher-scheduled-backup-20261017；本目录 source 文件与 source-manifest.json 可独立核对本次文件变更。恢复时只恢复程序并沿用最新 data/状态，不用旧数据覆盖已执行任务。
