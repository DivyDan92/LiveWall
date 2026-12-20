# Installs (or updates) LiveWall for the person signed in to this PC.
# Made for PC Manager's Run tab, which runs scripts as SYSTEM, but also works from
# an admin or normal PowerShell window.
#
# It downloads the newest LiveWall.exe from GitHub Releases, then runs
# "LiveWall.exe --install" as the signed-in user. That copies LiveWall into
# %LocalAppData%\Programs\LiveWall, adds Desktop and Start menu shortcuts and an
# Installed apps entry. From then on LiveWall updates itself.
#
# Settings:
#   $Open = $true    opens LiveWall on the user's screen when it's done
#   $Open = $false   installs quietly (a copy that was already running is restarted in the tray)
$Open = $true
$Repo = 'DivyDan92/LiveWall'

$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

# 1. Find the newest release's LiveWall.exe.
Write-Output "Looking up the latest LiveWall release..."
$rel = Invoke-RestMethod -Uri "https://api.github.com/repos/$Repo/releases/latest" -Headers @{ 'User-Agent' = 'LiveWall-Installer' } -UseBasicParsing
$asset = $rel.assets | Where-Object { $_.name -eq 'LiveWall.exe' } | Select-Object -First 1
if (-not $asset) { throw "Release $($rel.tag_name) has no LiveWall.exe attached." }
Write-Output "Latest version: $($rel.tag_name)"

# 2. Download it somewhere every user can read.
$dir = Join-Path $env:SystemDrive 'ProgramData\LiveWall'
New-Item -ItemType Directory -Path $dir -Force | Out-Null
$exe = Join-Path $dir 'LiveWall.exe'
Write-Output "Downloading $([math]::Round($asset.size / 1MB, 1)) MB..."
$ProgressPreference = 'SilentlyContinue'   # Invoke-WebRequest is far faster without its progress bar
Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $exe -UseBasicParsing
if ((Get-Item $exe).Length -lt 1MB) { throw 'The download looks incomplete.' }

# 3. Run the installer as the signed-in user (LiveWall installs per user, no admin needed).
$installed = 'Join-Path $env:LocalAppData ''Programs\LiveWall\LiveWall.exe'''
$open = if ($Open) { '$true' } else { '$false' }
$userScript = @"
`$was = [bool](Get-Process LiveWall -ErrorAction SilentlyContinue)
Start-Process -FilePath '$exe' -ArgumentList '--install' -Wait
`$app = $installed
if ($open) { Start-Process -FilePath `$app }
elseif (`$was) { Start-Process -FilePath `$app -ArgumentList '--background' }
"@

$isSystem = [Security.Principal.WindowsIdentity]::GetCurrent().IsSystem
if (-not $isSystem) {
    # Run straight from a normal PowerShell window: install for whoever ran it.
    Invoke-Expression $userScript
    Write-Output "LiveWall $($rel.tag_name) installed for $env:USERNAME."
    return
}

$user = ''
try { $user = [string](Get-CimInstance Win32_ComputerSystem).UserName } catch {}
if (-not $user) {
    # Signed in over Remote Desktop, or the console user isn't reported: use whoever owns Explorer.
    $ex = Get-CimInstance Win32_Process -Filter "Name='explorer.exe'" | Select-Object -First 1
    if ($ex) { $o = Invoke-CimMethod -InputObject $ex -MethodName GetOwner; if ($o.User) { $user = "$($o.Domain)\$($o.User)" } }
}
if (-not $user) { throw 'Nobody is signed in to this PC. LiveWall installs per user, so run this again once someone has signed in.' }
Write-Output "Installing for $user..."

$encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($userScript))
$task = 'LiveWall Install'
$action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand $encoded"
$trigger = New-ScheduledTaskTrigger -Once -At (Get-Date).AddSeconds(1)
$principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 10)
Register-ScheduledTask -TaskName $task -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null
Start-ScheduledTask -TaskName $task

# Wait for it to finish (up to 3 minutes), then tidy up.
$deadline = (Get-Date).AddMinutes(3)
do { Start-Sleep -Seconds 2; $state = (Get-ScheduledTask -TaskName $task).State } while ($state -eq 'Running' -and (Get-Date) -lt $deadline)
$result = (Get-ScheduledTaskInfo -TaskName $task).LastTaskResult
Unregister-ScheduledTask -TaskName $task -Confirm:$false

# Check the installed copy is there.
$profileDir = (Get-CimInstance Win32_UserProfile | Where-Object {
    try { (New-Object Security.Principal.SecurityIdentifier $_.SID).Translate([Security.Principal.NTAccount]).Value -eq $user } catch { $false }
} | Select-Object -First 1).LocalPath
$target = if ($profileDir) { Join-Path $profileDir 'AppData\Local\Programs\LiveWall\LiveWall.exe' }
if ($target -and (Test-Path $target)) {
    Write-Output "LiveWall $($rel.tag_name) installed for $user at $target"
} elseif ($state -eq 'Running') {
    Write-Output "Still installing after 3 minutes; check the PC in a moment."
} else {
    throw "LiveWall didn't install (task result $result). See %AppData%\LiveWall\install-log.txt on that user's account."
}
