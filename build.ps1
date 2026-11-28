# 编译 Promus。不需要装 Visual Studio / .NET SDK:Windows 自带的 .NET Framework 4 编译器 csc.exe 就够了。
#   用法:在本文件夹里运行  powershell -ExecutionPolicy Bypass -File build.ps1
#   输出(dist\):
#     Promus.exe                        主程序
#     Promus-Setup-<版本>-zh.exe        单文件安装包(Promus.exe 编译在里面)
#     Promus-<版本>-portable-zh.zip     免安装版(解压即用,里面带 portable.txt:数据放在程序旁边的 data\)
param(
    [string]$Out = "dist"
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$edition = "zh"      # 这一份源码的界面语言:zh = 中文,en = 英文(用于安装包 / 压缩包的文件名)
$readme = if ($edition -eq "zh") { "README.zh-CN.md" } else { "README.md" }

$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe" }
if (-not (Test-Path $csc)) { throw "找不到 csc.exe(.NET Framework 4 编译器)" }

# 版本号只在一个地方写:src\AppInfo.cs 的 AppInfo.Version
$infoText = [IO.File]::ReadAllText((Join-Path $root "src\AppInfo.cs"), [Text.Encoding]::UTF8)
$version = [regex]::Match($infoText, 'Version = "([^"]+)"').Groups[1].Value
if (-not $version) { throw "没能从 src\AppInfo.cs 里读到版本号" }

$dist = if ([IO.Path]::IsPathRooted($Out)) { $Out } else { Join-Path $root $Out }
New-Item -ItemType Directory -Force $dist | Out-Null
$common = @("/nologo", "/codepage:65001", "/optimize+", "/debug-", "/warn:3", "/warnaserror+", "/platform:x64",
    "/win32icon:$root\assets\app.ico", "/win32manifest:$root\assets\app.manifest")

# 主程序:src\ 里的全部 .cs
$src = Get-ChildItem (Join-Path $root "src") -Filter *.cs | ForEach-Object { $_.FullName }
& $csc ($common + @("/target:winexe", "/out:$dist\Promus.exe",
    "/r:System.dll", "/r:System.Core.dll", "/r:System.Drawing.dll", "/r:System.Windows.Forms.dll", "/r:System.Management.dll") + $src)
if ($LASTEXITCODE -ne 0) { throw "Promus.exe 编译失败" }

# 安装包:把 Promus.exe 和说明文件作为资源编译进一个 exe(安装程序自己的代码只有 installer\Installer.cs + src\AppInfo.cs)
$setupName = "Promus-Setup-$version-$edition.exe"
$res = @("/resource:$dist\Promus.exe,res/Promus.exe")
foreach ($doc in "LICENSE", "NOTICE", $readme, "PRIVACY.md") { if (Test-Path (Join-Path $root $doc)) { $res += "/resource:$(Join-Path $root $doc),res/$doc" } }
& $csc ($common + @("/target:winexe", "/out:$dist\$setupName", "/main:Promus.SetupProgram",
    "/r:System.dll", "/r:System.Drawing.dll", "/r:System.Windows.Forms.dll") + $res + @(
    (Join-Path $root "installer\Installer.cs"), (Join-Path $root "src\AppInfo.cs")))
if ($LASTEXITCODE -ne 0) { throw "安装包编译失败" }

# 免安装版:解压即用。portable.txt 让程序把配置和日志放在自己旁边的 data 文件夹
$stage = Join-Path $dist "_portable"
Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
$dir = Join-Path $stage "Promus"
New-Item -ItemType Directory -Force $dir | Out-Null
Copy-Item "$dist\Promus.exe" $dir
foreach ($doc in "LICENSE", "NOTICE", $readme, "PRIVACY.md") { if (Test-Path (Join-Path $root $doc)) { Copy-Item (Join-Path $root $doc) $dir } }
[IO.File]::WriteAllText((Join-Path $dir "portable.txt"), "", (New-Object Text.UTF8Encoding($false)))
$zip = Join-Path $dist "Promus-$version-portable-$edition.zip"
Remove-Item $zip -Force -ErrorAction SilentlyContinue
Compress-Archive -Path $dir -DestinationPath $zip
Remove-Item $stage -Recurse -Force

Get-ChildItem $dist -File | Select-Object Name, Length | Format-Table -AutoSize
Write-Host "完成:$dist(版本 $version,语言 $edition)"
