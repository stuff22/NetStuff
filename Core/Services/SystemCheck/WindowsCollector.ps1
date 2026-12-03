# Net-Stuff PC-System-Check: sammelt Systemdaten (ohne Administratorrechte, nur lesend) und gibt sie als JSON aus.
# Jeder Teil läuft für sich – ein Fehler in einem Teil verhindert die anderen nicht.
$ErrorActionPreference = 'SilentlyContinue'
$ProgressPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$r = [ordered]@{}
function T([string]$n, [scriptblock]$b) { try { $r[$n] = & $b } catch { $r[$n] = @{ error = "$($_.Exception.Message)" } } }
function D($d) { if ($d) { ([datetime]$d).ToUniversalTime().ToString('o') } }
$cv = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'

T os {
    $o = Get-CimInstance Win32_OperatingSystem
    @{ caption = $o.Caption; version = $o.Version; build = $o.BuildNumber; ubr = $cv.UBR; display = $cv.DisplayVersion
       boot = D $o.LastBootUpTime; install = D $o.InstallDate; totalMem = [int64]$o.TotalVisibleMemorySize * 1KB
       freeMem = [int64]$o.FreePhysicalMemory * 1KB; arch = $o.OSArchitecture }
}
T cs { $c = Get-CimInstance Win32_ComputerSystem; @{ name = $c.Name; maker = $c.Manufacturer; model = $c.Model; domain = $c.Domain; partOfDomain = $c.PartOfDomain; type = $c.PCSystemType } }
T cpu { @(Get-CimInstance Win32_Processor | ForEach-Object { @{ name = "$($_.Name)".Trim(); cores = $_.NumberOfCores; threads = $_.NumberOfLogicalProcessors; load = $_.LoadPercentage; mhz = $_.MaxClockSpeed } }) }
T microcode {
    $b = (Get-ItemProperty 'HKLM:\HARDWARE\DESCRIPTION\System\CentralProcessor\0').'Update Revision'
    # 8 Byte (ältere Windows-Versionen: Revision im oberen Teil) oder 4 Byte (Windows 11 24H2+)
    if ($b -and $b.Length -ge 8) { '{0:X}' -f [BitConverter]::ToUInt32($b, 4) }
    elseif ($b -and $b.Length -ge 4) { '{0:X}' -f [BitConverter]::ToUInt32($b, 0) }
}
T bios { $b = Get-CimInstance Win32_BIOS; @{ vendor = $b.Manufacturer; version = $b.SMBIOSBIOSVersion; date = D $b.ReleaseDate } }
T board { $b = Get-CimInstance Win32_BaseBoard; @{ maker = $b.Manufacturer; product = $b.Product } }
T gpu { @(Get-CimInstance Win32_VideoController | ForEach-Object { @{ name = $_.Name; driver = $_.DriverVersion; date = D $_.DriverDate } }) }
T volumes {
    $sh = New-Object -ComObject Shell.Application
    @(Get-Volume | Where-Object { $_.DriveLetter -and $_.DriveType -eq 'Fixed' } | ForEach-Object {
        @{ letter = "$($_.DriveLetter)"; label = $_.FileSystemLabel; size = $_.Size; free = $_.SizeRemaining; fs = $_.FileSystemType
           health = "$($_.HealthStatus)"; bitlocker = $sh.NameSpace("$($_.DriveLetter):").Self.ExtendedProperty('System.Volume.BitLockerProtection') } })
}
T disks {
    @(Get-PhysicalDisk | ForEach-Object {
        $rc = $_ | Get-StorageReliabilityCounter
        @{ name = $_.FriendlyName; media = "$($_.MediaType)"; bus = "$($_.BusType)"; health = "$($_.HealthStatus)"; op = "$($_.OperationalStatus)"
           size = $_.Size; wear = $rc.Wear; temp = $rc.Temperature; hours = $rc.PowerOnHours; readErrors = $rc.ReadErrorsUncorrected } })
}
T defender {
    $m = Get-MpComputerStatus
    if ($m) { @{ av = $m.AntivirusEnabled; rtp = $m.RealTimeProtectionEnabled; sigAge = $m.AntivirusSignatureAge; tamper = $m.IsTamperProtected
                 quickAge = $m.QuickScanAge; mode = "$($m.AMRunningMode)" } }
}
T av { @(Get-CimInstance -Namespace root/SecurityCenter2 -ClassName AntiVirusProduct | ForEach-Object { @{ name = $_.displayName; state = $_.productState } }) }
T firewall { @(Get-NetFirewallProfile | ForEach-Object { @{ name = "$($_.Name)"; enabled = [bool]$_.Enabled } }) }
T fwProducts { @(Get-CimInstance -Namespace root/SecurityCenter2 -ClassName FirewallProduct | ForEach-Object { $_.displayName }) }
T uac { (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System').EnableLUA }
T secureBoot { (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\SecureBoot\State').UEFISecureBootEnabled }
T tpm {
    $t = Get-CimInstance -Namespace root/cimv2/security/microsofttpm -ClassName Win32_Tpm
    if ($t) { @{ enabled = $t.IsEnabled_InitialValue; version = "$($t.SpecVersion)".Split(',')[0] } } else { @{ unknown = $true } }
}
T smb1 { (Get-SmbServerConfiguration).EnableSMB1Protocol }
T rdp { (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Terminal Server').fDenyTSConnections }
T admin { ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) }
T user { "$env:USERDOMAIN\$env:USERNAME" }
T guest { (Get-LocalUser | Where-Object { "$($_.SID)" -like '*-501' }).Enabled }
T autologon { (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon').AutoAdminLogon }
T activation {
    @(Get-CimInstance SoftwareLicensingProduct -Filter "PartialProductKey IS NOT NULL AND ApplicationID='55c92734-d682-4d71-983e-d6ec3f16059f'" |
      ForEach-Object { $_.LicenseStatus })
}
T updates {
    $s = (New-Object -ComObject Microsoft.Update.Session).CreateUpdateSearcher()
    $n = $s.GetTotalHistoryCount()
    $h = @($s.QueryHistory(0, [Math]::Min($n, 120)) | Where-Object { $_.ResultCode -eq 2 })
    # maßgeblich: kumulative Windows-Updates (Sicherheitsupdates), nicht Defender-Signaturen oder Store-Apps
    $last = $h | Where-Object { $_.Title -match 'Kumulatives Update|Cumulative Update|Sicherheitsupdate|Security Update' -and $_.Title -notmatch '\.NET' } |
            Sort-Object Date -Descending | Select-Object -First 1
    if (-not $last) { $last = $h | Where-Object { $_.Title -notmatch 'Defender|Security Intelligence|Antivirus|KB2267602|Edge|Security platform|Sicherheitsplattform' } | Sort-Object Date -Descending | Select-Object -First 1 }
    $fail = @($s.QueryHistory(0, [Math]::Min($n, 30)) | Where-Object { $_.ResultCode -in 4, 5 -and $_.Date -gt (Get-Date).AddDays(-30) })
    @{ last = D $last.Date; title = $last.Title; failed = $fail.Count; failedTitle = ($fail | Select-Object -First 1).Title }
}
T hotfix { Get-HotFix | Where-Object InstalledOn | Sort-Object InstalledOn -Descending | Select-Object -First 1 | ForEach-Object { @{ id = $_.HotFixID; date = D $_.InstalledOn } } }
T pendingReboot {
    $p = @()
    if (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired') { $p += 'Windows Update' }
    if (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending') { $p += 'Windows-Komponenten' }
    if ((Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager').PendingFileRenameOperations) { $p += 'Dateien ersetzen' }
    $p
}
T events {
    $since = (Get-Date).AddDays(-14)
    function C($h) { @(Get-WinEvent -FilterHashtable $h -MaxEvents 2000).Count }
    $apps = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Id = 1000; ProviderName = 'Application Error'; StartTime = $since } -MaxEvents 2000 |
              ForEach-Object { $_.Properties[0].Value } | Group-Object | Sort-Object Count -Descending | Select-Object -First 8 |
              ForEach-Object { @{ app = $_.Name; count = $_.Count } })
    $whea = @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Microsoft-Windows-WHEA-Logger'; StartTime = $since } -MaxEvents 500)
    @{ days = 14
       bugcheck = C @{ LogName = 'System'; ProviderName = 'Microsoft-Windows-WER-SystemErrorReporting'; Id = 1001; StartTime = $since }
       kernelPower = C @{ LogName = 'System'; ProviderName = 'Microsoft-Windows-Kernel-Power'; Id = 41; StartTime = $since }
       unexpected = C @{ LogName = 'System'; Id = 6008; StartTime = $since }
       whea = $whea.Count; wheaFatal = @($whea | Where-Object { $_.Level -le 2 }).Count
       disk = C @{ LogName = 'System'; ProviderName = 'disk', 'Ntfs', 'stornvme', 'storahci', 'volmgr'; Level = 2, 3; StartTime = $since }
       dotnet = C @{ LogName = 'Application'; ProviderName = '.NET Runtime'; Id = 1026; StartTime = $since }
       appCrashes = $apps
       critical = C @{ LogName = 'System'; Level = 1; StartTime = $since }
       errors = C @{ LogName = 'System'; Level = 2; StartTime = $since } }
}
T devices {
    @(Get-CimInstance Win32_PnPEntity -Filter 'ConfigManagerErrorCode<>0' | ForEach-Object { @{ name = $_.Name; code = $_.ConfigManagerErrorCode; cls = $_.PNPClass } })
}
T battery {
    $b = Get-CimInstance Win32_Battery
    if ($b) {
        $d = (Get-CimInstance -Namespace root/wmi -ClassName BatteryStaticData | Select-Object -First 1).DesignedCapacity
        $f = (Get-CimInstance -Namespace root/wmi -ClassName BatteryFullChargedCapacity | Select-Object -First 1).FullChargedCapacity
        $c = (Get-CimInstance -Namespace root/wmi -ClassName BatteryCycleCount | Select-Object -First 1).CycleCount
        @{ charge = $b.EstimatedChargeRemaining; status = $b.BatteryStatus; design = $d; full = $f; cycles = $c }
    }
}
T startup { @(Get-CimInstance Win32_StartupCommand | ForEach-Object { @{ name = $_.Name; location = $_.Location } }) }
T services {
    @(Get-Service WinDefend, mpssvc, EventLog, Dnscache, Dhcp, W32Time, wuauserv, BFE, CryptSvc, Winmgmt |
      ForEach-Object { @{ name = $_.Name; display = $_.DisplayName; status = "$($_.Status)"; start = "$($_.StartType)" } })
}
T power { (powercfg /getactivescheme) -replace '^.*:\s*', '' }

$r | ConvertTo-Json -Depth 6 -Compress
