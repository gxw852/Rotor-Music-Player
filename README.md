# 弦动 · 无刷电机音乐播放器

这块生日圆盘没有扬声器。中间那颗无刷电机，就是演奏旋律的乐器。

<p align="center">
  <a href="media/pcb.jpg"><img src="media/pcb.jpg" width="32%" alt="焊接前的蓝色圆形 PCB"></a>
  <a href="media/rotor.jpg"><img src="media/rotor.jpg" width="32%" alt="装入绿色外壳的无刷电机音乐播放器"></a>
  <a href="https://github.com/gxw852/Rotor-Music-Player/raw/refs/heads/main/media/demo.mp4"><img src="media/play.gif" width="32%" alt="点击打开带原声的演示视频"></a>
</p>

<p align="center">
  <strong><a href="https://github.com/gxw852/Rotor-Music-Player/raw/refs/heads/main/media/demo.mp4">▶ 听 27 秒实机原声</a></strong>　·　<a href="https://github.com/gxw852/Rotor-Music-Player/releases/download/v1.0.0/Rotor-Lite.zip">下载上位机轻量版</a>　·　<a href="https://github.com/gxw852/Rotor-Music-Player/releases/download/v1.0.0/Rotor-Windows-x64.zip">下载完整离线版</a>
</p>

## 在电脑上试一首曲子

![弦动上位机 · 播放器与设备控制](media/player.png)

使用 Windows 和 .NET Framework 4.8。解压后运行 `Rotor.exe`，点 **电脑试听** 就能听到内置曲。电脑预览用合成音，电机的实际音色请听上方视频。

| [下载版本](https://github.com/gxw852/Rotor-Music-Player/releases/tag/v1.0.0) | 适合的场景 |
| --- | --- |
| [轻量版 · 约 150 KB](https://github.com/gxw852/Rotor-Music-Player/releases/download/v1.0.0/Rotor-Lite.zip) | 导入 MIDI、写简谱、编辑音符、串口换曲 |
| [完整版 · Windows x64 · 约 396 MiB](https://github.com/gxw852/Rotor-Music-Player/releases/download/v1.0.0/Rotor-Windows-x64.zip) | 包含轻量版功能，还可离线分轨、MP3 转谱和音频格式转换。请保留同级的 `mp3` 文件夹 |

### 把一首合奏改成独奏

![乐谱编辑 · 左侧输入简谱，右侧在钢琴卷帘中编辑音符](media/editor.png)

一颗电机同一时间只能演奏一个音。导入 MIDI 时，程序优先保留旋律声部，避免伴奏在短暂停顿里插进来。导入 MP3 时，Demucs 分离乐器，MuScriptor 和 Basic Pitch 识别音符，程序按乐句选择主奏。识别结果不理想时，可以切换旋律试听，再在卷帘里手动调整。

以一首 77.625 秒的双轨钢琴 MIDI 为例，优化后时长不变，写入记录从 751 条减少到 508 条，小于 50 毫秒的碎音从 56 个减少到 0 个。设备最多保存一首、共 1272 条记录，写入后可脱离电脑循环播放。

## 圆盘里面有什么

<img src="case/work/front.png" width="54%" alt="圆盘外壳与电机装配模型">

- **控制板**　STM32F103C6T6、SS6343M、1S 供电，搭配 1503 4400KV 无刷电机。定时器控制 A、C 两相的 PWM，按音高改变激励频率，按音区调整脉宽。
- **外壳**　[打印与装配](case/打印与装配.md) · [底托、卡扣框和透明盖板图纸](case/parts) · [PCB 三维参考](case/work/current.step)
- **固件**　[增强版 Keil 工程](firmware/MDK-ARM/PlayerEnhanced.uvprojx) · [通信协议与 Flash 布局](shared/协议.md) · [操作与调试](docs/操作与调试.md)

> [!WARNING]
> 这是 board3 原型机。B 相异常尚未定位，当前固件仅使用 A、C 相。B 相线需与 U7 断开并单独绝缘。增强版上电会自动驱动电机。请先看[无驱动自检](docs/无驱动自检.md)和[短音测试](docs/短音测试.md)，不要直接接电机试烧。高音量、长时间运行的温升尚未验证。

## 从源码构建

[上位机](desktop) 使用 C# WinForms，轻量版可直接用 MSBuild 编译 `desktop/Rotor.csproj`。完整构建需要 Windows x64、.NET Framework 4.8、MinGW-w64 和 CMake，首次构建要联网获取依赖。固件使用 Keil Arm Compiler 6，路径可通过 `-ToolRoot` 指定。

```powershell
.\build-ui.ps1
.\build-demucs.ps1
.\build-muscriptor.ps1
.\build-fw.ps1 -Enhanced
.\tests\check.ps1
.\tests\image.ps1 -Target PlayerEnhanced
```

[自动化测试](tests)覆盖音高、脉宽限制、故障停机、写入中断、串口重试和乐谱编辑。寄存器模拟结果不能代表实机电流、响度或温升。

完整版随附第三方许可和来源说明。MuScriptor 模型采用 CC BY-NC 4.0，请仅处理有权使用的音频，使用前阅读包内 `mp3` 目录中的许可说明。
