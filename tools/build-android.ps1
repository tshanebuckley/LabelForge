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
# Software rendering works with every graphics driver (host GPU mode shows a black screen on some).
# For more speed, set LF_EMU_GPU=host before running.
$gpu = if ($env:LF_EMU_GPU) { $env:LF_EMU_GPU } else { 'swiftshader_indirect' }
$bootedMarker = Join-Path $PSScriptRoot '.emulator-booted'

function Step($title) { Write-Host ""; Write-Host "=== $title ===" -ForegroundColor Cyan }
function Check($what) { if ($LASTEXITCODE -ne 0) { throw "$what failed (exit code $LASTEXITCODE)" } }

try {
    Step '.NET 10 SDK'
    if (-not (dotnet --list-sdks 2>$null | Select-String '^10\.')) {
        winget install --id Microsoft.DotNet.SDK.10 -e --silent --accept-source-agreements --accept-package-agreements; Check 'winget .NET 10 SDK'
        $env:PATH = [Environment]::GetEnvironmentVariable('PATH', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('PATH', 'User')
    }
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
    dotnet build $project -t:InstallAndroidDependencies -f net10.0-android `
        "-p:LabelForgeTarget=android" "-p:AndroidSdkDirectory=$sdk" "-p:JavaSdkDirectory=$jdk" "-p:AcceptAndroidSDKLicenses=True"
    Check 'InstallAndroidDependencies'

    $sm = Get-ChildItem (Join-Path $sdk 'cmdline-tools') -Recurse -Filter 'sdkmanager.bat' | Select-Object -First 1
    $am = Get-ChildItem (Join-Path $sdk 'cmdline-tools') -Recurse -Filter 'avdmanager.bat' | Select-Object -First 1
    if (-not $sm) { throw 'sdkmanager not found under cmdline-tools' }

    Step 'Emulator and Android 15 x86_64 system image (~1.5 GB download the first time)'
    ("y`n" * 30) | & $sm.FullName "--sdk_root=$sdk" --licenses | Out-Null
    & $sm.FullName "--sdk_root=$sdk" 'emulator' 'platform-tools' 'platforms;android-36' 'build-tools;36.0.0' $image; Check 'sdkmanager'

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

    Step 'Emulator keyboard (use the PC keyboard inside Android)'
    $avdHome = if ($env:ANDROID_AVD_HOME) { $env:ANDROID_AVD_HOME } else { Join-Path $env:USERPROFILE '.android\avd' }
    $config = Join-Path $avdHome "$avd.avd\config.ini"
    $keyboardChanged = $false
    if (Test-Path $config) {
        $lines = @(Get-Content $config)
        if (-not ($lines | Where-Object { $_ -match '^hw\.keyboard\s*=\s*yes' })) {
            $lines = @($lines | Where-Object { $_ -notmatch '^hw\.keyboard\s*=' }) + 'hw.keyboard=yes'
            Set-Content -Path $config -Value $lines -Encoding ASCII
            $keyboardChanged = $true
            Write-Host 'Turned on hw.keyboard (the emulator reads this at start-up).'
        } else { Write-Host 'already on' }
    } else { Write-Host "config.ini not found at $config" -ForegroundColor Yellow }

    Step "Starting the emulator (graphics: $gpu)"
    $running = (& $adb devices) -match '^emulator-\d+\s+device'
    if ($running -and $keyboardChanged) {
        Write-Host 'Restarting the emulator so the keyboard setting takes effect...'
        & $adb -e emu kill | Out-Null
        $wait = (Get-Date).AddSeconds(60)
        while (((& $adb devices) -match '^emulator-\d+') -and (Get-Date) -lt $wait) { Start-Sleep -Seconds 2 }
        $running = $false
    }
    if (-not $running) {
        $emuArgs = @('-avd', $avd, '-gpu', $gpu, '-no-snapshot', '-no-boot-anim')
        if (-not (Test-Path $bootedMarker)) {
            # Never booted successfully yet: start from a clean data partition.
            $emuArgs += '-wipe-data'
            Write-Host 'First boot: starting from clean data (this boot can take 3-8 minutes).'
        }
        Write-Host "emulator $($emuArgs -join ' ')"
        Start-Process -FilePath $emulator -ArgumentList $emuArgs
    }
    & $adb wait-for-device
    $start = Get-Date
    $deadline = $start.AddMinutes(12)
    while (((& $adb -e shell getprop sys.boot_completed) -join '').Trim() -ne '1') {
        if ((Get-Date) -gt $deadline) {
            throw "Android did not finish booting within 12 minutes (graphics: $gpu). Close the emulator window and run again; if it is still black, restart Windows first"
        }
        Start-Sleep -Seconds 15
        $stage = ((& $adb -e shell getprop init.svc.bootanim) -join '').Trim()
        Write-Host ("  still booting after {0:0} s (boot animation: {1})" -f ((Get-Date) - $start).TotalSeconds, $(if ($stage) { $stage } else { 'not started' }))
    }
    Set-Content -Path $bootedMarker -Value (Get-Date)
    Write-Host 'Emulator is up.'

    Step 'Building LabelForge for Android and installing it on the emulator'
    dotnet build $project -t:Run -f net10.0-android -c Debug `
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
