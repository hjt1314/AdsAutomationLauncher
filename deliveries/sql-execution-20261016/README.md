# SQL上传执行兼容性修复

57 Agent已更新为8f2b31093d7b5a93829fa4d2dfa601f2473a3112452ed13e74bc29efc7534550并恢复接单。真实只读请求7fec45959f8c499886a15dd654b4b211成功：磁盘Succeeded / Success=true / Pending=false、SQL退出0，runner/request/输入哈希一致。[查询原测试表和迁移记录](query-success.sql)。

修复多余参数引号、中文/GBK识别、状态标志和原子保存共享冲突；提交后状态未知保持Pending，不重发SQL。两产品文件+44/-11，含保留已安装CRLF边界；两测试文件在source/web/local-agent，清单见source-manifest.json。请使用PR #55 / 5f328b35302017d0059e96e638d4ae13514fc4ad的匹配源码，保留取消和维护实现。

最终包本地769/37/21通过；服务器SQL定向85、维护21及真实SSH/SFTP取消三阶段通过。服务器全量与取消CLI的旧2秒PowerShell读取异常夹具未通过，原报告保留；不能称所有服务器自检通过。登录后Web手动SQL点击、系统重启、DB恢复演练未执行。

包AdsLauncher-SqlExecutionFix-20261017-R2.zip，53339746字节，SHA256 fb6f29cfdc48d6c7324a9e7c3a17fbf8e442d69c40f250ce0fd1fb19fa86feb3。334项ZIP和逐文件SHA通过，275个Agent文件仅DLL/PDB变化。[现场记录](server-verification.json)、[SQL原始成功状态](native-sql-receipt.json)、[包校验](package-verification.json)。

仅更换D盘AdsLauncherServer/agent，Web/API/nginx身份及144条原任务完整行哈希不变。原程序D盘.AdsLauncherSqlFix-20261016-a5d8196f/backup/agent，第二轮关键状态与SQLite在同名-r2/backup；回退先空闲暂停、保存当前data，正常stop后仅恢复程序，沿用最新收据。全部产物保留。

原建表请求4375e77f21a94423abc9c1cff9d4cbc4和D盘12841372160字节备份已核实；原COPY_ONLY/CHECKSUM/VERIFYONLY通过，未恢复演练。本轮没有整库备份、DDL/DML或真实业务发布；2899只读原请求仅Acknowledge，未重放。Issue #54，下一步审阅PR，并另行确认Web登录后入口验收范围。
