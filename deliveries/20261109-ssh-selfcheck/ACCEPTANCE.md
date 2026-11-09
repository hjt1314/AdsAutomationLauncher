# 最终 EXE 验收补充

2026-11-09 11:51–11:54（Asia/Singapore），实际从本目录 ZIP 解压的完整自包含 EXE 启动主窗，原20条服务配置加载，通过原“检测诊断”打开新增SSH页。
无需点击手动检查，11:53:06 / 11:53:08自动取得57 / 77的结果，下一次显示11:55:08。随后正常关闭测试实例；旧桌面启动器保留，services.json前后SHA256一致。
本轮未终止任何生产SSH或业务进程，未重启/部署业务服务。真实异常已被用户手动结束，自动终止生产异常和长期复发尚未验收。
源码变更：MainForm.cs接入计时和诊断入口；SshSelfCheckForm.cs提供状态/暂停/恢复/原诊断页；Services/RemoteSshSelfCheckManager.cs负责低频采样、连续证据、安全复核和审计；project.md仅追加本次记录。
完整包依README方式解压使用。二进制文件逐个SHA256见files.sha256，ZIP SHA256见package.sha256。此补充文件未改变已验证ZIP字节。
