param([string]$OutName = 'AILink')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$tools = Join-Path $root '06-构建\.tools'
$csc = Join-Path $tools 'roslyn\tasks\net472\csc.exe'
$outDir = Join-Path $root ("03-程序\" + $OutName)
New-Item -ItemType Directory -Force $outDir, (Join-Path $outDir 'core') | Out-Null

# --- Guard ---
$guard = Get-ChildItem (Join-Path $root '01-源码\src\AILink.Guard') -Filter *.cs | ForEach-Object { $_.FullName }
& $csc /nologo /target:exe /platform:x64 /optimize+ /langversion:latest "/out:$outDir\AILink.Guard.exe" /r:System.dll /r:System.Core.dll $guard
if ($LASTEXITCODE -ne 0) { throw "AILink.Guard compile failed" }
Write-Host "Guard compiled"

# --- Main ---
$main = Get-ChildItem (Join-Path $root '01-源码\src\AILink') -Recurse -Filter *.cs | ForEach-Object { $_.FullName }
$zxing = Join-Path $tools 'zxing\lib\net48\zxing.dll'
& $csc /nologo /target:winexe /platform:x64 /optimize+ /langversion:latest "/win32manifest:$root\01-源码\src\AILink\app.manifest" "/out:$outDir\AILink.exe" /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll /r:System.Security.dll "/r:$zxing" $main
if ($LASTEXITCODE -ne 0) { throw "AILink compile failed" }
Write-Host "Main compiled"
Copy-Item $zxing "$outDir\zxing.dll" -Force

# --- mihomo core ---
Copy-Item "$tools\mihomo-v2\mihomo-windows-amd64-v2.exe" "$outDir\core\mihomo.exe" -Force

# --- MinGit ---
if (-not (Test-Path "$tools\mingit\cmd\git.exe")) {
    if (Test-Path "$tools\mingit.zip") { Expand-Archive "$tools\mingit.zip" -DestinationPath "$tools\mingit" -Force }
}
if (Test-Path "$tools\mingit\cmd\git.exe") {
    if (-not (Test-Path "$outDir\git\cmd\git.exe")) {
        New-Item -ItemType Directory -Force "$outDir\git" | Out-Null
        robocopy "$tools\mingit" "$outDir\git" /E /NFL /NDL /NJH /NJS /NP | Out-Null
    }
    Write-Host "MinGit ready"
} else { Write-Host "WARN: MinGit not available yet" }

Write-Host "Build OK -> $outDir"
