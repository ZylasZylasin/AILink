$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$tools = Join-Path $root '06-构建\.tools'
$csc = Join-Path $tools 'roslyn\tasks\net472\csc.exe'
$zxing = Join-Path $tools 'zxing\lib\net48\zxing.dll'
$bin = Join-Path $root '05-测试\bin'
New-Item -ItemType Directory -Force $bin | Out-Null

$core = Get-ChildItem (Join-Path $root '01-源码\src\AILink') -Filter *.cs | Where-Object { $_.Name -ne 'Program.cs' } | ForEach-Object { $_.FullName }
$test = Join-Path $root '05-测试\TestMain.cs'
& $csc /nologo /target:exe /platform:x64 /langversion:latest "/out:$bin\AILink.Tests.exe" /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll /r:System.Security.dll "/r:$zxing" $core $test
if ($LASTEXITCODE -ne 0) { throw "test compile failed" }
Write-Host "Tests compiled"
Copy-Item (Join-Path $root '03-程序\AILink\AILink.Guard.exe') (Join-Path $bin 'AILink.Guard.exe') -Force
Copy-Item (Join-Path $root '03-程序\AILink\AILink.exe') (Join-Path $bin 'AILink.exe') -Force
Copy-Item (Join-Path $root '03-程序\AILink\zxing.dll') (Join-Path $bin 'zxing.dll') -Force
if (-not (Test-Path (Join-Path $bin 'core\mihomo.exe'))) {
    New-Item -ItemType Directory -Force (Join-Path $bin 'core') | Out-Null
    Copy-Item (Join-Path $root '03-程序\AILink\core\mihomo.exe') (Join-Path $bin 'core\mihomo.exe') -Force
}

$env:AILINK_DATA = Join-Path $root '05-测试\data'
& "$bin\AILink.Tests.exe" unit
Write-Host ("unit exit: " + $LASTEXITCODE)
& "$bin\AILink.Tests.exe" guard
Write-Host ("guard exit: " + $LASTEXITCODE)

Get-Process AILink.Tests -ErrorAction SilentlyContinue | Stop-Process -Force
$py = 'C:\Users\ikjyg\.dsh\dsh-runtimes\dsh-primary-runtime\dependencies\python\python.exe'
$mock = Start-Process -FilePath $py -ArgumentList "`"$root\05-测试\mock_servers.py`" 18200 18201 18202 18203" -PassThru -WindowStyle Hidden
Start-Sleep -Seconds 2
try {
    & "$bin\AILink.Tests.exe" e2e 18200 18201 18202 18203
    Write-Host ("e2e exit: " + $LASTEXITCODE)
} finally {
    try { Stop-Process -Id $mock.Id -Force } catch { }
}
