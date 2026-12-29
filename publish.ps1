$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$dist = Join-Path $root "dist"

Get-Process DriftLight, DriftLight.Daemon -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400

if (Test-Path $dist) {
    Remove-Item -Recurse -Force $dist
}
New-Item -ItemType Directory -Force -Path $dist | Out-Null

$dotnet = "dotnet"
$localDotnet = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet\dotnet.exe"
if (Test-Path $localDotnet) {
    $dotnet = $localDotnet
}

Write-Host "Building DriftLight..." -ForegroundColor Cyan
& $dotnet publish (Join-Path $root "src\DriftLight\DriftLight.csproj") -c Release -o $dist -p:EnableSourceControlManagerQueries=false --nologo

$nativeCpp = Join-Path $root "src\DriftLight.Daemon.Native\main.cpp"
$vcvars = @(
    "D:\Microsoft Visual Studio\VC\Auxiliary\Build\vcvars64.bat",
    "D:\Microsoft Visual Studio Community\VC\Auxiliary\Build\vcvars64.bat",
    "C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvars64.bat"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if ((Test-Path $nativeCpp) -and $vcvars) {
    Write-Host "Building DriftLight.Daemon (Native C++/Win32)..." -ForegroundColor Cyan
    $outExe = Join-Path $dist "DriftLight.Daemon.exe"
    $outObj = Join-Path $root "src\DriftLight.Daemon.Native\main.obj"
    $rcFile = Join-Path $root "src\DriftLight.Daemon.Native\app.rc"
    $resFile = Join-Path $root "src\DriftLight.Daemon.Native\app.res"
    cmd /c "`"$vcvars`" >nul && rc /nologo /fo `"$resFile`" `"$rcFile`" && cl /nologo /O2 /MT /EHsc /utf-8 /DUNICODE /D_UNICODE `"$nativeCpp`" `"$resFile`" /Fe:`"$outExe`" /Fo:`"$outObj`" /link /SUBSYSTEM:WINDOWS"
} else {
    Write-Host "Building DriftLight.Daemon (.NET fallback)..." -ForegroundColor Cyan
    & $dotnet publish (Join-Path $root "src\DriftLight.Daemon\DriftLight.Daemon.csproj") -c Release -o $dist -p:EnableSourceControlManagerQueries=false --nologo
}

Write-Host "`nDone! Output ready at: $dist" -ForegroundColor Green
