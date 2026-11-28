# 隐私：Promus 读什么、写什么、联不联网

> **English:** [en/PRIVACY.md](https://github.com/jly782676356-byte/Promus/blob/main/en/PRIVACY.md)

适用版本：0.1.0。源码都在仓库里，下面每一条都能在代码里对上（文件路径见括号）。

一句话：**没有遥测，Promus 自己不做崩溃上报，不上传任何东西。**（Windows 错误报告可能按系统设置收集崩溃信息，那是 Windows 的功能。） 联网只有一处：检查更新，默认关闭。读到的进程名和程序路径只用在界面上，以及写进本机的日志、配置和撤销文件。

## 联网

| 什么时候 | 联网吗 |
|---|---|
| 平时（默认设置） | **不联网。** |
| 每 30 天一次的“要不要检查一下有没有新版本?”小窗口 | **不联网。** 这是本机弹的窗口；只在没开自动检查、没选过「不再提醒」、主窗口开着时出现。（`src/Update.cs` 的 `UpdatePromptForm`、`src/MainForm.Update.cs`） |
| **检查更新**：你在小窗口里选了「检查一次」或「以后自动检查」、在设置里点了「立即检查」，或打开了自动检查 | 向 `https://api.github.com/repos/jly782676356-byte/Promus/releases/latest` 发**一个 GET 请求**。请求头只有 `User-Agent: Promus/<版本号>` 和 `Accept: application/vnd.github+json`，**不带 cookie、不带令牌、不带你的任何数据**（GitHub 能看到你的 IP，和访问任何网站一样）。超时 10 秒。只取返回里的 `tag_name`、`html_url`、`draft`、`prerelease`；`html_url` 只有是本项目在 GitHub 上的页面（`https://github.com/jly782676356-byte/Promus` 下）才会采用；草稿和预发布版不提醒；仓库还没有 Release（404）当作已是最新。**不会自动下载、不会自动安装。**（`src/Update.cs` 的 `UpdateChecker.CheckBlocking`） |
| 自动检查打开后 | 启动约 20 秒后查一次（距上次检查不到 24 小时就不查），之后程序开着时每分钟看一眼、离上次满 24 小时才再查。（`src/MainForm.Update.cs`、`src/Update.cs` 的 `AutoDue`） |
| 演示模式（`--demo`），或设了环境变量 `PROMUS_NO_UPDATE_CHECK=1` | 完全不检查，也不弹 30 天提醒。（`src/Update.cs` 的 `UpdateChecker.Enabled`） |
| 你点「前往更新页面」「查看所有版本」「项目主页」「捐赠支持…」，或有新版本时在弹窗里选「是」 | 用你的默认浏览器打开本项目在 GitHub 上的页面（`https://github.com/jly782676356-byte/Promus` 下）；Promus 自己不发请求。以管理员身份运行时交给资源管理器去打开，浏览器不会继承管理员权限。（`src/Update.cs` 的 `OpenPage`、`SafeUrl`） |

NVML（`nvml.dll`）是在本机加载的 NVIDIA 驱动组件，Promus 只调用它的读数函数，不经过网络。

## 读本机的什么（只读）

| 读什么 | 怎么读 | 什么时候 |
|---|---|---|
| 物理内存总量 / 可用、提交量 / 上限、系统缓存、内核分页池 / 非分页池、句柄 / 进程 / 线程总数 | `GlobalMemoryStatusEx`、`GetPerformanceInfo`（`src/Sampler.cs`） | 每个采样周期（默认 1 秒；窗口和悬浮窗都不可见时默认 3 秒） |
| 内存构成和换页：空闲、修改页、三档备用列表、换入 / 换出 / 缺页速率、页面文件使用率 | 性能计数器 `Memory`、`Paging File`（`src/Sampler.cs`） | 同上 |
| **进程表**：每个进程的**进程名**、PID、父 PID、会话号、创建时间、工作集 / 私有 / 提交、CPU 时间、句柄数、线程数、缺页数 | 一次 `NtQuerySystemInformation(SystemProcessInformation)`（`src/Model.cs`）。为了判断泄漏，每个进程最近约 10 分钟的提交量和句柄数样本留在内存里 | 按「进程表」间隔（默认 5 秒，打开进程页时 2 秒） |
| **程序完整路径** | `QueryFullProcessImageName`（`src/ProcCtl.cs`）。没提权时读不到的系统进程，用 `System32` 里的同名文件兜底（`src/GpuPref.cs`） | 进程页选中一个进程时；显卡页刷新时（每个进程一次，有缓存） |
| 选中进程的内存优先级、CPU 优先级、效率模式、I/O 优先级、CPU 范围、工作集上限 | `GetProcessInformation`、`GetPriorityClass`、`NtQueryInformationProcess`、`GetProcessAffinityMask`、`GetProcessWorkingSetSizeEx`（`src/ProcCtl.cs`） | 进程页选中一个进程时 |
| 前台窗口：所属进程 PID、窗口类名、窗口位置、所在屏幕的范围（判断是不是全屏 / 游戏）。**不读窗口标题** | `GetForegroundWindow`、`GetWindowThreadProcessId`、`GetClassName`、`GetWindowRect`、`GetMonitorInfo`、`GetWindowLong`（`src/Native.cs` 的 `FgProbe`） | 每个采样周期；清理前再查一次 |
| 页面文件配置、页面文件所在盘的剩余空间 | 注册表 `HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management` 的 `PagingFiles`；`DriveInfo`（`src/CommitRisk.cs`） | 配置每 10 分钟，剩余空间每 30 秒 |
| 显存总量、已用、每个应用的显存 | 注册表 `HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-…}` 下各显卡的 `HardwareInformation.qwMemorySize`；性能计数器 `GPU Adapter Memory`、`GPU Process Memory`（`src/Gpu.cs`、`src/GpuPref.cs`） | 窗口或悬浮窗可见时；每个应用的显存只在总览 / 进程页 / 显卡页 / 悬浮窗显存行可见时 |
| GPU 功耗、温度、频率、占用、显存频率、降速原因、风扇、P 状态、显卡名 | NVML：加载 `System32\nvml.dll`，没有时试 `C:\Program Files\NVIDIA Corporation\NVSMI\nvml.dll`（`src/Gpu.cs` 的 `Nvml`） | 「GPU 功耗与温度(NVML)」开着（默认开）且窗口或悬浮窗可见时 |
| CPU 封装 / 各核心功耗 | 性能计数器 `Energy Meter`（`src/Power.cs`） | 「CPU 功耗与电池」开着且窗口或悬浮窗可见时 |
| 电池：有没有电池、是否接电源、充放电状态、电量、功率 | `CallNtPowerInformation(SystemBatteryState)`（`src/Power.cs`） | 同上 |
| CPU 温度、占用、频率、逐核心数据、核心拓扑 | 性能计数器 `Thermal Zone Information`、`Processor Information`；`GetLogicalProcessorInformation`（`src/Thermal.cs`） | 「CPU 温度 · 占用 · 频率」开着且窗口或悬浮窗可见时 |
| CPU 型号、基础频率 | 注册表 `HKLM\HARDWARE\DESCRIPTION\System\CentralProcessor\0`（`src/MainForm.PerfPage.cs`） | 启动时一次 |
| 整机 / 主板厂商名（判断是不是 ASUS 机器） | 注册表 `HKLM\HARDWARE\DESCRIPTION\System\BIOS` 的 `SystemManufacturer`、`BaseBoardManufacturer`（`src/Thermal.cs` 的 `AsusFans.IsAsusBoard`） | 「风扇转速(ASUS 主板接口)」开着时，第一次读风扇前一次 |
| 风扇转速 | WMI `root\wmi` 的 `AsusAtkWmi_WMNB`，只调用状态查询方法 `DSTS`，**从不调用设置方法**（`src/Thermal.cs` 的 `AsusFans`、`AsusWmi`）。厂商名不是 ASUS 的机器上不碰这个接口 | 只在 ASUS 机器上、**以管理员运行**、「风扇转速(ASUS 主板接口)」开着、窗口或悬浮窗可见时 |
| 磁盘读写速率、磁盘繁忙度；网络收发速率和**网卡名** | 性能计数器 `PhysicalDisk`（`_Total`）、`Network Interface`（`src/IoStats.cs`） | 只在总览的 I/O 卡片或悬浮窗要显示磁盘 / 网络时 |
| 开机时长 | `GetTickCount64`（`src/IoStats.cs`） | 窗口或悬浮窗可见时 |
| 每个应用的显卡偏好 | 注册表 `HKCU\Software\Microsoft\DirectX\UserGpuPreferences`（`src/GpuPref.cs`） | 显卡页刷新时 |
| Promus 自己的配置和更新记录 | `Promus.ini`、`update.txt`（`src/Core.cs`、`src/Update.cs`） | 启动时 |

“快照对比…”拍下的两份进程表只在内存里，关掉窗口就没了（`src/Snapshots.cs`）。

## 写哪些文件

全部在 `%APPDATA%\Promus\`（免安装版：`Promus.exe` 旁的 `data\`；设了环境变量 `PROMUS_HOME` 就在它指的文件夹）（`src/AppInfo.cs` 的 `AppPaths`）：

| 文件 | 内容 |
|---|---|
| `Promus.ini` | 全部设置；你的**规则（进程名 + 各项设置）、保护名单、游戏名单、保留独显名单（都是进程名）**；悬浮窗位置和大小；总览卡片的顺序、大小、隐藏哪些。改设置时写（`src/Core.cs` 的 `Config.Save`） |
| `logs\Promus.log` | 运行日志：启动信息（版本、是否管理员、逻辑核心数）、清理结果、热键注册结果、出错信息，以及**带进程名和 PID 的记录**——规则套用和规则修剪、你在进程页做的操作、后台进程持续满核提醒、提交量告警里点名的进程。超过 2 MB 改名为 `Promus.log.old`，只留这两份（`src/Core.cs` 的 `Log`） |
| `gpu-pref-backups\*.reg` | 每次改显卡偏好之前的撤销文件：注册表键名、**被改动程序的完整路径**和改动前的值。只留最近 60 份（`src/GpuPref.cs` 的 `WriteUndoFile`） |
| `update.txt` | 是否自动检查、是否不再提醒、上次提醒时间、最近知道的最新版本号和页面地址、已经提醒过哪个版本、上次检查时间（`src/Update.cs` 的 `UpdateState.Save`） |
| `selftest.txt` | 只有运行 `--selftest` 且没指定输出文件时才写（`src/SelfTest.cs`） |

**这些文件里有你电脑上的进程名和程序路径，只存在本机。报问题时不要直接贴 `logs\`、`Promus.ini` 和撤销文件。** 想清除：删掉整个 `%APPDATA%\Promus`（卸载时可以选择一起删）。

截图、性能测试、界面自检（`--shots=`、`--perf=`、`--guitest=`）不写配置、不写日志（`src/Program.cs`）。演示模式不写 `update.txt` 和撤销文件，配置和日志写在临时文件夹 `%TEMP%\Promus-demo`（设了 `PROMUS_HOME` 时是它下面的 `Promus-demo`，不会碰你真实的数据）（`src/Program.cs`、`src/Update.cs`、`src/Demo.cs`）。

## 改动系统的哪些地方

都只在你操作时发生（自动策略默认关；规则默认一条都没有）。每一项做什么、怎么撤销，见 [README.zh-CN.md](README.zh-CN.md) 的「它会对系统做什么」。

| 改什么 | 什么时候 | 源码 |
|---|---|---|
| 系统内存列表：清空备用列表、写回修改页列表、清空所有进程工作集（`NtSetSystemInformation`）；收缩系统文件缓存（`SetSystemFileCacheSize`） | 你点清理；或自动策略 | `src/Cleaner.cs` |
| 别的进程：修剪工作集、设工作集上限、内存 / CPU / I/O 优先级、效率模式、CPU 范围、结束进程 | 你在进程页操作；你保存的规则；清理里的修剪 | `src/ProcCtl.cs`、`src/Policy.cs` |
| 注册表 `HKCU\Software\Microsoft\DirectX\UserGpuPreferences`：值名是程序完整路径，值里**只改 `GpuPreference` 这一项**，同一条里的其他项原样保留；全局设置 `DirectXUserGlobalSettings` 从不碰 | 你在显卡页操作 | `src/GpuPref.cs` |
| 计划任务 `Promus-Autostart`：当前用户登录时运行 `Promus.exe --tray`。Promus 所在的文件夹普通权限就能改写时（默认安装位置、免安装版）只以普通权限运行（加 `--no-elevate`）；在受保护的位置（如 `C:\Program Files`）才以最高权限运行。建任务时在 `C:\Windows\Temp` 写一个临时 XML，用完马上删 | 你勾选开机自启（需要管理员权限）；取消勾选即删除 | `src/Program.cs` 的 `Startup` |
| 本进程的权限：以管理员运行时启用 `SeDebugPrivilege`、`SeProfileSingleProcessPrivilege`、`SeIncreaseQuotaPrivilege` | 启动时 | `src/Native.cs` 的 `Sys.Init` |

自检会临时写测试专用的注册表键 `HKCU\Software\PromusSelfTest`（`--selftest`）和 `HKCU\Software\PromusGuiTest`（`--guitest=`），用完删除，不碰真实的显卡偏好（`src/SelfTestGpu.cs`、`src/MainForm.cs`）。

## 安装包写什么

安装不需要管理员权限，只写当前用户的位置（`installer/Installer.cs`）：

- 安装目录（默认 `%LOCALAPPDATA%\Programs\Promus`）：`Promus.exe`、`LICENSE`、`NOTICE`、`README.zh-CN.md`、`PRIVACY.md`，以及安装程序自己的一份副本 `Promus-Setup.exe`（卸载用）。
- 开始菜单快捷方式（默认勾选）、桌面快捷方式（默认不勾）。
- 注册表 `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\Promus`：名称、版本、发布者、安装位置、图标、项目主页网址、卸载命令。让 Promus 出现在「设置 → 应用」里。
- 卸载时删除上面这些；问你要不要删 `%APPDATA%\Promus`；尝试删除计划任务 `Promus-Autostart`（普通权限可能删不掉，会提示你怎么手动删）。显卡偏好是 Windows 的设置，不会被卸载撤销。

## 启动别的程序

- `Promus.exe` 自己（以管理员身份重新启动，会弹 UAC）：启动时，或你点「● 受限模式 · 点击提权」时（`src/Program.cs` 的 `Relaunch`）。
- `schtasks.exe`：开 / 关开机自启（`src/Program.cs`）；卸载时查询和删除计划任务（`installer/Installer.cs`）。
- `explorer.exe`：「打开数据文件夹」、显卡页右键「打开所在文件夹」。
- `notepad.exe`：「打开日志文件」。
- 默认浏览器：上面「联网」表里最后一行。
- 卸载时用 `cmd.exe` 延迟几秒删掉安装目录（安装程序自己在里面，删不了自己）。

## 其他

- 剪贴板：只有显卡页右键「复制路径」会写剪贴板。
- 系统通知（托盘气泡）：自动清理完成（可用内存前后对比）、提交量告警（点名提交最多的进程）、后台进程持续满核（进程名和 PID）、有新版本、关闭窗口后“仍在后台运行”的提示。都是本机通知。
- 单实例：用一个以数据文件夹路径的哈希命名的互斥体和事件，防止同一份数据被两个 Promus 同时用（`src/Program.cs`）。
