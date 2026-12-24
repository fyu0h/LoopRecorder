<p align="center">
  <img src="docs/images/looprecorder.svg" width="80" height="80" alt="LoopRecorder 图标">
</p>
<h1 align="center">LoopRecorder · 循环录屏</h1>
<p align="center">给录屏设一个空间上限，沿时间轴找回最近几小时的屏幕操作。</p>
<p align="center">
  <img src="docs/images/platform.svg" height="24" alt="Windows 10 / 11 x64 · .NET 8 · WPF">
  <a href="#star-历史"><img src="docs/images/stars.svg" height="24" alt="GitHub Star 数量及趋势"></a>
</p>
<p align="center">
  <strong><a href="https://github.com/fyu0h/LoopRecorder/releases/latest/download/LoopRecorder-win-x64.zip">下载 Windows x64 便携版</a></strong>
  &nbsp; · &nbsp; <a href="https://github.com/fyu0h/LoopRecorder/releases">版本记录</a>
  &nbsp; · &nbsp; <a href="使用说明.txt">使用说明</a>
  &nbsp; · &nbsp; <a href="https://github.com/fyu0h/LoopRecorder/issues">问题反馈</a>
</p>

<p align="center">
  <img src="docs/images/recorder.png" width="680" alt="录制主界面，显示每小时占用、预计可保留时长和下一次覆盖时间">
</p>

## 快速开始

1. **解压运行。** 从 [Releases](https://github.com/fyu0h/LoopRecorder/releases/latest) 下载 `LoopRecorder-win-x64.zip`，完整解压，双击 `循环录屏.exe`。便携版包含运行环境，请保留同目录的 `ffmpeg.exe`。
2. **选择录制范围。** 每次录制一台显示器的完整画面。默认使用主屏原始分辨率、30 FPS，显示鼠标指针。需要录下电脑播放的声音时，打开「录制系统声音」。
3. **点击「开始录制」。** 最小化后，程序会在系统托盘继续录制。点击「停止录制」保存最后一段，默认文件夹为用户的 `视频\循环录屏`。

默认每 **5 分钟**保存一个 H.264 MP4。程序优先尝试 NVIDIA NVENC 硬件编码，启动失败时会尝试 CPU 编码。开启系统声音后，音频来自默认播放设备，使用 AAC 编码，不含麦克风输入。

> [!IMPORTANT]
> 录像总量超过 **20 GB**，或磁盘剩余空间低于 **2 GB** 时，程序会从最早的已完成片段开始清理。两项限制都可以调整。需要长期保留的录像，请先复制到其他目录。

## 时间轴回放

**按时间精确定位。** 打开「时间轴回放」并选择日期，点击左下角的时间，输入 `9:46:32` 或 `09:46:32`，按 <kbd>Enter</kbd> 就能跳到当天的这一秒。原来在播放的会继续播放，暂停的会停在目标画面。该秒没有录像时，程序会提示并保留原位置。按 <kbd>Esc</kbd> 取消输入。

**悬停看画面。** 把鼠标移到蓝色时间轴上，就能看到该时刻的缩略图和时间。预览始终静音，当前录像照常播放。移到灰色空档时，预览会提示「此时没有录像」。

**按住左键拖动。** 从时间轴任意位置开始拖动，主画面、红色指针和左下角的时间会一起更新。可以跨片段来回拖动，松手后恢复原来的播放或暂停状态。落在灰色空档时会跳到下一段开头。

<p align="center">
  <img src="docs/images/playback.png" width="840" alt="回放窗口，时间轴上方显示鼠标悬停时刻的预览图，右侧按时间列出录像片段">
  <br>
  <sub>界面截图使用演示数据。回放支持跨片段续播，以及 0.5×、1×、1.5×、2× 播放。</sub>
</p>

| 操作 | 快捷键或鼠标 |
| --- | --- |
| 开始或停止录制 | 优先使用 <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>R</kbd>，实际组合显示在录制按钮下方 |
| 按时分秒定位 | 点击左下角时间，<kbd>Enter</kbd> 确认，<kbd>Esc</kbd> 取消 |
| 预览或拖动回放 | 悬停看缩略图，按住左键拖动看主画面，松手定位 |
| 播放或暂停 | <kbd>空格</kbd> 或点击画面 |
| 后退或前进 10 秒 | <kbd>←</kbd> / <kbd>→</kbd> |
| 缩放或还原时间轴 | 在时间轴上滚动滚轮，点击「显示全部」还原 |
| 关闭回放窗口 | 退出时间输入后按 <kbd>Esc</kbd> |

## 20 GB 能回看多久？

下表按 **30 FPS、关闭系统声音、磁盘可用空间充足** 估算。录制满 15 秒并写入数据后，程序会用本次的平均写入速度更新预测。长时间静止的桌面通常更省空间，游戏或视频画面的实际用量会随内容变化。

| 输出分辨率 | 每小时预计占用 | 20 GB 预计可保留 |
| --- | ---: | ---: |
| 1280 × 720 | 0.97 GB | 20 小时 43 分钟 |
| 1920 × 1080 | 2.17 GB | 9 小时 12 分钟 |
| 2560 × 1600 | 4.29 GB | 4 小时 40 分钟 |

**预计可保留时长**表示循环录制时大约能回看多久。**预计下次覆盖**还会考虑已有录像占用的空间。

以主界面截图为例，开启系统声音后，1080p 录像每小时约占 2.24 GB。20 GB 大约能保留 **8 小时 56 分钟**。其中已有 8.4 GB 录像，所以再录约 **5 小时 11 分钟**就会开始清理旧片段，录制会继续。

## 常见问题

<details>
<summary>正在录制，为什么时间轴里没有刚才的画面？</summary>

时间轴只显示已写完的 MP4。等当前片段结束，或点击「停止录制」，就能回放最后一段。需要更快回看时，可以在开始前把每段时长调为 1 分钟。异常断电可能损坏正在写入的片段。

</details>

<details>
<summary>清理旧录像会影响同一文件夹里的其他视频吗？</summary>

程序只管理当前目录内符合专属标识和命名规则的录像，按最后修改时间从早到晚清理。正在写入的片段会保留，删除失败的文件会跳过。空间仍然不足时，录制会停止并提示。请保留隐藏文件 `.looprecorder.id` 和原始录像文件名。

</details>

<details>
<summary>更改保存目录后，怎么找到之前的录像？</summary>

更改目录不会迁移文件。点击「更改目录」选回原文件夹，就能在时间轴查看之前的片段。时间轴使用文件的本地创建时间，复制文件可能改变显示的时间。

</details>

<details>
<summary>怎样避免把录屏窗口本身录进去？</summary>

录制范围包含所选屏幕上可见的所有窗口。开始后将主窗口最小化到托盘，或将它和回放窗口移到另一台显示器。默认快捷键被占用时，程序会依次尝试 `Ctrl + Shift + F9` 和 `Ctrl + Alt + F10`。

</details>

## 从源码构建

使用 Windows、.NET 8 SDK 和 Gyan FFmpeg 8.1 完整版。保留 FFmpeg 解压后的目录结构，将其 `bin` 目录加入 `PATH`。在项目根目录打开 PowerShell。

```powershell
# 直接运行
dotnet run --project src/LoopRecorder.csproj -c Release

# 构建自包含的 Windows x64 便携包
.\build.ps1 -Zip
```

构建产物为 `dist\循环录屏-win-x64.zip`，包含程序、FFmpeg、使用说明和第三方许可文件。

<details>
<summary>运行存储、录制、音频和回放测试</summary>

测试使用合成数据和独立临时目录。请确保 `ffmpeg`、`ffprobe` 可用，并在支持 H.264 播放的交互式 Windows 桌面运行回放测试。

```powershell
dotnet run --project tests/StorageTests -c Release -- --media
dotnet run --project tests/Integration -c Release -- --long
dotnet run --project tests/AudioTests -c Release
dotnet run --project tests/PlaybackTests -c Release
```

</details>

## Star 历史

[![LoopRecorder 的 GitHub Star 数量变化](docs/images/star-history.svg)](https://github.com/fyu0h/LoopRecorder/stargazers)

[GitHub Actions](https://github.com/fyu0h/LoopRecorder/actions/workflows/star-history.yml) 在新增 Star 时更新图表，每天核对一次总数。[历史数据](docs/star-history.csv) 只记录数量发生变化时的采样时间和总数。
