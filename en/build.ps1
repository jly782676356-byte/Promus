# Builds Promus. No Visual Studio / .NET SDK needed: the .NET Framework 4 compiler csc.exe that ships with Windows is enough.
#   Usage: run in this folder   powershell -ExecutionPolicy Bypass -File build.ps1
#   Output (dist\):
#     Promus.exe                        the program
#     Promus-Setup-<version>-en.exe     single-file installer (Promus.exe is compiled into it)
#     Promus-<version>-portable-en.zip  portable edition (contains portable.txt: data is kept in the data\ folder next to the program)
param(
    [string]$Out = "dist"
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$edition = "en"      # UI language of this source tree: zh = Chinese, en = English (used in the installer / zip file names)
$readme = if ($edition -eq "zh") { "README.zh-CN.md" } else { "README.md" }

$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe" }
if (-not (Test-Path $csc)) { throw "csc.exe (the .NET Framework 4 compiler) not found" }

# The version number is written in one place only: AppInfo.Version in src\AppInfo.cs
$infoText = [IO.File]::ReadAllText((Join-Path $root "src\AppInfo.cs"), [Text.Encoding]::UTF8)
$version = [regex]::Match($infoText, 'Version = "([^"]+)"').Groups[1].Value
if (-not $version) { throw "could not read the version from src\AppInfo.cs" }

$dist = if ([IO.Path]::IsPathRooted($Out)) { $Out } else { Join-Path $root $Out }
New-Item -ItemType Directory -Force $dist | Out-Null
$common = @("/nologo", "/codepage:65001", "/optimize+", "/debug-", "/warn:3", "/warnaserror+", "/platform:x64",
    "/win32icon:$root\assets\app.ico", "/win32manifest:$root\assets\app.manifest")

# The program: every .cs file in src\
$src = Get-ChildItem (Join-Path $root "src") -Filter *.cs | ForEach-Object { $_.FullName }
& $csc ($common + @("/target:winexe", "/out:$dist\Promus.exe",
    "/r:System.dll", "/r:System.Core.dll", "/r:System.Drawing.dll", "/r:System.Windows.Forms.dll", "/r:System.Management.dll") + $src)
if ($LASTEXITCODE -ne 0) { throw "compiling Promus.exe failed" }

# Installer: Promus.exe and the documents are compiled into one exe as resources (the installer's own code is only installer\Installer.cs + src\AppInfo.cs)
$setupName = "Promus-Setup-$version-$edition.exe"
$res = @("/resource:$dist\Promus.exe,res/Promus.exe")
foreach ($doc in "LICENSE", "NOTICE", $readme, "PRIVACY.md") { if (Test-Path (Join-Path $root $doc)) { $res += "/resource:$(Join-Path $root $doc),res/$doc" } }
& $csc ($common + @("/target:winexe", "/out:$dist\$setupName", "/main:Promus.SetupProgram",
    "/r:System.dll", "/r:System.Drawing.dll", "/r:System.Windows.Forms.dll") + $res + @(
    (Join-Path $root "installer\Installer.cs"), (Join-Path $root "src\AppInfo.cs")))
if ($LASTEXITCODE -ne 0) { throw "compiling the installer failed" }

# Portable edition: unzip and run. portable.txt makes the program keep its settings and logs in the data folder next to it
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
Write-Host "Done: $dist (version $version, language $edition)"
