# 小橘 · Xiaoju for Mac

一颗可拖动的桌面小橘子。打开就记录，退出就停止。它让你在本机保留工作画面，便于日后回看。

A local macOS desktop recorder. **Launching the app starts screen capture once permission is granted.** Click the orange and choose **退出小橘** to quit. The app uses no remote service.

## 使用

1. 打开小橘，按 macOS 提示允许屏幕录制。小橘默认出现在屏幕右下角，按住拖动可以换位置。
2. 红色 **REC** 表示记录模式已开启。单击或右键可查看状态、打开记录文件夹或退出。需要当前文件名时，可选「允许读取文件名…」，未授予辅助功能权限时该字段留空。
3. 锁屏或休眠期间暂停采集，解锁或唤醒后自动继续。录屏权限失效、磁盘可用空间不足 2 GiB 或采集异常时显示提示，并定期重试。退出后不会自行启动。

## 本机数据

小橘每 5 秒检查一次主屏，首张及明显变化的截图保存为 JPEG。有效采样点会写入 JSONL，包含时间、粗略活动分类、可读取的当前文档名、相对图片路径、是否新图和变化比例。类别由前台应用推断，多屏时前台文档与主屏画面可能不一致。

在访达中按 ⇧⌘G 输入 `~/Library/Application Support/XiaojuLocal/records`。图片与日志为本机明文，不自动清理。关闭应用后可以删除同一编号的日志和图片目录。**画面可能含密码、消息和私人材料，查看记录文件夹时仍会采集。处理敏感内容或展示他人信息前请退出。** 请只在本人拥有或获准记录的设备和场景使用。

## 构建与测试

在 Apple 芯片 Mac 上使用 Python 3.12。建议安装 Xcode Command Line Tools。未配置开发工具时，构建脚本可在 arm64 上用随附的打包适配器处理依赖路径，适配器仅在固定的 PyInstaller 版本上测试。

```sh
python3.12 -m venv .venv
source .venv/bin/activate
python -m pip install -r requirements.txt
zsh build.sh
PYTHONPATH=src python tests/check_recorder.py
```

产物是 `dist/小橘.app`。打包不会打开应用。测试需要桌面会话，使用临时文件夹和模拟采集，不读取真实屏幕。若有可用的 Apple 代码签名身份，设置 `SIGN_IDENTITY` 后运行构建，尽量在更新时沿用同一身份和应用标识。

## 更新后开关已开却没有 REC

临时签名的构建更新后，系统可能仍按旧版签名检查权限。先完全退出再打开。若仍有问题，退出小橘，双击仓库中的「修复小橘录屏授权.command」，确认后重新授权。它只重置本用户对 `local.xiaoju.recorder` 的屏幕录制权限，不删除记录，也不会自动授予权限。正常启动无需执行修复。

本分支维护 macOS 记录器。历史版本可从 Git 提交记录查看。许可证见 [LICENSE](LICENSE)。
