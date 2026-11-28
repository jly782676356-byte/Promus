# 参与贡献

> **English:** [CONTRIBUTING.md (English edition)](https://github.com/jly782676356-byte/Promus/blob/main/en/CONTRIBUTING.md)

欢迎 issue 和 PR。这是个业余项目，响应可能比较慢。

## 报问题时请带上

- Promus 版本；Windows 版本（10 / 11 和版本号）；屏幕缩放比例、几块显示器
- CPU 和显卡型号；是不是 ASUS 机器；笔记本还是台式机
- 当时是管理员权限还是受限模式（顶栏右边那行字）
- 截图请用 `Promus.exe --demo`（全是假数据）
- **不要直接贴 `logs\`、`Promus.ini`、`gpu-pref-backups\` 里的文件，也不要贴 `--selftest` 的结果文件**：里面有你电脑上的进程名和程序路径。确实需要日志时，先把进程名、路径、用户名替换掉

## 构建

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

- 只需要 Windows 自带的 .NET Framework 4 编译器 `csc.exe`（`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`）。不需要 Visual Studio，不需要 .NET SDK，没有第三方依赖；引用的程序集只有 `System`、`System.Core`、`System.Drawing`、`System.Windows.Forms`、`System.Management`。
- 编译选项：x64、警告当错误（`/warnaserror+`）。别引入新警告。
- 输出在 `dist\`：`Promus.exe`、`Promus-Setup-<版本>-zh.exe`（安装包，`Promus.exe` 和说明文件编译在里面）、`Promus-<版本>-portable-zh.zip`（免安装版，带 `portable.txt`）。
- 版本号只写在 `src\AppInfo.cs` 的 `AppInfo.Version`，`build.ps1` 从那里读。
- 发 Release：先 `build.ps1`，再 `powershell -ExecutionPolicy Bypass -File tools\make-release.ps1 -OutDir <文件夹>`，会复制安装包和 zip，生成 `SHA256SUMS-zh.txt` 和 `RELEASE_NOTES-zh.md`（正文取自 `CHANGELOG.md` 里这个版本那一节）。
- 自己 fork 来改的话：把 `src\AppInfo.cs` 里的 `RepoOwner` / `RepoName` 改成你的仓库，不然你构建出来的版本会去检查本项目的新版本、捐赠按钮也指向本项目。

## 代码约定

- **C# 5**（系统自带 `csc.exe` 的版本），所以不能用：`?.`、`$"…"` 字符串插值、表达式体成员（`=>` 写的方法 / 属性）、`nameof`、`out var`、`is` 模式匹配、自动属性初始化器（`{ get; set; } = …`）。
- 源文件用 **UTF-8 带 BOM + CRLF**（见 `.gitattributes`）；`.md` 用 LF。
- **中文界面文字和注释是翻译的源头。** 英文版（`en/`）由翻译脚本从中文树生成（脚本暂时不在仓库里），所以不要直接改 `en/` 里的源码，下次生成会被覆盖；想改英文文案请开 issue 或 PR，我会同步进翻译表。改中文界面文字时尽量少动已有的句子，并在 PR 里列出改了哪些。
- **会动系统的新功能**：默认关闭，或执行前先确认；遵守 `Protect`（`src\Core.cs`）的分级——系统关键进程一律拒绝，界面敏感进程、前台进程、游戏名单、保护名单不自动修剪；同步更新 `README.zh-CN.md` 的「它会对系统做什么」和 `PRIVACY.md`。
- **新的读取**：遵守「监看与刷新」的开关和“窗口和悬浮窗都不可见时不读”的原则（见 `src\Sampler.cs`），并写进 `PRIVACY.md` 的读取表。
- **演示模式**：新的读取或修改函数，开头加 `if (Demo.On) return Demo.…;`，让演示模式只用 `src\Demo.cs` 里的假模型，不碰真实系统。
- **联网**：现在只有 `src\Update.cs` 一处，而且默认关闭。新增任何联网都必须默认关闭，并写进 `PRIVACY.md`。

## 测试

**先读这几条。** Promus 会动系统，测试时：

- **一律隔离数据**：设环境变量 `PROMUS_HOME=<你自己的临时文件夹>`，或者用 `--demo`（它自动把数据放到 `%TEMP%\Promus-demo`；设了 `PROMUS_HOME` 时是它下面的 `Promus-demo`）。别让测试写你自己的 `%APPDATA%\Promus`。
- **一律带 `--no-elevate`（或 `--demo`）**：不带的话，程序一启动就请求管理员权限；而且以管理员身份重新启动时**不会带上**你给的测试参数。
- **不要加 `--trim`**，也不要以管理员身份跑 `--ops` / `--deep`：它们会对你系统上真实的后台进程和系统内存列表下手。
- **不要在自己的系统上点有副作用的界面路径**（清理、进程页的修剪 / 结束 / 改优先级、显卡页的切换、开机自启）。要看清理、进程和显卡页操作的效果，用 `--demo`：演示模式里它们只改假数据。开机自启的勾选框在测试时一律别碰。

```powershell
$env:PROMUS_HOME = "$env:TEMP\promus-test"
.\dist\Promus.exe --no-elevate --selftest "$env:TEMP\promus-test\selftest.txt"
.\dist\Promus.exe --no-elevate --guitest="$env:TEMP\promus-test\gui.txt"
.\dist\Promus.exe --demo --shots="$env:TEMP\promus-test\shots"
```

| 参数 | 作用 | 注意 |
|---|---|---|
| `--selftest <结果.txt>` | 逻辑自检，不弹窗，结果写进文件；退出码 0 = 全部通过 | 会读真实进程表，**结果文件里有你电脑上占内存最多的几个进程名**；会启动几个临时子进程做测试；显卡偏好的测试只写 `HKCU\Software\PromusSelfTest`，用完删除。不写文件名时写到数据文件夹的 `selftest.txt` |
| `--selftest … --ops` | 加单进程控制测试 | 改优先级、修剪、结束的对象是它自己启动的一个 `cmd.exe` 子进程；但还会执行一次「清空低优先级备用列表」——受限模式下自动跳过，管理员下是真实的系统操作 |
| `--selftest … --deep` | 再加清文件缓存、写回修改页 | 管理员下是真实的系统操作，**别在自己系统上用** |
| `--selftest … --trim` | 再加真实修剪后台进程 | **不要用** |
| `--selftest … --leak` | 泄漏判定的端到端测试 | 启动几个会泄漏内存 / 句柄、占满一个核心的 PowerShell 子进程，测完结束它们 |
| `--selftest … --nvml` | 加 NVML 读数测试 | 只读 |
| `--demo --selftest <结果.txt>` | 演示模式下的自检 | 跳过针对真实机器的检查，只检查假数据，以及“改动只落在假模型里” |
| `--guitest=<结果.txt>` | 进程内界面自检（热键、悬浮窗缩放 / 淡出 / 穿透、快照窗口、显卡页流程等） | 不写配置和日志；显卡页的测试只写 `HKCU\Software\PromusGuiTest`，用完删除；会注册全局热键（只拿没被占用的候选键） |
| `--shots=<文件夹>` | 依次截各页面（墨底 + 纸色）、悬浮窗、快照窗口，存成 PNG | 不写配置和日志。**不加 `--demo` 截到的是你电脑上的真实进程**；截图过程中会执行一次「清空低优先级备用列表」（为了截清理结果）：演示模式下只改假数据，受限模式下这一步会被跳过，管理员下是真实的系统操作 |
| `--perf=<文件>` | 测界面重绘耗时 | 不写配置和日志 |
| `--demo` | 演示模式：界面数据全是虚构的，清理、进程和显卡偏好操作只改假数据；不请求管理员权限（界面上显示成已提权）、不注册全局热键、不检查更新、不写显卡偏好撤销文件 | 截图时默认定格（每次截出来的数字一样）；`--demo-live` 不定格，`--demo-hold` 平时也定格 |
| `--demo-hw=full\|noasus\|nonvidia\|nogpu\|desktop` | 演示模式下假装不同硬件：完整（ASUS 笔记本 + NVIDIA）/ 不是 ASUS / 没有 NVML / 只有核显 / 台式机 | 用来检查“没有某种硬件时界面是什么样” |
| `--no-elevate` | 这次不请求管理员权限（受限模式） | |
| `--page=N` | 启动后打开第 N 页：0 总览、1 进程、2 清理与自动策略、3 规则与名单、4 显卡、5 性能、6 设置 | |
| `--focus=0` / `--focus=1` | 测试用：强制当作“非活动窗口” / “活动窗口”，验证降频逻辑 | |

改了界面请跑一遍 `--demo --shots=` 看各页有没有文字被截断、重叠；`--demo-hw=` 的几个档位各截一次，看缺硬件时的样子。改了判定逻辑（压力分级、提交量校准、泄漏判定、显卡偏好解析…）请跑 `--selftest`。

### 用本机假服务器测检查更新

检查更新的地址可以用环境变量换掉。**不要用 `--demo` 测这个**（演示模式完全不检查更新），用隔离的数据文件夹加受限模式：

1. 准备一个文件 `latest.json`：

   ```json
   {"tag_name": "v9.9.9", "html_url": "http://127.0.0.1:8765/release", "draft": false, "prerelease": false}
   ```

2. 在它所在的文件夹起一个本机服务器，例如 `python -I -m http.server 8765 --bind 127.0.0.1`。
3. 启动：

   ```powershell
   $env:PROMUS_HOME = "$env:TEMP\promus-upd"
   $env:PROMUS_UPDATE_URL = "http://127.0.0.1:8765/latest.json"
   .\dist\Promus.exe --no-elevate
   ```

4. 设置 → 常规与外观 → 「更新与支持」→「立即检查」：应该弹出“有新版本 9.9.9”，标题 PROMUS 旁出现小红点。

- `PROMUS_UPDATE_URL` 只接受 `http://127.0.0.1` / `http://localhost` 的地址（指向别处时忽略，照旧问 GitHub）。只有设了它，程序才会打开本机地址的页面；平时只打开本项目在 GitHub 上的页面（`https://github.com/jly782676356-byte/Promus` 下）。
- 想看 30 天提醒：把测试数据文件夹里 `update.txt` 的 `prompted=` 改成 `1`（很早以前的时间），启动后主窗口开着，一分钟内会弹出。
- `PROMUS_NO_UPDATE_CHECK=1`：完全关掉检查更新，也不弹提醒。

## 源码结构

`src\` 里（都是一个 WinForms 程序的部分，`MainForm` 是一个拆成多个文件的 partial 类）：

- `Program.cs`：入口、命令行参数、提权、单实例、开机计划任务。`AppInfo.cs`：名字、版本、仓库地址、数据文件夹。
- `Sampler.cs`、`Model.cs`、`CommitRisk.cs`：采样线程、内存快照、进程表、压力分级、提交量校准。
- `Cleaner.cs`、`Policy.cs`、`ProcCtl.cs`：清理操作、自动策略、规则引擎、跑飞提醒、文字诊断、单进程控制。
- `Gpu.cs`、`GpuPref.cs`、`Power.cs`、`Thermal.cs`、`IoStats.cs`：显存、NVML、显卡偏好、功耗与电池、温度 / 逐核心 / 风扇、磁盘与网络。
- `Update.cs`、`MainForm.Update.cs`：检查更新和「更新与支持」卡片。`Demo.cs`：演示模式的假数据。
- `MainForm*.cs`、`MiniForm.cs`、`Headline.cs`、`OverviewBlocks.cs`、`Snapshots.cs`、`UiKit*.cs`、`InkKit.cs`、`Theme.cs`：界面。
- `SelfTest*.cs`：`--selftest` 自检。

`installer\Installer.cs`：安装 / 卸载程序（只和 `src\AppInfo.cs` 一起编译）。`assets\`：图标、清单、捐赠二维码。
