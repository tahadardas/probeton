[CmdletBinding()]
param(
    [ValidatePattern('^COM[1-9][0-9]{0,2}$')]
    [string] $TargetPort = 'COM6'
)

$ErrorActionPreference = 'Stop'
$hardwareIdPattern = 'VID_067B&PID_2303'
$enumRoot = 'Registry::HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Enum'
$driverDirectory = Join-Path $PSScriptRoot '..\Drivers\Prolific-PL2303-3.3.2.102'
$driverInf = Join-Path $driverDirectory 'ser2pl.inf'
$logPath = Join-Path $env:ProgramData 'PropetonNext\logs\configure-prolific-port.log'

function Write-Log([string] $Message) {
    $line = '{0:u} {1}' -f [DateTime]::UtcNow, $Message
    Write-Host $line
    $parent = Split-Path -Parent $logPath
    New-Item -ItemType Directory -Path $parent -Force | Out-Null
    Add-Content -LiteralPath $logPath -Value $line -Encoding UTF8
}

function Invoke-PnpUtil {
    param([string[]] $Arguments, [int[]] $AllowedExitCodes = @(0))
    & "$env:WINDIR\System32\pnputil.exe" @Arguments
    $code = $LASTEXITCODE
    if ($code -notin $AllowedExitCodes) {
        throw "pnputil $($Arguments -join ' ') failed with exit code $code"
    }
}

function Get-PortRegistryEntries {
    Get-PnpDevice -Class Ports -ErrorAction SilentlyContinue |
        ForEach-Object {
            $deviceParametersPath = Join-Path (Join-Path $enumRoot $_.InstanceId) 'Device Parameters'
            $parameters = Get-ItemProperty -LiteralPath $deviceParametersPath -Name PortName -ErrorAction SilentlyContinue
            if ($parameters.PortName -match '^COM[1-9][0-9]{0,2}$') {
                [pscustomobject]@{
                    Port = $parameters.PortName.ToUpperInvariant()
                    DeviceInstanceId = $_.InstanceId
                }
            }
        }
}

$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    $powershell = (Get-Process -Id $PID).Path
    $argumentLine = '-NoProfile -ExecutionPolicy Bypass -File "{0}" -TargetPort {1}' -f $PSCommandPath, $TargetPort
    $elevatedProcess = Start-Process -FilePath $powershell -ArgumentList $argumentLine -Verb RunAs -Wait -PassThru
    exit $elevatedProcess.ExitCode
}

try {
    Write-Log "Starting offline PL2303 setup; target port=$TargetPort"
    if (-not [Environment]::Is64BitOperatingSystem) { throw 'This bundled driver package is for 64-bit Windows only.' }
    if (-not (Test-Path -LiteralPath $driverInf -PathType Leaf)) { throw "Bundled Prolific 3.3.2.102 INF is missing: $driverInf" }
    $infText = Get-Content -LiteralPath $driverInf -Raw
    if ($infText -notmatch '(?im)^DriverVer\s*=\s*09/24/2008\s*,\s*3\.3\.2\.102\s*$') { throw 'The bundled INF is not the expected Prolific 3.3.2.102 package.' }
    $catalog = Get-AuthenticodeSignature -LiteralPath (Join-Path $driverDirectory 'ser2pl.cat')
    if ($catalog.Status -ne 'Valid' -or $catalog.SignerCertificate.Subject -notmatch 'Microsoft Windows Hardware Compatibility Publisher') { throw 'The bundled Prolific driver catalog signature is invalid.' }

    if (Get-Process -Name 'Propeton.Next','PropetonNext','Probeton' -ErrorAction SilentlyContinue) {
        throw 'Close Propeton before changing its serial driver or port.'
    }

    $devices = @(Get-PnpDevice -PresentOnly -Class Ports | Where-Object { $_.InstanceId -match $hardwareIdPattern })
    if ($devices.Count -ne 1) { throw "Expected exactly one connected PL2303 adapter; found $($devices.Count)." }
    $device = $devices[0]
    $id = $device.InstanceId
    $parametersPath = Join-Path (Join-Path $enumRoot $id) 'Device Parameters'
    if (-not (Test-Path -LiteralPath $parametersPath)) { throw "Windows port configuration is missing for $id." }

    $targetOwners = @(Get-PortRegistryEntries | Where-Object { $_.Port -eq $TargetPort -and $_.DeviceInstanceId -ine $id })
    foreach ($owner in $targetOwners) {
        if ($owner.DeviceInstanceId -notmatch $hardwareIdPattern) { throw "$TargetPort is assigned to another device ($($owner.DeviceInstanceId)); it was not stopped or removed." }
        $present = @(Get-PnpDevice -PresentOnly | Where-Object { $_.InstanceId -ieq $owner.DeviceInstanceId }).Count -gt 0
        if ($present) { throw "$TargetPort is used by another connected PL2303 adapter ($($owner.DeviceInstanceId))." }
        Write-Log "Removing disconnected duplicate PL2303 node holding ${TargetPort}: $($owner.DeviceInstanceId)"
        Invoke-PnpUtil -Arguments @('/remove-device', $owner.DeviceInstanceId)
    }

    if (-not (Get-Command Get-WindowsDriver -ErrorAction SilentlyContinue)) {
        throw 'The Windows DISM PowerShell module is required to safely inventory all staged PL2303 drivers.'
    }
    $signedDrivers = @(Get-CimInstance Win32_PnPSignedDriver)
    $packageInventory = @(Get-WindowsDriver -Online -All | Where-Object { $_.ProviderName -match 'Prolific' })
    foreach ($package in $packageInventory) {
        $packageInf = $package.OriginalFileName
        if (-not (Test-Path -LiteralPath $packageInf -PathType Leaf)) { continue }
        $packageText = Get-Content -LiteralPath $packageInf -Raw
        if ($packageText -notmatch '(?i)USB\\VID_067B&PID_2303') { continue }
        if ([string]$package.Version -eq '3.3.2.102') { continue }

        $publishedInf = [string]$package.Driver
        $consumers = @($signedDrivers | Where-Object { $_.InfName -eq $publishedInf })
        $unrelatedConsumers = @($consumers | Where-Object { $_.DeviceID -notmatch '(?i)USB\\VID_067B&PID_2303' })
        if ($unrelatedConsumers.Count -gt 0) {
            throw "Driver $publishedInf also serves non-PL2303 devices; refusing to remove that shared package."
        }
        Write-Log "Removing staged PL2303 driver $publishedInf version $($package.Version)."
        Invoke-PnpUtil -Arguments @('/delete-driver', $publishedInf, '/uninstall', '/force')
    }

    Write-Log "Installing bundled Prolific driver from $driverInf"
    Invoke-PnpUtil -Arguments @('/add-driver', $driverInf, '/install') -AllowedExitCodes @(0,259)
    Invoke-PnpUtil -Arguments @('/scan-devices')
    Start-Sleep -Seconds 2

    $device = Get-PnpDevice -PresentOnly -Class Ports | Where-Object { $_.InstanceId -ieq $id }
    if (-not $device) { throw 'The PL2303 did not reappear after driver installation.' }
    $currentDriver = Get-CimInstance Win32_PnPSignedDriver | Where-Object { $_.DeviceID -ieq $id } | Select-Object -First 1
    if (-not $currentDriver -or $currentDriver.DriverVersion -ne '3.3.2.102') { throw "Driver switch failed; Windows currently reports $($currentDriver.DriverVersion) ($($currentDriver.InfName))." }
    if ($device.Status -ne 'OK') { throw "The device status after installation is $($device.Status)." }

    $currentPort = (Get-ItemProperty -LiteralPath $parametersPath -Name PortName).PortName.ToUpperInvariant()
    if ($currentPort -ne $TargetPort) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class PropetonComDatabase {
    [DllImport("msports.dll", ExactSpelling=true)] public static extern int ComDBOpen(out IntPtr handle);
    [DllImport("msports.dll", ExactSpelling=true)] public static extern int ComDBClose(IntPtr handle);
    [DllImport("msports.dll", ExactSpelling=true)] public static extern int ComDBClaimPort(IntPtr handle, uint port, bool forceClaim, out uint forced);
    [DllImport("msports.dll", ExactSpelling=true)] public static extern int ComDBReleasePort(IntPtr handle, uint port);
}
'@ -ErrorAction SilentlyContinue
        $handle = [IntPtr]::Zero
        $openResult = [PropetonComDatabase]::ComDBOpen([ref] $handle)
        if ($openResult -ne 0) { throw "Windows COM database open failed: $openResult" }
        $targetNumber = [uint32] $TargetPort.Substring(3)
        $oldNumber = [uint32] $currentPort.Substring(3)
        $forced = [uint32] 0
        try {
            $claimResult = [PropetonComDatabase]::ComDBClaimPort($handle, $targetNumber, $false, [ref] $forced)
            if ($claimResult -ne 0) { throw "$TargetPort is reserved by Windows (COM database error $claimResult)." }
            Set-ItemProperty -LiteralPath $parametersPath -Name PortName -Value $TargetPort
            Invoke-PnpUtil -Arguments @('/restart-device', $id)
            Start-Sleep -Seconds 2
            $device = Get-PnpDevice -PresentOnly -Class Ports | Where-Object { $_.InstanceId -ieq $id }
            $newPort = (Get-ItemProperty -LiteralPath $parametersPath -Name PortName).PortName.ToUpperInvariant()
            if ($newPort -ne $TargetPort -or -not $device -or $device.Status -ne 'OK') {
                Set-ItemProperty -LiteralPath $parametersPath -Name PortName -Value $currentPort
                [void][PropetonComDatabase]::ComDBReleasePort($handle, $targetNumber)
                throw 'COM assignment failed; the previous port name was restored.'
            }
            [void][PropetonComDatabase]::ComDBReleasePort($handle, $oldNumber)
        }
        finally { [void][PropetonComDatabase]::ComDBClose($handle) }
    }

    $serial = [System.IO.Ports.SerialPort]::new($TargetPort, 19200, [System.IO.Ports.Parity]::Even, 7, [System.IO.Ports.StopBits]::Two)
    $serial.Handshake = [System.IO.Ports.Handshake]::None
    $serial.DtrEnable = $false
    $serial.RtsEnable = $false
    try { $serial.Open(); $serial.Close() }
    catch { throw "Could not exclusively open $TargetPort with 19200/E/7/2. Another process may be using it: $($_.Exception.Message)" }
    finally { $serial.Dispose() }

    $currentDriver = Get-CimInstance Win32_PnPSignedDriver | Where-Object { $_.DeviceID -ieq $id } | Select-Object -First 1
    Write-Log "Verified device=$id; driver=$($currentDriver.DriverVersion); port=$TargetPort; exclusive COM open succeeded with 19200/E/7/2."
    Write-Host "Ready: $TargetPort | Prolific driver $($currentDriver.DriverVersion) | 19200/E/7/2"
    Write-Host 'Serial port is free now; Propeton opens it exclusively while connected.'
    Write-Host "Log: $logPath"
}
catch {
    Write-Log "ERROR: $($_.Exception.Message)"
    Write-Error $_
    exit 1
}
