# Web 独立手动 SQL

当前手动 SQL 与后端一键发布均限定业务数据库 **EDY_DEV**，代码来源仍为 main。Agent 拒绝其他登记库名，服务器预检与执行再次核对实际实例及 DB_NAME()；不通过时停止。脚本须以 EDY_DEV 为目标，不应切换到其他数据库或使用跨库对象；执行账号权限也应限制到该实验库，程序不修改现有权限。

网页侧栏新增“SQL 脚本”。它与“后端一键发布”的版本增量流程独立，手动执行不会发布或重启业务服务。

## 使用步骤

1. 选择具体服务分组，选择登记为数据库服务器连接的服务。
2. 选择“本地上传”，或从该服务已关联仓库的 main 读取 SQL 清单。Git 脚本固定到读取时的提交；预检前 main 变化须重新核对。
3. 选择 1–20 个 UTF-8 SQL，单个最大 1 MiB、总量最大 4 MiB。预览并调整顺序；预检后的文件、顺序和哈希固定，修改须建立新任务。
4. 点击“上传并预检”。此时不运行所选 SQL；执行端检查 SSH、数据库实际实例/库名、独立备份目录、服务器 SQL 配置及 sqlcmd。
5. 预检通过后 15 分钟内点击“确认并执行 SQL”，再次核对数据库和文件顺序并勾选确认。
6. 执行端直接向独立脚本目录上传并按顺序发送一次 SQL 请求，不在手动执行前等待数据库备份。文件不上传到业务程序目录；数据库备份由独立计划任务执行。
7. 页面展示逐文件结果。一个文件失败即停止后续文件；此前已提交变更不会自动回滚或恢复旧备份。

支持纯 T-SQL 与 GO，不支持 SQLCMD 的 :r、:connect、!! 等指令。手动流程沿用原 sqlcmd 执行器，各文件是独立连接；跨文件事务不能被当成一笔事务。全自动增量仍使用原 ADO.NET 与迁移历史，两条流程互不替代。

同一任务只执行一次，网络断开或 Agent 重开后查询原请求，不重放 SQL。失败后再次执行需建立新预检任务并重新确认；手动脚本不会写入自动迁移历史，因此新任务可能重复已提交的变更，需先核查。

更新前已预检但未执行的旧任务不直接执行，需重新上传并预检。旧备份或 SQL 已在执行、结果待确认的任务仍只查询其原始票据，不创建替代请求。旧成功记录保留原含义。本次仅改变独立手动 SQL；后端一键发布原有备份流程保持不变。

## 独立定时备份

`Register-DatabaseBackupTask.ps1` 注册独立 Windows 计划任务，调用 `Invoke-DatabaseBackup.ps1 -Mode Auto`。按新加坡日期每天首次运行建立普通完整备份，随后每两小时执行差异备份；首次完整备份须通过 CHECKSUM 与 RESTORE VERIFYONLY 才能成为本任务认可的差异基线。完整备份不使用 COPY_ONLY。旧 COPY_ONLY 备份仍保留，但不能作为此差异链的基线。

脚本只在服务器读取既有 `D:\AdsLauncherServer\data\sql-runner.json`，验证实际实例与 EDY_DEV。57 服务器备份写入 `D:\SqlBack\LauncherSelfCheck-20261016-a5d8196f`，任务状态和日志写入 `D:\AdsLauncherServer\data\scheduled-backup`。每次使用唯一文件名，原备份和历史记录不自动删除。磁盘不足、基线不匹配或验证失败时记录失败并停止本轮备份，不把未验证文件作为成功备份。

任务使用互斥锁与计划任务 IgnoreNew 防止重叠。定时备份独立于网页 SQL 队列；备份失败不回滚或伪造 SQL 结果，SQL 成功也不代表最近一次备份成功。恢复时需要对应的完整基线和选定差异备份；VERIFYONLY 不等同于实际恢复演练。

## 一次性执行端登记

优先读取 Agent 实际 state-dir 下的 manual-sql.json；不存在时复用 backend-release.json 中匹配 groupId 和 sqlServiceId 的唯一数据库登记。网页不填写或传递数据库密码，不自动创建账号、更改权限或配置。

```json
[
  {
    "groupId": "<网页环境分组编号>",
    "sqlServiceId": "<用于连接数据库服务器的现有服务编号>",
    "database": {
      "configurationPath": "D:\\SqlRunner\\sql-runner.json",
      "expectedServer": "<实际 SQL Server 实例>",
      "expectedDatabase": "EDY_DEV",
      "backupDirectory": "D:\\SqlBackups"
    }
  }
]
```

服务器 sql-runner.json 放在程序、脚本上传与执行目录之外，采用原手动执行器的格式：

```json
{
  "ConnectionString": "<仅在服务器填写，明确数据库、认证和加密设置>",
  "SqlCmdPath": "<服务器实际可执行的 sqlcmd.exe 绝对路径>",
  "InputCodePage": 65001,
  "QueryTimeoutSeconds": 300
}
```

定时备份要求 SQL Server 与执行脚本位于同一 Windows 机器。备份目录事先存在，SQL Server 服务身份有写权限，任务身份可核查文件。手动 SQL 预检继续核验登记目录与实际数据库。sqlcmd 必须支持服务器配置要求的连接和加密参数；缺少或不支持则预检停止，不降低 TLS 或连接校验。

## 更新与恢复

本次 Web 与 Agent 必须一起更新，Agent 心跳需要 manual-sql-v1。使用 /launcher 构建包，保留原 Windows 用户、data、SQLite、密钥、DPAPI 和 Agent state-dir。更新前确认没有 queued/running/pending 任务，正常停止组件及其自动拉起入口，备份后替换，先用原宿主 --check 再启动到 READY。

Web 自动应用 SQLite 0008，旧 Web 不能直接与新版结构混用；程序回退需核对结构兼容性，不能覆盖当天数据库。SQL 原请求和状态文件保留，不允许删除待确认记录绕过阻塞。

本机模型与浏览器测试不代表已在真实服务器执行 SQL。首次使用须核实实例、库名、权限、sqlcmd 和备份，再在独立实验库演练备份、失败停止及查询恢复；数据库备份还须恢复到新测试库验证。
