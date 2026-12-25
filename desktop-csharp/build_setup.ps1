$ErrorActionPreference = "Stop"

Push-Location $PSScriptRoot
try {
    & (Join-Path $PSScriptRoot "build_exe.ps1")

    $iscc = (Get-Command iscc -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -ErrorAction SilentlyContinue)
    if (-not $iscc) {
        $candidates = @(
            "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
            "C:\Program Files\Inno Setup 6\ISCC.exe"
        )
        $iscc = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    }

    if (-not $iscc) {
        Write-Host ""
        Write-Host "Inno Setup 6 (ISCC.exe) bulunamadi." -ForegroundColor Yellow
        Write-Host "Kurmak icin su komutu calistirin:" -ForegroundColor Cyan
        Write-Host "  winget install JRSoftware.InnoSetup" -ForegroundColor White
        Write-Host "Ardindan build_setup.ps1 scriptini tekrar calistirin." -ForegroundColor Yellow
        exit 1
    }

    Write-Host "Building Windows Setup installer via Inno Setup..." -ForegroundColor Cyan
    & $iscc "installer.iss"
    if ($LASTEXITCODE -ne 0) {
        throw "ISCC failed with exit code $LASTEXITCODE"
    }

    $setupExe = Join-Path (Split-Path $PSScriptRoot -Parent) "release\LinkedInManager-Setup-1.0.0.exe"
    $sizeMb = [Math]::Round((Get-Item $setupExe).Length / 1MB, 2)
    Write-Host "Setup installer ready: $setupExe ($sizeMb MB)" -ForegroundColor Green
}
finally {
    Pop-Location
}
