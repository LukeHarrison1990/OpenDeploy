<#
    OpenDeploy target-side agent.

    Copied to \\TARGET\ADMIN$\OpenDeploy\<RunId>\ by the console and started by
    ODRunner.exe (a temporary Windows service), so it runs as LocalSystem.
    It reads job.json, evaluates conditions, runs the steps and writes
    results.json. Written for Windows PowerShell 5.1, which is on every
    supported Windows version, so nothing has to be installed on targets.
#>
param(
    [Parameter(Mandatory)] [string] $JobDir
)

$ErrorActionPreference = 'Stop'
$ProgressPreference    = 'SilentlyContinue'

$JobFile      = Join-Path $JobDir 'job.json'
$ResultsFile  = Join-Path $JobDir 'results.json'
$ProgressFile = Join-Path $JobDir 'progress.json'
$LogFile      = Join-Path $JobDir 'agent.log'
$MaxOutput    = 4000

function Write-ODLog([string] $Message) {
    $line = '{0:yyyy-MM-dd HH:mm:ss}  {1}' -f (Get-Date), $Message
    try { Add-Content -LiteralPath $LogFile -Value $line -Encoding UTF8 } catch { }
}

function Write-ODJsonAtomic([string] $Path, $Object) {
    $tmp = "$Path.tmp"
    ConvertTo-Json -InputObject $Object -Depth 10 | Set-Content -LiteralPath $tmp -Encoding UTF8
    if (Test-Path -LiteralPath $Path) { Remove-Item -LiteralPath $Path -Force }
    Move-Item -LiteralPath $tmp -Destination $Path
}

function Get-ODTail([string] $Text) {
    if (-not $Text) { return '' }
    $Text = $Text.Trim()
    if ($Text.Length -le $MaxOutput) { return $Text }
    return '...' + $Text.Substring($Text.Length - $MaxOutput)
}

function Get-ODProp($Object, [string] $Name, $Default = $null) {
    if ($null -eq $Object) { return $Default }
    $p = $Object.PSObject.Properties[$Name]
    if ($null -eq $p -or $null -eq $p.Value -or "$($p.Value)" -eq '') { return $Default }
    return $p.Value
}

# ---------------------------------------------------------------- versions --

function ConvertTo-ODVersionParts([string] $Text) {
    if (-not $Text) { return @() }
    $parts = [regex]::Matches($Text, '\d+') | Select-Object -First 4 | ForEach-Object {
        $v = 0L
        if ([long]::TryParse($_.Value, [ref] $v)) { $v } else { [long]::MaxValue }
    }
    return @($parts)
}

# Returns -1 if A < B, 0 if equal, 1 if A > B
function Compare-ODVersion([string] $A, [string] $B) {
    $pa = ConvertTo-ODVersionParts $A
    $pb = ConvertTo-ODVersionParts $B
    $n = [Math]::Max($pa.Count, $pb.Count)
    for ($i = 0; $i -lt $n; $i++) {
        $x = if ($i -lt $pa.Count) { $pa[$i] } else { 0 }
        $y = if ($i -lt $pb.Count) { $pb[$i] } else { 0 }
        if ($x -lt $y) { return -1 }
        if ($x -gt $y) { return 1 }
    }
    return 0
}

# -------------------------------------------------------------- inventory --

function Get-ODInstalledApps {
    $roots = @(
        'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall',
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall'
    )
    foreach ($root in $roots) {
        if (-not (Test-Path $root)) { continue }
        foreach ($key in Get-ChildItem -Path $root -ErrorAction SilentlyContinue) {
            try { $p = Get-ItemProperty -LiteralPath $key.PSPath -ErrorAction Stop } catch { continue }
            $name = Get-ODProp $p 'DisplayName'
            if (-not $name) { continue }
            [pscustomobject]@{
                KeyName              = $key.PSChildName
                DisplayName          = $name
                DisplayVersion       = Get-ODProp $p 'DisplayVersion' ''
                UninstallString      = Get-ODProp $p 'UninstallString'
                QuietUninstallString = Get-ODProp $p 'QuietUninstallString'
                WindowsInstaller     = (Get-ODProp $p 'WindowsInstaller' 0) -eq 1
            }
        }
    }
}

function Get-ODArchitecture {
    $a = $env:PROCESSOR_ARCHITEW6432
    if (-not $a) { $a = $env:PROCESSOR_ARCHITECTURE }
    switch ($a) {
        'AMD64' { 'x64' }
        'ARM64' { 'arm64' }
        default { 'x86' }
    }
}

function Convert-ODRegistryPath([string] $Path) {
    $Path = $Path -replace '^HKEY_LOCAL_MACHINE\\', 'HKLM:\' -replace '^HKLM\\', 'HKLM:\'
    $Path = $Path -replace '^HKEY_USERS\\', 'Registry::HKEY_USERS\' -replace '^HKU\\', 'Registry::HKEY_USERS\'
    $Path = $Path -replace '^HKEY_CLASSES_ROOT\\', 'Registry::HKEY_CLASSES_ROOT\' -replace '^HKCR\\', 'Registry::HKEY_CLASSES_ROOT\'
    return $Path
}

# ------------------------------------------------------------- conditions --

function Test-ODCondition($Condition) {
    $type = Get-ODProp $Condition 'Type'
    try {
        switch ($type) {
            'Architecture' {
                $want = @(Get-ODProp $Condition 'Value' @())
                $have = Get-ODArchitecture
                $ok = @($want | Where-Object { $_ -eq $have }).Count -gt 0
                return @{ Passed = $ok; Detail = "Architecture is $have (wanted $($want -join ', '))" }
            }
            'OS' {
                $os = Get-CimInstance -ClassName Win32_OperatingSystem
                $details = @("OS $($os.Caption) $($os.Version)")
                $ok = $true
                $min = Get-ODProp $Condition 'MinVersion'
                $max = Get-ODProp $Condition 'MaxVersion'
                if ($min -and (Compare-ODVersion $os.Version $min) -lt 0) { $ok = $false; $details += "below minimum $min" }
                if ($max -and (Compare-ODVersion $os.Version $max) -gt 0) { $ok = $false; $details += "above maximum $max" }
                $types = @(Get-ODProp $Condition 'ProductType' @())
                if ($types.Count -gt 0) {
                    $pt = switch ([int]$os.ProductType) { 1 { 'Workstation' } 2 { 'DomainController' } default { 'Server' } }
                    if (@($types | Where-Object { $_ -eq $pt }).Count -eq 0) { $ok = $false; $details += "product type $pt not in $($types -join ', ')" }
                }
                $like = Get-ODProp $Condition 'NameLike'
                if ($like -and $os.Caption -notlike $like) { $ok = $false; $details += "name does not match '$like'" }
                return @{ Passed = $ok; Detail = ($details -join '; ') }
            }
            'LoggedOnUser' {
                $state = Get-ODProp $Condition 'State' 'NotLoggedOn'
                $sessions = @(Get-CimInstance -ClassName Win32_Process -Filter "Name='explorer.exe'")
                $loggedOn = $sessions.Count -gt 0
                $ok = if ($state -eq 'LoggedOn') { $loggedOn } else { -not $loggedOn }
                return @{ Passed = $ok; Detail = "User logged on: $loggedOn (wanted $state)" }
            }
            'File' {
                $path  = [Environment]::ExpandEnvironmentVariables((Get-ODProp $Condition 'Path'))
                $state = Get-ODProp $Condition 'State' 'Exists'
                $exists = Test-Path -LiteralPath $path
                switch ($state) {
                    'Exists'    { return @{ Passed = $exists;       Detail = "File $path exists: $exists" } }
                    'NotExists' { return @{ Passed = (-not $exists); Detail = "File $path exists: $exists" } }
                    default {
                        $want = Get-ODProp $Condition 'Version'
                        if (-not $exists) {
                            # A missing file counts as "older" so installs still happen on clean machines.
                            return @{ Passed = ($state -eq 'VersionLessThan'); Detail = "File $path not found" }
                        }
                        $vi = (Get-Item -LiteralPath $path).VersionInfo
                        $have = '{0}.{1}.{2}.{3}' -f $vi.FileMajorPart, $vi.FileMinorPart, $vi.FileBuildPart, $vi.FilePrivatePart
                        $cmp = Compare-ODVersion $have $want
                        $ok = if ($state -eq 'VersionLessThan') { $cmp -lt 0 } else { $cmp -ge 0 }
                        return @{ Passed = $ok; Detail = "File version $have vs $want ($state)" }
                    }
                }
            }
            'Registry' {
                $path  = Convert-ODRegistryPath (Get-ODProp $Condition 'Path')
                $name  = Get-ODProp $Condition 'ValueName'
                $state = Get-ODProp $Condition 'State' 'Exists'
                $want  = Get-ODProp $Condition 'Value'
                $keyExists = Test-Path -LiteralPath $path
                $value = $null; $valueExists = $false
                if ($keyExists -and $name) {
                    $item = Get-ItemProperty -LiteralPath $path -ErrorAction SilentlyContinue
                    if ($item -and $item.PSObject.Properties[$name]) { $valueExists = $true; $value = $item.$name }
                }
                $exists = if ($name) { $valueExists } else { $keyExists }
                $label = if ($name) { "$path\$name" } else { $path }
                switch ($state) {
                    'Exists'          { $ok = $exists }
                    'NotExists'       { $ok = -not $exists }
                    'Equals'          { $ok = $exists -and ("$value" -eq "$want") }
                    'NotEquals'       { $ok = -not ($exists -and ("$value" -eq "$want")) }
                    'VersionLessThan' { $ok = (-not $exists) -or ((Compare-ODVersion "$value" "$want") -lt 0) }
                    'VersionAtLeast'  { $ok = $exists -and ((Compare-ODVersion "$value" "$want") -ge 0) }
                    default { throw "Unknown Registry state '$state'" }
                }
                return @{ Passed = $ok; Detail = "Registry $label = '$value' (exists: $exists, wanted $state $want)" }
            }
            'Application' {
                $patterns = @(Get-ODProp $Condition 'Name')     # one wildcard pattern or a list
                $pattern = $patterns -join "' or '"
                $state   = Get-ODProp $Condition 'State' 'Installed'
                $want    = Get-ODProp $Condition 'Version'
                $apps = @(Get-ODInstalledApps | Where-Object {
                    $n = $_.DisplayName
                    @($patterns | Where-Object { $n -like $_ }).Count -gt 0
                })
                $installed = $apps.Count -gt 0
                $newest = $null
                foreach ($a in $apps) {
                    if ($null -eq $newest -or (Compare-ODVersion $a.DisplayVersion $newest) -gt 0) { $newest = $a.DisplayVersion }
                }
                $older = $installed -and $want -and ((Compare-ODVersion $newest $want) -lt 0)
                switch ($state) {
                    'Installed'           { $ok = $installed }
                    'NotInstalled'        { $ok = -not $installed }
                    'OlderThan'           { $ok = $older }
                    'NotInstalledOrOlder' { $ok = (-not $installed) -or $older }
                    'AtLeast'             { $ok = $installed -and ((Compare-ODVersion $newest $want) -ge 0) }
                    default { throw "Unknown Application state '$state'" }
                }
                $found = if ($installed) { "found '$($apps[0].DisplayName)' $newest" } else { 'not installed' }
                return @{ Passed = $ok; Detail = "Application '$pattern' $found (wanted $state $want)" }
            }
            'PowerShell' {
                $script = Get-ODProp $Condition 'Script'
                $result = & ([scriptblock]::Create($script))
                $last = @($result) | Select-Object -Last 1
                $ok = [bool]$last
                return @{ Passed = $ok; Detail = "PowerShell condition returned '$last'" }
            }
            default { throw "Unknown condition type '$type'" }
        }
    } catch {
        return @{ Passed = $false; Detail = "Condition '$type' error: $($_.Exception.Message)" }
    }
}

function Test-ODConditionSet($Conditions) {
    foreach ($c in @($Conditions)) {
        if ($null -eq $c) { continue }
        $r = Test-ODCondition $c
        Write-ODLog "  condition: $($r.Detail) -> $($r.Passed)"
        if (-not $r.Passed) { return $r }
    }
    return @{ Passed = $true; Detail = 'All conditions met' }
}

# -------------------------------------------------------------- processes --

function Invoke-ODProcess {
    param(
        [string] $FilePath,
        [string] $Arguments,
        [string] $WorkingDirectory,
        [int]    $TimeoutMinutes
    )
    Write-ODLog "  run: `"$FilePath`" $Arguments"
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $FilePath
    $psi.Arguments = $Arguments
    $psi.WorkingDirectory = $WorkingDirectory
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true

    $p = [System.Diagnostics.Process]::Start($psi)
    $outTask = $p.StandardOutput.ReadToEndAsync()
    $errTask = $p.StandardError.ReadToEndAsync()

    $timedOut = -not $p.WaitForExit([int]([Math]::Min([int]::MaxValue, $TimeoutMinutes * 60000L)))
    if ($timedOut) {
        try { $p.Kill() } catch { }
        Write-ODLog "  timed out after $TimeoutMinutes minutes"
    }
    # Child processes can inherit the pipes and keep them open; don't wait forever.
    $out = ''
    if ($outTask.Wait(5000)) { $out += $outTask.Result }
    if ($errTask.Wait(5000)) { $out += $errTask.Result }

    $code = if ($timedOut) { -1 } else { $p.ExitCode }
    Write-ODLog "  exit code: $code"
    return @{ ExitCode = $code; Output = $out; TimedOut = $timedOut }
}

function Split-ODCommandLine([string] $CommandLine) {
    $CommandLine = $CommandLine.Trim()
    if ($CommandLine.StartsWith('"')) {
        $end = $CommandLine.IndexOf('"', 1)
        if ($end -lt 0) { return @($CommandLine.Trim('"'), '') }
        return @($CommandLine.Substring(1, $end - 1), $CommandLine.Substring($end + 1).Trim())
    }
    $m = [regex]::Match($CommandLine, '^(.+?\.exe)(\s+(.*))?$', 'IgnoreCase')
    if ($m.Success) { return @($m.Groups[1].Value, $m.Groups[3].Value) }
    return @($CommandLine, '')
}

# ------------------------------------------------------------------ steps --

function Invoke-ODStep($Step, [string] $FilesRoot, [int] $TimeoutMinutes) {
    $type = Get-ODProp $Step 'Type'
    $params = Get-ODProp $Step 'Parameters' ''
    $sys32 = Join-Path $env:windir 'System32'

    switch ($type) {
        'Install' {
            $file = Join-Path $FilesRoot (Get-ODProp $Step 'File')
            if (-not (Test-Path -LiteralPath $file)) { throw "Install file not found on target: $file" }
            $ext = [IO.Path]::GetExtension($file).ToLowerInvariant()
            switch ($ext) {
                '.msi' {
                    $log = Join-Path $JobDir ("msi-step{0}.log" -f $Step.Index)
                    $r = Invoke-ODProcess "$sys32\msiexec.exe" "/i `"$file`" /qn /norestart /l*v `"$log`" $params" $FilesRoot $TimeoutMinutes
                    if ($r.ExitCode -ne 0 -and (Test-Path $log)) {
                        $tail = Get-Content -LiteralPath $log -Tail 40 -ErrorAction SilentlyContinue
                        $r.Output += "`n--- MSI log (last 40 lines) ---`n" + ($tail -join "`n")
                    }
                    return $r
                }
                '.msp' {
                    $log = Join-Path $JobDir ("msp-step{0}.log" -f $Step.Index)
                    return Invoke-ODProcess "$sys32\msiexec.exe" "/p `"$file`" /qn /norestart /l*v `"$log`" $params" $FilesRoot $TimeoutMinutes
                }
                '.msu' {
                    return Invoke-ODProcess "$sys32\wusa.exe" "`"$file`" /quiet /norestart $params" $FilesRoot $TimeoutMinutes
                }
                '.ps1' {
                    return Invoke-ODProcess "$sys32\WindowsPowerShell\v1.0\powershell.exe" "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$file`" $params" $FilesRoot $TimeoutMinutes
                }
                { $_ -in '.bat', '.cmd' } {
                    return Invoke-ODProcess "$sys32\cmd.exe" "/c `"`"$file`" $params`"" $FilesRoot $TimeoutMinutes
                }
                default {
                    return Invoke-ODProcess $file $params $FilesRoot $TimeoutMinutes
                }
            }
        }
        'Command' {
            $cmdFile = Join-Path $JobDir ("step{0}.cmd" -f $Step.Index)
            $body = "@echo off`r`ncd /d `"$FilesRoot`"`r`n" + (Get-ODProp $Step 'Command')
            [IO.File]::WriteAllText($cmdFile, $body, [Text.Encoding]::Default)
            return Invoke-ODProcess "$sys32\cmd.exe" "/c `"$cmdFile`"" $FilesRoot $TimeoutMinutes
        }
        'PowerShell' {
            $psFile = Join-Path $JobDir ("step{0}.ps1" -f $Step.Index)
            $body = "Set-Location -LiteralPath '$($FilesRoot -replace "'", "''")'`r`n" + (Get-ODProp $Step 'Script')
            [IO.File]::WriteAllText($psFile, $body, (New-Object Text.UTF8Encoding $true))
            return Invoke-ODProcess "$sys32\WindowsPowerShell\v1.0\powershell.exe" "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$psFile`"" $FilesRoot $TimeoutMinutes
        }
        'FileCopy' {
            $src  = Join-Path $FilesRoot (Get-ODProp $Step 'Source')
            $dest = [Environment]::ExpandEnvironmentVariables((Get-ODProp $Step 'Destination'))
            if (-not (Test-Path -LiteralPath $dest)) { New-Item -ItemType Directory -Path $dest -Force | Out-Null }
            $items = @(Get-Item -Path $src)
            if ($items.Count -eq 0) { throw "Nothing matched $src" }
            foreach ($i in $items) { Copy-Item -LiteralPath $i.FullName -Destination $dest -Recurse -Force }
            return @{ ExitCode = 0; Output = "Copied $($items.Count) item(s) to $dest"; TimedOut = $false }
        }
        'Uninstall' {
            $patterns = @(Get-ODProp $Step 'Application')
            $pattern = $patterns -join "' or '"
            $apps = @(Get-ODInstalledApps | Where-Object {
                $n = $_.DisplayName
                @($patterns | Where-Object { $n -like $_ }).Count -gt 0
            })
            if ($apps.Count -eq 0) {
                return @{ ExitCode = 0; Output = "No installed application matches '$pattern'; nothing to do."; TimedOut = $false }
            }
            $out = ''; $code = 0
            foreach ($a in $apps) {
                $out += "Uninstalling $($a.DisplayName) $($a.DisplayVersion)`n"
                if ($a.KeyName -match '^\{[0-9A-Fa-f-]{36}\}$' -and ($a.WindowsInstaller -or "$($a.UninstallString)" -match 'msiexec')) {
                    $r = Invoke-ODProcess "$sys32\msiexec.exe" "/x $($a.KeyName) /qn /norestart $params" $FilesRoot $TimeoutMinutes
                } elseif ($a.QuietUninstallString) {
                    $parts = Split-ODCommandLine $a.QuietUninstallString
                    $r = Invoke-ODProcess $parts[0] ("$($parts[1]) $params".Trim()) $FilesRoot $TimeoutMinutes
                } elseif ($a.UninstallString) {
                    if (-not $params) { $out += "  Warning: no QuietUninstallString and no Parameters given; the uninstaller may wait for input.`n" }
                    $parts = Split-ODCommandLine $a.UninstallString
                    $r = Invoke-ODProcess $parts[0] ("$($parts[1]) $params".Trim()) $FilesRoot $TimeoutMinutes
                } else {
                    $out += "  No uninstall command registered; skipped.`n"; continue
                }
                $out += $r.Output
                if ($r.ExitCode -ne 0) { $code = $r.ExitCode }
                if ($r.TimedOut) { return @{ ExitCode = -1; Output = $out; TimedOut = $true } }
            }
            return @{ ExitCode = $code; Output = $out; TimedOut = $false }
        }
        'Sleep' {
            $s = [int](Get-ODProp $Step 'Seconds' 10)
            Start-Sleep -Seconds $s
            return @{ ExitCode = 0; Output = "Slept $s seconds"; TimedOut = $false }
        }
        'Message' {
            $msg = "$sys32\msg.exe"
            $text = Get-ODProp $Step 'Text' ''
            $secs = [int](Get-ODProp $Step 'Seconds' 60)
            if (-not (Test-Path $msg)) {
                return @{ ExitCode = 0; Output = 'msg.exe is not available on this edition of Windows; message not shown.'; TimedOut = $false }
            }
            $r = Invoke-ODProcess $msg "* /TIME:$secs `"$($text -replace '"', "'")`"" $FilesRoot 2
            $r.ExitCode = 0   # msg.exe fails harmlessly when nobody is logged on
            return $r
        }
        default { throw "Unknown step type '$type'" }
    }
}

# ------------------------------------------------------------------- main --

$results = [ordered]@{
    Computer       = $env:COMPUTERNAME
    Status         = 'Running'
    StartTime      = (Get-Date).ToString('o')
    EndTime        = $null
    RebootRequired = $false
    NextStep       = $null
    Error          = $null
    Steps          = @()
}

try {
    Write-ODLog "Agent started on $env:COMPUTERNAME as $([Security.Principal.WindowsIdentity]::GetCurrent().Name)"
    $job = Get-Content -LiteralPath $JobFile -Raw -Encoding UTF8 | ConvertFrom-Json
    $steps = @($job.Steps)
    $startAt = [int](Get-ODProp $job 'StartAtStep' 0)
    $defaultTimeout = [int](Get-ODProp $job 'StepTimeoutMinutes' 60)
    Write-ODLog "Package '$($job.PackageName)' $($job.PackageVersion), $($steps.Count) step(s), starting at step $($startAt + 1)"

    if ($startAt -eq 0) {
        $pc = Test-ODConditionSet $job.Conditions
        if (-not $pc.Passed) {
            $results.Status = 'Skipped'
            $results.Error = "Package conditions not met: $($pc.Detail)"
            Write-ODLog $results.Error
            return
        }
    }

    $anyFailed = $false
    for ($i = $startAt; $i -lt $steps.Count; $i++) {
        $step = $steps[$i]
        $name = Get-ODProp $step 'Name' (Get-ODProp $step 'Type')
        $type = Get-ODProp $step 'Type'
        Write-ODLog "Step $($i + 1)/$($steps.Count): $name [$type]"
        Write-ODJsonAtomic $ProgressFile @{ Step = $i + 1; Total = $steps.Count; Name = $name }

        $sr = [ordered]@{
            Index = $i; Name = $name; Type = $type; Status = 'Running'
            ExitCode = $null; Message = $null; Output = $null
            StartTime = (Get-Date).ToString('o'); DurationSeconds = 0
        }
        $sw = [Diagnostics.Stopwatch]::StartNew()

        $cr = Test-ODConditionSet (Get-ODProp $step 'Conditions' @())
        if (-not $cr.Passed) {
            $sr.Status = 'Skipped'; $sr.Message = $cr.Detail
            $results.Steps += [pscustomobject]$sr
            continue
        }

        if ($type -eq 'Reboot') {
            $sr.Status = 'Success'; $sr.Message = 'Restarting target'
            $results.Steps += [pscustomobject]$sr
            if ($i -lt $steps.Count - 1) {
                $results.Status = 'RebootPending'
                $results.NextStep = $i + 1
            }
            $wait = [int](Get-ODProp $step 'DelaySeconds' 15)
            Write-ODLog "Scheduling restart in $wait seconds"
            & "$env:windir\System32\shutdown.exe" /r /t $wait /c "OpenDeploy: restarting to continue software deployment" /d p:4:1 | Out-Null
            break
        }

        $filesRoot = Join-Path $JobDir (Get-ODProp $step 'FilesRoot' 'files')
        $timeout = [int](Get-ODProp $step 'TimeoutMinutes' $defaultTimeout)
        $successCodes = @(Get-ODProp $step 'SuccessCodes' @(0, 3010, 1641)) | ForEach-Object { [long]$_ }

        try {
            $r = Invoke-ODStep $step $filesRoot $timeout
            $sr.ExitCode = $r.ExitCode
            $sr.Output = Get-ODTail $r.Output
            if ($r.TimedOut) {
                $sr.Status = 'Failed'; $sr.Message = "Timed out after $timeout minute(s)"
            } elseif ($successCodes -contains [long]$r.ExitCode) {
                $sr.Status = 'Success'
                if ($r.ExitCode -in 3010, 1641) { $results.RebootRequired = $true; $sr.Message = 'Succeeded; reboot required' }
            } else {
                $sr.Status = 'Failed'; $sr.Message = "Exit code $($r.ExitCode) is not a success code ($($successCodes -join ', '))"
            }
        } catch {
            $sr.Status = 'Failed'; $sr.Message = $_.Exception.Message
            Write-ODLog "  error: $($_.Exception.Message)"
        }
        $sr.DurationSeconds = [Math]::Round($sw.Elapsed.TotalSeconds, 1)
        $results.Steps += [pscustomobject]$sr

        if ($sr.Status -eq 'Failed') {
            $anyFailed = $true
            if ((Get-ODProp $step 'ErrorMode' 'Stop') -eq 'Stop') {
                $results.Status = 'Failed'
                $results.Error = "Step $($i + 1) '$name' failed: $($sr.Message)"
                break
            }
        }
    }

    if ($results.Status -eq 'Running') {
        $results.Status = if ($anyFailed) { 'Warning' } else { 'Success' }
    }
} catch {
    $results.Status = 'Failed'
    $results.Error = "Agent error: $($_.Exception.Message)"
    Write-ODLog $results.Error
} finally {
    $results.EndTime = (Get-Date).ToString('o')
    Write-ODLog "Finished with status $($results.Status)"
    Write-ODJsonAtomic $ResultsFile $results
}
