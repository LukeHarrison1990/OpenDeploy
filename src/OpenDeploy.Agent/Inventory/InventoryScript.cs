namespace OpenDeploy.Agent.Inventory;

/// <summary>
/// The part of a scan that comes from Windows Management Instrumentation (CIM), done in
/// one Windows PowerShell run because CIM isn't available to a small native program.
/// It prints one JSON object; each part is in its own try so one failure loses only that
/// part. Dates are written as ISO 8601 text, so they don't depend on the computer's locale.
/// </summary>
internal static class InventoryScript
{
    /// <summary>The script, asking only for the parts whose names are listed.</summary>
    public static string For(IEnumerable<string> parts) =>
        "$want = @(" + string.Join(",", parts.Select(p => "'" + p + "'")) + ")\n" + Body;

    private const string Body = """
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false
        $out = [ordered]@{ errors = @() }
        function Iso($d) { if ($d -is [datetime] -and $d.Year -gt 1601) { $d.ToString('o') } else { $null } }
        function Part($name, [scriptblock]$block) {
            if ($want -notcontains $name) { return }
            try { & $block } catch { $script:out.errors += "${name}: $($_.Exception.Message)" }
        }

        Part 'System' {
            $cs = Get-CimInstance Win32_ComputerSystem
            $bios = Get-CimInstance Win32_BIOS
            $os = Get-CimInstance Win32_OperatingSystem
            $cpus = @(Get-CimInstance Win32_Processor)
            $user = $cs.UserName
            if (-not $user) {
                # No one at the console: whoever is signed in over Remote Desktop.
                $owner = Get-CimInstance Win32_Process -Filter "Name='explorer.exe'" | Select-Object -First 1 |
                    Invoke-CimMethod -MethodName GetOwner
                if ($owner -and $owner.User) { $user = "$($owner.Domain)\$($owner.User)" }
            }
            $chassis = @()
            try { $chassis = @((Get-CimInstance Win32_SystemEnclosure | Select-Object -First 1).ChassisTypes | ForEach-Object { [int]$_ }) } catch { }
            $out.system = [ordered]@{
                manufacturer = $cs.Manufacturer
                model = $cs.Model
                serial = $bios.SerialNumber
                biosVersion = $bios.SMBIOSBIOSVersion
                biosDate = Iso $bios.ReleaseDate
                processor = if ($cpus.Count) { $cpus[0].Name } else { $null }
                cores = ($cpus | Measure-Object NumberOfCores -Sum).Sum
                logical = ($cpus | Measure-Object NumberOfLogicalProcessors -Sum).Sum
                memory = $cs.TotalPhysicalMemory
                domain = if ($cs.PartOfDomain) { $cs.Domain } else { $cs.Workgroup }
                partOfDomain = $cs.PartOfDomain
                user = $user
                lastBoot = Iso $os.LastBootUpTime
                installDate = Iso $os.InstallDate
                chassis = $chassis
            }
        }

        Part 'Updates' {
            $out.hotfixes = @(Get-HotFix | ForEach-Object {
                $when = $null
                try { $when = Iso $_.InstalledOn } catch { }
                [ordered]@{ id = $_.HotFixID; description = $_.Description; installed = $when }
            })
        }

        Part 'Disks' {
            # Windows editions without BitLocker have no such namespace: nothing to report, not a failure.
            try {
                $out.bitlocker = @(Get-CimInstance -Namespace 'root/cimv2/Security/MicrosoftVolumeEncryption' -ClassName Win32_EncryptableVolume |
                    Where-Object { $_.DriveLetter } |
                    ForEach-Object { [ordered]@{ drive = $_.DriveLetter; protection = [int]$_.ProtectionStatus } })
            } catch { }
        }

        Part 'Services' {
            $out.services = @(Get-CimInstance Win32_Service | ForEach-Object {
                [ordered]@{ name = $_.Name; display = $_.DisplayName; state = $_.State; start = $_.StartMode; account = $_.StartName }
            })
        }

        Part 'Security' {
            $sec = [ordered]@{}
            try {
                $tpm = Get-CimInstance -Namespace 'root/cimv2/Security/MicrosoftTpm' -ClassName Win32_Tpm
                $sec.tpm = [bool]$tpm
                if ($tpm -and $tpm.SpecVersion) { $sec.tpmVersion = ($tpm.SpecVersion -split ',')[0].Trim() }
            } catch { $sec.tpm = $false }
            $av = $null
            try { $av = Get-MpComputerStatus } catch { }
            if ($av) {
                $sec.avName = 'Microsoft Defender Antivirus'
                $sec.avEnabled = [bool]$av.AntivirusEnabled
                $sec.realTime = [bool]$av.RealTimeProtectionEnabled
                $sec.signatures = $av.AntivirusSignatureVersion
                $sec.avUpdated = Iso $av.AntivirusSignatureLastUpdated
            }
            if (-not $av -or -not $av.AntivirusEnabled) {
                # Another antivirus product registered with Windows Security (workstations only).
                try {
                    $other = @(Get-CimInstance -Namespace 'root/SecurityCenter2' -ClassName AntiVirusProduct |
                        Where-Object { $_.displayName -notlike '*Defender*' }) | Select-Object -First 1
                    if ($other) {
                        $state = [int]$other.productState
                        $sec.avName = $other.displayName
                        $sec.avEnabled = (($state -shr 8) -band 0x10) -ne 0
                        $sec.realTime = $sec.avEnabled
                    }
                } catch { }
            }
            try { $sec.firewall = -not @(Get-NetFirewallProfile | Where-Object { -not $_.Enabled }).Count } catch { }
            $out.security = $sec
        }

        Part 'Users' {
            $sid = New-Object System.Security.Principal.SecurityIdentifier 'S-1-5-32-544'
            $group = $sid.Translate([System.Security.Principal.NTAccount]).Value.Split('\')[-1]
            $adsi = [ADSI]"WinNT://$env:COMPUTERNAME/$group,group"
            $out.admins = @($adsi.psbase.Invoke('Members') | ForEach-Object {
                $path = ([ADSI]$_).InvokeGet('AdsPath') -replace '^WinNT://', ''
                $bits = $path.Split('/')
                if ($bits.Count -ge 2) { $bits[-2] + '\' + $bits[-1] } else { $path }
            })
        }

        Part 'Printers' {
            $out.printers = @(Get-CimInstance Win32_Printer | ForEach-Object {
                [ordered]@{ name = $_.Name; driver = $_.DriverName; port = $_.PortName; default = [bool]$_.Default }
            })
            $out.shares = @(Get-CimInstance Win32_Share -Filter 'Type = 0' | ForEach-Object {
                [ordered]@{ name = $_.Name; path = $_.Path; description = $_.Description }
            })
        }

        # Plain ASCII (other characters as \u escapes), so the output reads the same whatever the console's code page.
        $json = $out | ConvertTo-Json -Depth 5 -Compress
        [regex]::Replace($json, '[^\x00-\x7F]', { param($m) '\u{0:x4}' -f [int][char]$m.Value })
        """;

    /// <summary>Runs a custom PowerShell scanner: each object the script outputs becomes a row of text values.</summary>
    public static string Custom(string script) =>
        "$ErrorActionPreference = 'Stop'\n$ProgressPreference = 'SilentlyContinue'\n" +
        "[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false\n" +
        "$rows = @(& {\n" + script + "\n} | ForEach-Object {\n" +
        "  $o = [ordered]@{}\n" +
        "  if ($_ -is [string] -or $_ -is [ValueType]) { $o['Value'] = [string]$_ }\n" +
        "  else { foreach ($p in $_.PSObject.Properties) { $o[$p.Name] = if ($null -eq $p.Value) { $null } else { [string]$p.Value } } }\n" +
        "  $o\n})\n" +
        "$json = ConvertTo-Json -InputObject $rows -Depth 3 -Compress\n" +
        "[regex]::Replace($json, '[^\\x00-\\x7F]', { param($m) '\\u{0:x4}' -f [int][char]$m.Value })";
}
