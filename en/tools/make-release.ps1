# Collects the build output in dist\ into a folder that can be uploaded to a GitHub Release as is:
#   installer, portable zip, a SHA256SUMS file and release notes (the section for this version in CHANGELOG.md).
#   Usage: run build.ps1 first, then  powershell -ExecutionPolicy Bypass -File tools\make-release.ps1 -OutDir <folder>
param(
    [Parameter(Mandatory = $true)][string]$OutDir
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$dist = Join-Path $root "dist"
$infoText = [IO.File]::ReadAllText((Join-Path $root "src\AppInfo.cs"), [Text.Encoding]::UTF8)
$version = [regex]::Match($infoText, 'Version = "([^"]+)"').Groups[1].Value
$buildText = [IO.File]::ReadAllText((Join-Path $root "build.ps1"), [Text.Encoding]::UTF8)
$edition = [regex]::Match($buildText, '\$edition = "([a-z]+)"').Groups[1].Value

$assets = @("Promus-Setup-$version-$edition.exe", "Promus-$version-portable-$edition.zip")
New-Item -ItemType Directory -Force $OutDir | Out-Null
foreach ($a in $assets) {
    $p = Join-Path $dist $a
    if (-not (Test-Path $p)) { throw "$p not found: run build.ps1 first" }
    Copy-Item $p $OutDir -Force
}

# Checksums in sha256sum format ("<hash>  <file name>"); users can check them with certutil / sha256sum
$lines = foreach ($a in $assets) { "{0}  {1}" -f (Get-FileHash (Join-Path $OutDir $a) -Algorithm SHA256).Hash.ToLower(), $a }
[IO.File]::WriteAllText((Join-Path $OutDir "SHA256SUMS-$edition.txt"), (($lines -join "`n") + "`n"), (New-Object Text.UTF8Encoding($false)))

# Release notes: the "## <version>" section of CHANGELOG.md
$cl = [IO.File]::ReadAllText((Join-Path $root "CHANGELOG.md"), [Text.Encoding]::UTF8)
$m = [regex]::Match($cl, "(?ms)^## $([regex]::Escape($version))[^\r\n]*\r?\n(.*?)(?=^## |\z)")
$notes = if ($m.Success) { $m.Groups[1].Value.Trim() } else { "(CHANGELOG.md has no section for $version yet)" }
$sums = ($lines | ForEach-Object { "    $_" }) -join "`n"
$body = @"
# Promus $version

$notes

## Downloads

- ``$($assets[0])``: installer (installing needs no administrator rights)
- ``$($assets[1])``: portable edition (unzip and run)

The installer and the zip are **not code-signed**, so Windows SmartScreen may say "unknown publisher". You can check that the files were not modified with these checksums:

$sums

> Promus is an independent personal open-source project, not affiliated with Microsoft, NVIDIA, ASUS or any other company.
"@
[IO.File]::WriteAllText((Join-Path $OutDir "RELEASE_NOTES-$edition.md"), $body.Replace("`r`n", "`n"), (New-Object Text.UTF8Encoding($false)))
Get-ChildItem $OutDir | Select-Object Name, Length | Format-Table -AutoSize
