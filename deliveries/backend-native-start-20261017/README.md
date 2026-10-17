# 后端原生启动修复

Issue #59。仅修改匹配已部署独立Agent源码的Services/RemotePublishManager.cs与local-agent/PublishFlowSelfTest.cs，追加project.md。source为这两份最终文件，changes.patch相对于当前已安装配套源码，source-manifest.json记录修改前后SHA。桌面主目录同名实现与独立Agent配套版本不同，本交付保留已部署SQL定时备份和终止发布基线，不以混合桌面源码覆盖。

后端上传独立原生启动helper，复用现有Prepare/Commit，保存PID、创建时间和启动双流；响应未知或进程退出而无终态保持Pending，不重发。静态前端、完整业务Worker、取消及原查询保持。无配置、依赖、接口或数据库结构变更。

最终自包含Agent的800项完整、59项发布、21项维护检查通过。更新助手41项与实际计划schema12项通过；首轮任务名下划线校验错误发生在任何停止/更新动作前，原失败和旧包保留，R2仅修正该助手，不改变275项Agent字节。

运行包及完整配套源在工作输出AdsLauncher-Agent-NativeStart-20261017-R2.zip，351文件，53,419,939字节，SHA256 2c331ae49e6d07f66dbac301f04ac4119512bd72c5fac3f5fa8eb99231f5a615。全部CRC/流SHA及275项程序清单通过。

目标D:\AdsLauncherServer\agent，使用原Administrator正常drain/stop和同卷可恢复切换，保留原Pending d8185e43-bec0-4f69-b48c-dee655fc8a0c及全部任务收据，不解除或重放。Web、运行配置、业务进程及数据库备份任务保持。恢复只能换回程序并沿用当前data，不覆盖历史。现场验收另追加最终证据；本说明不代表现场已完成。未做OS重启或数据库恢复演练。

最终现场结果：已安装并于10:42:52恢复接单，Agent PID10700。真实隔离发布成功和首状态前提前退出保留Pending两场景通过，最终10项保护检查通过；原162任务和Pending记录保持。详见server-verification.json与independent-runtime-proof.json。原Pending仍阻止新业务操作，其解除需要单独授权。
