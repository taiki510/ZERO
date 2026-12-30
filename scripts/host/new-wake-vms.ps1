[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)]
    [string]$SourceVmdk,
    [Parameter(Mandatory)]
    [string]$PublicKey,
    [Parameter(Mandatory)]
    [ValidatePattern('^zero-wake-[a-z][a-z0-9_-]{0,15}$')]
    [string[]]$VmNames,
    [ValidateRange(30, 2000)]
    [int]$DiskGB = 30,
    [string]$VmRoot = 'C:\VMs',
    [string]$Workstation = 'C:\Program Files\VMware\VMware Workstation'
)

$ErrorActionPreference = 'Stop'
function Invoke-CheckedProgram {
    param([string]$Program, [string[]]$Arguments)
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Program failed ($LASTEXITCODE)" }
}
function Write-VmText {
    param([string]$LiteralPath, [string]$Value)
    [IO.File]::WriteAllText($LiteralPath, $Value.Replace([string][char]13, '') + [char]10, [Text.UTF8Encoding]::new($false))
}
function ConvertTo-WslPath {
    param([string]$WindowsPath)
    $parentPath = Split-Path -Parent $WindowsPath
    $path = & wsl.exe -d Ubuntu-22.04 --exec wslpath -u ($parentPath.Replace('\', '/'))
    if ($LASTEXITCODE -ne 0) { throw "WSL path conversion failed for $WindowsPath" }
    return $path.Trim() + '/' + (Split-Path -Leaf $WindowsPath)
}

$source = (Resolve-Path -LiteralPath $SourceVmdk).ProviderPath
$root = (Resolve-Path -LiteralPath $VmRoot).ProviderPath
$key = (Get-Content -LiteralPath $PublicKey -Raw).Trim()
if ($key -notmatch '^(ssh-ed25519|ssh-rsa) [A-Za-z0-9+/=]+(?: [^\r\n]+)?$') { throw 'Expected an SSH public key.' }
$key = ($key -split ' ', 3)[0..1] -join ' '
$diskManager = Join-Path $Workstation 'vmware-vdiskmanager.exe'
Get-Item -LiteralPath $diskManager | Out-Null

foreach ($name in $VmNames) {
    $dir = Join-Path $root $name
    $vmx = Join-Path $dir "$name.vmx"
    if (Test-Path -LiteralPath $vmx) {
        Get-Item -LiteralPath $vmx
        continue
    }
    if (Test-Path -LiteralPath (Join-Path $dir 'disk.vmdk')) { throw "Incomplete VM disk already exists: $dir" }
    if (-not $PSCmdlet.ShouldProcess($dir, 'Create Ubuntu wake VM')) { continue }
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    $seed = Join-Path $dir 'seed'
    New-Item -ItemType Directory -Path $seed -Force | Out-Null
    Write-VmText (Join-Path $seed 'meta-data') @"
instance-id: $name
local-hostname: $name
"@
    Write-VmText (Join-Path $seed 'user-data') @"
#cloud-config
hostname: $name
ssh_pwauth: false
disable_root: true
users:
  - name: zero
    shell: /bin/bash
    groups: [adm]
    sudo: "ALL=(ALL) NOPASSWD:ALL"
    lock_passwd: true
    ssh_authorized_keys:
      - $key
package_update: true
packages: [ca-certificates, curl, git, gh, jq, nftables, open-vm-tools, openssh-server]
runcmd:
  - [sh, -c, 'cat /etc/ssh/ssh_host_ed25519_key.pub > /dev/ttyS0']
"@
    Invoke-CheckedProgram wsl.exe @('-d', 'Ubuntu-22.04', '--exec', 'xorriso', '-as', 'mkisofs',
        '-volid', 'CIDATA', '-joliet', '-rock', '-output', (ConvertTo-WslPath (Join-Path $dir 'seed.iso')),
        (ConvertTo-WslPath $seed))
    $disk = Join-Path $dir 'disk.vmdk'
    Invoke-CheckedProgram $diskManager @('-r', $source, '-t', '0', $disk)
    Invoke-CheckedProgram $diskManager @('-x', "${DiskGB}GB", $disk)
    Write-VmText $vmx @"
.encoding = "UTF-8"
config.version = "8"
virtualHW.version = "19"
displayName = "$name"
guestOS = "ubuntu-64"
firmware = "bios"
rtc.diffFromUTC = "0"
numvcpus = "1"
memsize = "2048"
mainMem.useNamedFile = "FALSE"
scsi0.present = "TRUE"
scsi0.virtualDev = "lsilogic"
scsi0:0.present = "TRUE"
scsi0:0.fileName = "disk.vmdk"
sata0.present = "TRUE"
sata0:0.present = "TRUE"
sata0:0.deviceType = "cdrom-image"
sata0:0.fileName = "seed.iso"
ethernet0.present = "TRUE"
ethernet0.connectionType = "nat"
ethernet0.virtualDev = "e1000"
ethernet0.addressType = "generated"
serial0.present = "TRUE"
serial0.fileType = "file"
serial0.fileName = "console.log"
serial0.yieldOnMsrRead = "TRUE"
"@
    Get-Item -LiteralPath $vmx
}
