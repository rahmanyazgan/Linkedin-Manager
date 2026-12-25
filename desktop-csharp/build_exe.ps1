$ErrorActionPreference = "Stop"

Push-Location $PSScriptRoot
try {
    Write-Host "Publishing standalone single-file LinkedInManager.exe (win-x64)..." -ForegroundColor Cyan

    $publishDir = Join-Path $PSScriptRoot "publish"
    $releaseDir = Join-Path (Split-Path $PSScriptRoot -Parent) "release"
    if (Test-Path $publishDir) { Remove-Item -Recurse -Force $publishDir }
    New-Item -ItemType Directory -Force -Path $releaseDir | Out-Null

    & dotnet publish "LinkedInManager.csproj" `
        -c Release `
        -r win-x64 `
        --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:DebugType=none `
        -o $publishDir

    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE"
    }

    $srcExe = Join-Path $publishDir "LinkedInManager.exe"
    $dstExe = Join-Path $releaseDir "LinkedInManager.exe"
    if (-not (Test-Path $srcExe)) {
        throw "Expected EXE not found: $srcExe"
    }

    Copy-Item -Path $srcExe -Destination $dstExe -Force
    Remove-Item -Recurse -Force $publishDir
    $sizeMb = [Math]::Round((Get-Item $dstExe).Length / 1MB, 2)
    Write-Host "Standalone EXE ready: $dstExe ($sizeMb MB)" -ForegroundColor Green
}
finally {
    Pop-Location
}
