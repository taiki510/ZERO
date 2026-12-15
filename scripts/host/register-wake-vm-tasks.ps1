[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^zero-wake-[a-z][a-z0-9_-]{0,15}$')]
    [string[]]$VmNames,
    [string]$VmRoot = 'C:\VMs',
    [string]$Vmrun = 'C:\Program Files\VMware\VMware Workstation\vmrun.exe',
    [switch]$AtLogonOnly
)

$ErrorActionPreference = 'Stop'
$account = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
$vmrunPath = (Resolve-Path -LiteralPath $Vmrun).ProviderPath

$delaySeconds = 60
foreach ($name in $VmNames) {
    $vmxPath = (Resolve-Path -LiteralPath (Join-Path $VmRoot "$name\$name.vmx")).ProviderPath
    $taskName = "ZERO startup $name"
    $action = New-ScheduledTaskAction -Execute $vmrunPath -Argument ('-T ws start "{0}" nogui' -f $vmxPath)
    $delaySeconds += 15
    $delay = "PT${delaySeconds}S"
    $logon = New-ScheduledTaskTrigger -AtLogOn -User $account
    $logon.Delay = $delay
    $triggers = @($logon)
    $logonType = 'Interactive'
    if (!$AtLogonOnly) {
        $boot = New-ScheduledTaskTrigger -AtStartup
        $boot.Delay = $delay
        $triggers += $boot
        $logonType = 'S4U'
    }
    $principal = New-ScheduledTaskPrincipal -UserId $account -LogonType $logonType -RunLevel Limited
    $settingsOptions = @{
        AllowStartIfOnBatteries = $true
        DontStopIfGoingOnBatteries = $true
        StartWhenAvailable = $true
        MultipleInstances = 'IgnoreNew'
        ExecutionTimeLimit = New-TimeSpan -Minutes 5
        RestartCount = 3
        RestartInterval = New-TimeSpan -Minutes 1
    }
    $task = @{
        TaskName = $taskName
        Action = $action
        Trigger = $triggers
        Principal = $principal
        Settings = New-ScheduledTaskSettingsSet @settingsOptions
        Description = "Start $name in VMware Workstation."
    }
    if ($PSCmdlet.ShouldProcess($taskName, 'Register VM auto-start task')) {
        Register-ScheduledTask @task -Force | Out-Null
        Get-ScheduledTask -TaskName $taskName | Select-Object TaskName, State
    }
}
