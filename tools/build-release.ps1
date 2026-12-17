# Builds a signed release APK on this PC, with the same key as the GitHub builds, into release\.
# Needs: build-android.cmd run once (Java, Android SDK, MAUI workload) and setup-signing.cmd run once.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$props = Join-Path (Split-Path $repo -Parent) 'LabelForge-signing\signing.properties'
if (-not (Test-Path $props)) { throw "No signing key yet. Run setup-signing.cmd first." }
$p = @{}; Get-Content $props | ForEach-Object { $k, $v = $_ -split '=', 2; $p[$k] = $v }

$jdk = Get-ChildItem 'C:\Program Files\Microsoft' -Directory -Filter 'jdk-17*' -ErrorAction SilentlyContinue | Select-Object -Last 1
if (-not $jdk) { throw "Java 17 not found. Run build-android.cmd once first." }
$sdk = Join-Path $env:LOCALAPPDATA 'Android\Sdk'

$name = Read-Host "Version name for this build (e.g. 1.0.0)"
if (-not $name) { $name = '0.0.0-local' }
$code = [int]([DateTimeOffset]::UtcNow.ToUnixTimeSeconds() / 60)   # same rule as the GitHub workflow

$env:LF_STORE_PASS = $p['password']
$out = Join-Path $env:TEMP 'labelforge-release'
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
Write-Host "Building LabelForge $name (code $code)... this takes a few minutes." -ForegroundColor Cyan
& dotnet publish (Join-Path $repo 'src\LabelForge.App\LabelForge.App.csproj') -c Release -f net10.0-android `
    "-p:LabelForgeTarget=android" "-p:AndroidSdkDirectory=$sdk" "-p:JavaSdkDirectory=$($jdk.FullName)" `
    "-p:ApplicationDisplayVersion=$name" "-p:ApplicationVersion=$code" `
    "-p:AndroidKeyStore=true" "-p:AndroidSigningKeyStore=$($p['keystore'])" "-p:AndroidSigningKeyAlias=$($p['alias'])" `
    "-p:AndroidSigningStorePass=env:LF_STORE_PASS" "-p:AndroidSigningKeyPass=env:LF_STORE_PASS" -o $out
$ok = $LASTEXITCODE -eq 0
Remove-Item Env:\LF_STORE_PASS
if (-not $ok) { throw "Build failed (see above)." }

$apk = Get-ChildItem $out -Recurse -Filter '*-Signed.apk' | Select-Object -First 1
$dest = Join-Path $repo 'release'
New-Item -ItemType Directory -Force -Path $dest | Out-Null
$final = Join-Path $dest "LabelForge-$name.apk"
Copy-Item $apk.FullName $final -Force
Write-Host "Signed APK: $final" -ForegroundColor Green
Write-Host "Upload it to a GitHub release, or copy it to the phone and open it."
Start-Process explorer.exe "/select,`"$final`""
