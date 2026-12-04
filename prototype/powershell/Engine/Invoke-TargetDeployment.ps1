<#
    OpenDeploy per-target worker. Runs inside a runspace on the console machine,
    one per target computer. Self-contained on purpose: it is loaded as script
    text into each runspace, so it can't call the module's private functions.

    Push method (no WinRM, no agent installed):
      1. Check TCP 445 (SMB) is reachable.
      2. Copy ODRunner.exe, ODAgent.ps1, job.json and package files to
         \\TARGET\ADMIN$\OpenDeploy\<RunId>\
      3. Create a temporary service over RPC (sc.exe \\TARGET create ...) and start it.
         The service runs the agent as LocalSystem.
      4. Poll progress.json / results.json over the share.
      5. Delete the service and the folder. If a Reboot step ran, wait for the
         target to restart and resume from the next step.
#>
param(
    [Parameter(Mandatory)] [string]   $Computer,
    [Parameter(Mandatory)] [string]   $RunId,
    [Parameter(Mandatory)] [string]   $JobJson,
    [Parameter(Mandatory)] [string]   $RunnerPath,
    [Parameter(Mandatory)] [string]   $AgentPath,
    [Parameter(Mandatory)] [string[]] $FileSources,
    [Parameter(Mandatory)]            $Sync,
    [Parameter(Mandatory)] [hashtable] $Options
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Add-Type -AssemblyName System.ServiceProcess

$started   = Get-Date
$short     = $RunId.Substring(0, 8)
$svcName   = "ODRunner_$short"
$remoteDir = "\\$Computer\ADMIN$\OpenDeploy\$RunId"
$imagePath = "%SystemRoot%\OpenDeploy\$RunId\ODRunner.exe"
$allSteps  = New-Object System.Collections.ArrayList
$final     = $null
$message   = $null
$reboots   = 0
$rebootRequired = $false

function Set-ODStatus([string] $Text) { $Sync[$Computer] = $Text }

function Test-ODPort([string] $Name, [int] $Port = 445, [int] $TimeoutMs = 3000) {
    $client = New-Object System.Net.Sockets.TcpClient
    try {
        $iar = $client.BeginConnect($Name, $Port, $null, $null)
        if (-not $iar.AsyncWaitHandle.WaitOne($TimeoutMs)) { return $false }
        $client.EndConnect($iar)
        return $true
    } catch { return $false } finally { $client.Close() }
}

function Invoke-ODSc([string[]] $Arguments) {
    $out = & "$env:windir\System32\sc.exe" "\\$Computer" @Arguments 2>&1 | Out-String
    return @{ Code = $LASTEXITCODE; Output = $out.Trim() }
}

function Remove-ODService {
    try {
        $sc = New-Object System.ServiceProcess.ServiceController($svcName, $Computer)
        if ($sc.Status -ne 'Stopped') {
            try { $sc.Stop() } catch { }
            try { $sc.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30)) } catch { }
        }
    } catch { }
    [void](Invoke-ODSc @('delete', $svcName))
}

function Read-ODJson([string] $Path) {
    for ($i = 0; $i -lt 3; $i++) {
        try { return (Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json) }
        catch { Start-Sleep -Milliseconds 500 }
    }
    return $null
}

function Invoke-ODPass([int] $StartAtStep) {
    # Write the job file for this pass
    $job = $JobJson | ConvertFrom-Json
    $job.StartAtStep = $StartAtStep
    foreach ($f in 'results.json', 'progress.json') {
        $p = Join-Path $remoteDir $f
        if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Force }
    }
    ConvertTo-Json -InputObject $job -Depth 20 | Set-Content -LiteralPath (Join-Path $remoteDir 'job.json') -Encoding UTF8

    # Create and start the temporary service
    [void](Invoke-ODSc @('delete', $svcName))   # leftover from an interrupted run
    $create = Invoke-ODSc @('create', $svcName, 'binPath=', $imagePath, 'start=', 'demand', 'DisplayName=', "OpenDeploy Runner $short")
    if ($create.Code -ne 0) { throw "Could not create the runner service (sc.exe exit $($create.Code)): $($create.Output)" }

    $sc = New-Object System.ServiceProcess.ServiceController($svcName, $Computer)
    $sc.Start()
    Set-ODStatus 'Running'

    $deadline = (Get-Date).AddMinutes($Options.TimeoutMinutes)
    $resultsPath  = Join-Path $remoteDir 'results.json'
    $progressPath = Join-Path $remoteDir 'progress.json'
    $stoppedSince = $null
    try {
        while ($true) {
            Start-Sleep -Seconds 3
            if (Test-Path -LiteralPath $resultsPath) {
                $r = Read-ODJson $resultsPath
                if ($r) { return $r }
            }
            if (Test-Path -LiteralPath $progressPath) {
                $pg = Read-ODJson $progressPath
                if ($pg) { Set-ODStatus ("Step {0}/{1}: {2}" -f $pg.Step, $pg.Total, $pg.Name) }
            }
            try { $sc.Refresh(); $status = "$($sc.Status)" } catch { $status = 'Unknown' }
            if ($status -eq 'Stopped') {
                if (-not $stoppedSince) { $stoppedSince = Get-Date }
                elseif (((Get-Date) - $stoppedSince).TotalSeconds -gt 15) {
                    throw 'The runner service stopped without producing results. Check agent.log on the target (use -KeepRemoteFiles).'
                }
            }
            if ((Get-Date) -gt $deadline) {
                throw "Deployment timed out after $($Options.TimeoutMinutes) minute(s)."
            }
        }
    } finally {
        Remove-ODService
    }
}

function Wait-ODRestart {
    Set-ODStatus 'Waiting for restart'
    $downBy = (Get-Date).AddMinutes(5)
    while (Test-ODPort $Computer) {
        if ((Get-Date) -gt $downBy) { throw 'The target was asked to restart but did not go offline within 5 minutes.' }
        Start-Sleep -Seconds 5
    }
    Set-ODStatus 'Restarting'
    $upBy = (Get-Date).AddMinutes($Options.RebootTimeoutMinutes)
    while (-not (Test-ODPort $Computer)) {
        if ((Get-Date) -gt $upBy) { throw "The target did not come back online within $($Options.RebootTimeoutMinutes) minute(s) after restarting." }
        Start-Sleep -Seconds 10
    }
    Set-ODStatus 'Back online; waiting for services'
    Start-Sleep -Seconds 60
}

try {
    Set-ODStatus 'Connecting'
    if (-not (Test-ODPort $Computer)) {
        $final = 'Offline'
        $message = 'Not reachable on TCP 445 (SMB). The computer may be off, or the firewall blocks File and Printer Sharing.'
        return
    }

    # Copy runner, agent and package files
    Set-ODStatus 'Copying files'
    try {
        New-Item -ItemType Directory -Path $remoteDir -Force | Out-Null
    } catch {
        throw "Cannot write to \\$Computer\ADMIN$ ($($_.Exception.Message)). The account running OpenDeploy needs local admin rights on the target. For non-domain machines, LocalAccountTokenFilterPolicy must be set to 1."
    }
    Copy-Item -LiteralPath $RunnerPath -Destination $remoteDir -Force
    Copy-Item -LiteralPath $AgentPath  -Destination $remoteDir -Force
    for ($i = 0; $i -lt $FileSources.Count; $i++) {
        $dest = Join-Path $remoteDir "files\$i"
        New-Item -ItemType Directory -Path $dest -Force | Out-Null
        if ($FileSources[$i] -and (Test-Path -LiteralPath $FileSources[$i])) {
            Get-ChildItem -LiteralPath $FileSources[$i] -Force | Copy-Item -Destination $dest -Recurse -Force
        }
    }

    $startAt = 0
    while ($true) {
        $r = Invoke-ODPass $startAt
        foreach ($s in @($r.Steps)) { if ($s) { [void]$allSteps.Add($s) } }
        if ($r.RebootRequired) { $rebootRequired = $true }

        if ($r.Status -eq 'RebootPending') {
            $reboots++
            if ($reboots -gt $Options.MaxReboots) { throw "Exceeded the maximum of $($Options.MaxReboots) restart(s) in one deployment." }
            Wait-ODRestart
            $startAt = [int]$r.NextStep
            continue
        }
        $final = $r.Status
        $message = $r.Error
        break
    }
} catch {
    $final = 'Failed'
    $message = $_.Exception.Message
} finally {
    if ($final -ne 'Offline' -and -not $Options.KeepRemoteFiles) {
        Set-ODStatus 'Cleaning up'
        for ($i = 0; $i -lt 5; $i++) {
            try {
                if (Test-Path -LiteralPath $remoteDir) { Remove-Item -LiteralPath $remoteDir -Recurse -Force }
                break
            } catch { Start-Sleep -Seconds 3 }
        }
    }
    Set-ODStatus "Done: $final"
    $ended = Get-Date
    [pscustomobject]@{
        PSTypeName      = 'OpenDeploy.TargetResult'
        Computer        = $Computer
        Status          = $final
        Message         = $message
        RebootRequired  = $rebootRequired
        StartTime       = $started.ToString('o')
        EndTime         = $ended.ToString('o')
        DurationSeconds = [Math]::Round(($ended - $started).TotalSeconds, 0)
        Steps           = @($allSteps)
    }
}
