param(
    [switch]$SkipTests,
    [switch]$FrameworkDependent
)

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

Write-Host "=== 双线网卡切换 v1.32 (Windows 11) ===" -ForegroundColor Cyan

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "未找到 dotnet CLI，请先安装 .NET 8 SDK: https://dotnet.microsoft.com/download/dotnet/8.0"
}

if (-not $SkipTests) {
    Write-Host "`n[1/2] 运行单元测试..." -ForegroundColor Yellow
    dotnet test "tests/NetSwitchTray.Tests/NetSwitchTray.Tests.csproj" -c Release
}

$selfContained = if ($FrameworkDependent) { "false" } else { "true" }
$outDir = if ($FrameworkDependent) { "dist/win-x64-fdd" } else { "dist/win-x64" }

Write-Host "`n[2/2] 发布单文件 EXE -> $outDir ..." -ForegroundColor Yellow
dotnet publish "src/NetSwitchTray/NetSwitchTray.csproj" `
    -c Release `
    -r win-x64 `
    --self-contained $selfContained `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -o $outDir

Write-Host "`n发布完成: $outDir/NetSwitchTray.exe" -ForegroundColor Green
