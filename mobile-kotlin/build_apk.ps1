$ErrorActionPreference = "Stop"

$env:GRADLE_USER_HOME = "C:\Users\Rahman\source\apps\_cache\gradle"
$env:JAVA_HOME = "C:\Program Files\Android\Android Studio\jbr"
$env:ANDROID_HOME = "C:\Users\Rahman\AppData\Local\Android\Sdk"

Push-Location $PSScriptRoot
try {
    Write-Host "Building LinkedIn Manager Tablet Release APK..." -ForegroundColor Cyan
    & .\gradlew.bat assembleRelease
    if ($LASTEXITCODE -ne 0) {
        throw "Gradle build failed with exit code $LASTEXITCODE"
    }

    $srcApk = Join-Path $PSScriptRoot "app\build\outputs\apk\release\app-release.apk"
    $releaseDir = Join-Path (Split-Path $PSScriptRoot -Parent) "release"
    New-Item -ItemType Directory -Force -Path $releaseDir | Out-Null
    $dstApk = Join-Path $releaseDir "com.rahmanyazgan.linkedinmanager.apk"

    if (-not (Test-Path $srcApk)) {
        throw "Expected APK not found: $srcApk"
    }

    Copy-Item -Path $srcApk -Destination $dstApk -Force
    $sizeMb = [Math]::Round((Get-Item $dstApk).Length / 1MB, 2)
    Write-Host "APK ready: $dstApk ($sizeMb MB)" -ForegroundColor Green

    $waHook = Join-Path $PSScriptRoot "scripts\send_whatsapp.py"
    if (Test-Path $waHook) {
        & "C:\Python314\python.exe" $waHook $dstApk
    }
}
finally {
    Pop-Location
}
