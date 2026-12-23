# 循环录屏

适用于 Windows 10 / 11 x64 的桌面循环录制工具，支持自动覆盖、时间轴回放和录制时长预测。

从 [GitHub Releases](https://github.com/fyu0h/LoopRecorder/releases/latest) 下载 `LoopRecorder-win-x64.zip`。完整解压后，双击 `循环录屏.exe`，并保留同目录的 `ffmpeg.exe`。便携包已包含运行环境。

## 功能

- 选择一台显示器，设置分辨率、帧率、鼠标指针和系统声音。默认 30 FPS、原始尺寸、关闭声音。
- 按 1 至 60 分钟的可选时长自动分段，输出 H.264 MP4。默认每 5 分钟保存一段。
- 录像目录默认上限 20 GB，预留 2 GB 磁盘空间。录制中自动清理本程序最早的已完成片段，重要文件请另行备份。
- 回放窗口按日期列出已完成的录像。拖动时间轴定位，滚轮缩放，空格切换播放，左右方向键跳转 10 秒。
- 开始前按目标码率估算每小时占用，满 15 秒后按本次累计写入字节数除以视频时长校准。估算时已计入自动清理的字节。可保留容量取录像上限和「已用录像空间 + 磁盘可用空间 − 预留空间」的较小值。

更多说明见 [使用说明](使用说明.txt)。回放需要系统的 H.264 播放支持。正在写入的普通 MP4 在正常停止或完成分段后才可用，断电可能导致最后一段损坏。

## 从源码运行

在 Windows 安装 .NET 8 SDK、Gyan FFmpeg 8.1 完整版。将 FFmpeg 的 bin 目录放进 PATH。使用 PowerShell 执行以下命令。

```powershell
dotnet run --project src/LoopRecorder.csproj -c Release
.\build.ps1 -Zip
```

构建脚本将自包含的 win-x64 程序、FFmpeg、使用说明和依赖许可写入 dist。全局快捷键以录制按钮下方显示的组合为准。

## 验证

各测试使用独立临时目录和合成数据。回放测试在交互式 Windows 桌面内运行，需要系统媒体组件。音视频测试使用 PATH 中的 ffmpeg 和 ffprobe。

```powershell
dotnet run --project tests/StorageTests -c Release -- --media
dotnet run --project tests/Integration -c Release -- --long
dotnet run --project tests/AudioTests -c Release
dotnet run --project tests/PlaybackTests -c Release
```
