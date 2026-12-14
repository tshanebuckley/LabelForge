# LabelForge - Android emulator setup, build and deploy (Windows).
# Run via build-android.cmd. Safe to re-run: finished steps are skipped or quick.
# Writes everything to build-android.log in the project folder.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

# Workload installs need admin rights: relaunch elevated (same user, UAC prompt).
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Start-Process powershell -Verb RunAs -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    exit
}

Start-Transcript -Path (Join-Path $root 'build-android.log') -Force | Out-Null
$project = Join-Path $root 'src\LabelForge.App\LabelForge.App.csproj'
$sdk = Join-Path $env:LOCALAPPDATA 'Android\Sdk'
$avd = 'LabelForge_API35'
$image = 'system-images;android-35;google_apis;x86_64'

function Step($title) { Write-Host ""; Write-Host "=== $title ===" -ForegroundColor Cyan }
function Check($what) { if ($LASTEXITCODE -ne 0) { throw "$what failed (exit code $LASTEXITCODE)" } }

try {
    Step '.NET SDK'
    dotnet --list-sdks; Check 'dotnet'

    Step 'Java 17 (Microsoft OpenJDK)'
    $jdk = Get-ChildItem 'C:\Program Files\Microsoft' -Directory -Filter 'jdk-17*' -ErrorAction SilentlyContinue | Select-Object -Last 1
    if (-not $jdk) {
        winget install --id Microsoft.OpenJDK.17 -e --silent --accept-source-agreements --accept-package-agreements; Check 'winget OpenJDK'
        $jdk = Get-ChildItem 'C:\Program Files\Microsoft' -Directory -Filter 'jdk-17*' | Select-Object -Last 1
    }
    $jdk = $jdk.FullName
    $env:JAVA_HOME = $jdk
    Write-Host "JDK: $jdk"

    Step 'MAUI Android workload'
    dotnet workload install maui-android; Check 'workload install'

    Step "Android SDK (platform, build tools, platform-tools) into $sdk"
    New-Item -ItemType Directory -Force -Path $sdk | Out-Null
    dotnet build $project -t:InstallAndroidDependencies -f net9.0-android `
        "-p:LabelForgeTarget=android" "-p:AndroidSdkDirectory=$sdk" "-p:JavaSdkDirectory=$jdk" "-p:AcceptAndroidSDKLicenses=True"
    Check 'InstallAndroidDependencies'

    $sm = Get-ChildItem (Join-Path $sdk 'cmdline-tools') -Recurse -Filter 'sdkmanager.bat' | Select-Object -First 1
    $am = Get-ChildItem (Join-Path $sdk 'cmdline-tools') -Recurse -Filter 'avdmanager.bat' | Select-Object -First 1
    if (-not $sm) { throw 'sdkmanager not found under cmdline-tools' }

    Step 'Emulator and Android 15 x86_64 system image (~1.5 GB download the first time)'
    ("y`n" * 30) | & $sm.FullName "--sdk_root=$sdk" --licenses | Out-Null
    & $sm.FullName "--sdk_root=$sdk" 'emulator' 'platform-tools' $image; Check 'sdkmanager'

    $emulator = Join-Path $sdk 'emulator\emulator.exe'
    $adb = Join-Path $sdk 'platform-tools\adb.exe'

    Step 'Hardware acceleration check'
    & $emulator -accel-check
    if ($LASTEXITCODE -ne 0) {
        Write-Host 'Hardware acceleration is not available. Turn on "Windows Hypervisor Platform" in' -ForegroundColor Yellow
        Write-Host '"Turn Windows features on or off", restart, and run this again.' -ForegroundColor Yellow
        throw 'emulator acceleration unavailable'
    }

    Step "Emulator profile $avd"
    $existing = & $emulator -list-avds
    if ($existing -notcontains $avd) {
        'no' | & $am.FullName create avd -n $avd -k $image -d 'pixel_7' --force; Check 'avdmanager'
    } else { Write-Host 'already exists' }

    Step 'Starting the emulator'
    $running = (& $adb devices) -match '^emulator-\d+\s+device'
    if (-not $running) {
        Start-Process -FilePath $emulator -ArgumentList @('-avd', $avd, '-gpu', 'auto', '-no-boot-anim')
    }
    & $adb wait-for-device
    $deadline = (Get-Date).AddMinutes(6)
    while (((& $adb -e shell getprop sys.boot_completed) -join '').Trim() -ne '1') {
        if ((Get-Date) -gt $deadline) { throw 'emulator did not finish booting within 6 minutes' }
        Start-Sleep -Seconds 3
    }
    Write-Host 'Emulator is up.'

    Step 'Building LabelForge for Android and installing it on the emulator'
    dotnet build $project -t:Run -f net9.0-android -c Debug `
        "-p:LabelForgeTarget=android" "-p:AndroidSdkDirectory=$sdk" "-p:JavaSdkDirectory=$jdk" `
        "-p:RuntimeIdentifier=android-x64" "-p:AdbTarget=-e"
    Check 'build/deploy'

    Write-Host ''
    Write-Host 'RESULT: OK - LabelForge is running in the emulator. Tell Claude it is done.' -ForegroundColor Green
}
catch {
    Write-Host ''
    Write-Host "RESULT: FAILED - $($_.Exception.Message). Tell Claude it is done." -ForegroundColor Red
}
finally {
    Stop-Transcript | Out-Null
    Read-Host 'Press Enter to close'
}
