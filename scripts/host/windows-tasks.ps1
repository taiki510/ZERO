# Windows のタスクスケジューラに、次の2つを登録する（ADR-0010、docs/process/host-setup.md）。
#   1. ZERO WSL keep-alive：ログオン時に WSL を起動し、止まらないようにする（ランナーと Docker を動かし続けるため）
#   2. ZERO PM cycle      ：PMの定例サイクルを、毎日決まった時刻に起動する
# 何度実行してもよい（同じ名前のタスクは置き換える）。
#
# 使い方（Windows の PowerShell で）：
#   powershell -ExecutionPolicy Bypass -File \\wsl.localhost\Ubuntu-24.04\home\zero\ZERO\scripts\host\windows-tasks.ps1
#   時刻を変えるとき：... -File <上と同じ> -Times "08:00","20:00"
param(
  [string]$Distro = "Ubuntu-24.04",
  [string]$LinuxUser = "zero",
  [string[]]$Times = @("09:00", "15:00", "21:00")
)
$ErrorActionPreference = "Stop"

$keepAliveAction = New-ScheduledTaskAction -Execute "wsl.exe" -Argument "-d $Distro -u $LinuxUser --exec sleep infinity"
$keepAliveTrigger = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME
$keepAliveSettings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
  -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew
Register-ScheduledTask -TaskName "ZERO WSL keep-alive" -Action $keepAliveAction -Trigger $keepAliveTrigger `
  -Settings $keepAliveSettings -Description "ZERO: WSL を起動し続ける（ADR-0010）" -Force | Out-Null

$pmCommand = '~/ZERO/scripts/pm-cycle.sh >> ~/.local/state/zero/pm-cycle.log 2>&1'
$pmAction = New-ScheduledTaskAction -Execute "wsl.exe" -Argument "-d $Distro -u $LinuxUser --cd ~ -- bash -lc `"$pmCommand`""
$pmTriggers = $Times | ForEach-Object { New-ScheduledTaskTrigger -Daily -At $_ }
$pmSettings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
  -ExecutionTimeLimit (New-TimeSpan -Hours 3) -MultipleInstances IgnoreNew -StartWhenAvailable
Register-ScheduledTask -TaskName "ZERO PM cycle" -Action $pmAction -Trigger $pmTriggers `
  -Settings $pmSettings -Description "ZERO: PMの定例サイクル（ADR-0010）" -Force | Out-Null

Write-Host "登録しました：ZERO WSL keep-alive（ログオン時）、ZERO PM cycle（$($Times -join ', ')）"
Write-Host "今すぐ WSL を起動し続けるには：Start-ScheduledTask -TaskName 'ZERO WSL keep-alive'"
