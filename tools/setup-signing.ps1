# Creates the release signing key for LabelForge, once, and shows the four GitHub secrets to add.
#
# Android only installs an update if it is signed with the SAME key as the installed app. So the key is made
# once, kept outside the repository (Documents\LabelForge-signing), and never replaced. Back that folder up.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$dir = Join-Path (Split-Path $repo -Parent) 'LabelForge-signing'
$ks = Join-Path $dir 'labelforge-release.keystore'
$props = Join-Path $dir 'signing.properties'
$secretsFile = Join-Path $dir 'github-secrets.txt'
$alias = 'labelforge'

function Find-Keytool {
    $candidates = @()
    if ($env:JAVA_HOME) { $candidates += Join-Path $env:JAVA_HOME 'bin\keytool.exe' }
    $candidates += Get-ChildItem 'C:\Program Files\Microsoft' -Directory -Filter 'jdk-*' -ErrorAction SilentlyContinue |
        Sort-Object Name -Descending | ForEach-Object { Join-Path $_.FullName 'bin\keytool.exe' }
    $candidates += 'C:\Program Files\Android\Android Studio\jbr\bin\keytool.exe'
    $hit = $candidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
    if (-not $hit) { $cmd = Get-Command keytool -ErrorAction SilentlyContinue; if ($cmd) { $hit = $cmd.Source } }
    return $hit
}

New-Item -ItemType Directory -Force -Path $dir | Out-Null

if (Test-Path $ks) {
    Write-Host "A signing key already exists, keeping it:" -ForegroundColor Yellow
    Write-Host "  $ks"
    if (-not (Test-Path $props)) { throw "signing.properties is missing next to the key; it holds the password. Restore it from your backup." }
    $pass = ((Get-Content $props | Where-Object { $_ -like 'password=*' }) -replace '^password=', '')
} else {
    $keytool = Find-Keytool
    if (-not $keytool) {
        throw "Java's keytool wasn't found. Run build-android.cmd once first (it installs Java 17), then run this again."
    }
    # Long random password (letters and digits only, so it survives copy/paste into GitHub).
    $chars = [char[]]'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789'
    $bytes = New-Object byte[] 32
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $pass = -join ($bytes | ForEach-Object { $chars[$_ % $chars.Length] })

    Write-Host "Creating the signing key (valid 30 years)..." -ForegroundColor Cyan
    & $keytool -genkeypair -v -storetype PKCS12 -keystore $ks -alias $alias -keyalg RSA -keysize 4096 -validity 11000 `
        -storepass $pass -keypass $pass -dname "CN=LabelForge, OU=Lab, O=LabelForge, C=US" | Out-Host
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $ks)) { throw "keytool failed" }
    Set-Content -Path $props -Encoding ascii -Value @("keystore=$ks", "alias=$alias", "password=$pass")
}

$b64 = [Convert]::ToBase64String([IO.File]::ReadAllBytes($ks))
Set-Content -Path $secretsFile -Encoding ascii -Value @(
    "Add these on github.com: your LabelForge repository > Settings > Secrets and variables > Actions > New repository secret.",
    "Name each secret exactly as shown; paste the value on the line after it (one long line for the keystore).",
    "",
    "ANDROID_KEYSTORE_BASE64", $b64, "",
    "ANDROID_KEYSTORE_PASSWORD", $pass, "",
    "ANDROID_KEY_ALIAS", $alias, "",
    "ANDROID_KEY_PASSWORD", $pass
)

# If the GitHub CLI is installed and signed in, offer to add the secrets directly.
$gh = Get-Command gh -ErrorAction SilentlyContinue
$added = $false
if ($gh) {
    Push-Location $repo
    try {
        & gh auth status *> $null
        $remote = (& git remote get-url origin 2>$null)
        if ($LASTEXITCODE -eq 0 -and $remote) {
            $answer = Read-Host "Add the four secrets to $remote now with the GitHub CLI? (y/n)"
            if ($answer -match '^[yY]') {
                $b64 | & gh secret set ANDROID_KEYSTORE_BASE64
                $pass | & gh secret set ANDROID_KEYSTORE_PASSWORD
                $alias | & gh secret set ANDROID_KEY_ALIAS
                $pass | & gh secret set ANDROID_KEY_PASSWORD
                $added = $true
                Write-Host "Secrets added." -ForegroundColor Green
            }
        }
    } catch { } finally { Pop-Location }
}

Write-Host ""
Write-Host "Done. Your signing key is in:" -ForegroundColor Green
Write-Host "  $dir"
Write-Host "BACK UP THIS FOLDER (e.g. to a USB stick). Without it you can't publish updates that install over the app."
if (-not $added) {
    Write-Host ""
    Write-Host "Next: add the four GitHub secrets listed in github-secrets.txt (opening it now)."
    Write-Host "Delete github-secrets.txt after adding them; signing.properties keeps what this PC needs."
    Start-Process notepad.exe $secretsFile
}
