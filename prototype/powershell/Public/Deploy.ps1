# Targeting, deployment and deployment history.

function Resolve-ODTarget {
    <#
    .SYNOPSIS
        Builds a list of target computers from names, a text file and/or Active Directory.
        AD lookups use ADSI, so RSAT is not needed (the console must be domain-joined).
    .EXAMPLE
        Resolve-ODTarget -ADSearchBase 'OU=Workstations,DC=contoso,DC=com'
    .EXAMPLE
        Resolve-ODTarget -ADGroup 'Finance PCs' -ADFilter '(name=FIN-*)'
    #>
    [CmdletBinding()]
    param(
        [string[]] $ComputerName,
        [string]   $TargetFile,
        [string]   $ADSearchBase,
        [string]   $ADGroup,
        [string]   $ADFilter,
        [switch]   $IncludeDisabled
    )
    $set = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)

    foreach ($c in $ComputerName) { if ($c -and $c.Trim()) { [void]$set.Add($c.Trim()) } }

    if ($TargetFile) {
        foreach ($line in Get-Content -LiteralPath $TargetFile) {
            $t = ($line -split '[,;\t]')[0].Trim()
            if ($t -and -not $t.StartsWith('#') -and $t -notin 'Name', 'ComputerName') { [void]$set.Add($t) }
        }
    }

    if ($ADSearchBase -or $ADGroup -or $ADFilter) {
        $filter = '(objectCategory=computer)'
        if (-not $IncludeDisabled) { $filter += '(!(userAccountControl:1.2.840.113556.1.4.803:=2))' }
        if ($ADGroup) {
            $g = ConvertTo-ODLdapValue $ADGroup
            $gs = New-Object System.DirectoryServices.DirectorySearcher([adsi]'', "(&(objectCategory=group)(|(sAMAccountName=$g)(cn=$g)(distinguishedName=$g)))")
            $group = $gs.FindOne()
            if (-not $group) { throw "AD group '$ADGroup' not found." }
            $dn = ConvertTo-ODLdapValue ([string]$group.Properties['distinguishedname'][0])
            # Matching rule IN_CHAIN includes members of nested groups
            $filter += "(memberOf:1.2.840.113556.1.4.1941:=$dn)"
        }
        if ($ADFilter) { $filter += $ADFilter }
        $root = if ($ADSearchBase) { [adsi]"LDAP://$ADSearchBase" } else { [adsi]'' }
        $searcher = New-Object System.DirectoryServices.DirectorySearcher($root, "(&$filter)")
        $searcher.PageSize = 1000
        [void]$searcher.PropertiesToLoad.Add('dnshostname')
        [void]$searcher.PropertiesToLoad.Add('name')
        $found = $searcher.FindAll()
        try {
            foreach ($r in $found) {
                $dns = $r.Properties['dnshostname']
                $name = if ($dns -and $dns.Count -gt 0) { [string]$dns[0] } else { [string]$r.Properties['name'][0] }
                [void]$set.Add($name)
            }
        } finally { $found.Dispose() }
    }

    $set | Sort-Object
}

function Start-ODDeploymentJob {
    <#
    .SYNOPSIS
        Starts a deployment in the background and returns a handle straight away.
        Poll the handle's Status table, then call Receive-ODDeploymentJob to finish.
        Used by the GUI; Start-ODDeployment wraps it for the command line.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] [string] $Package,
        [Parameter(Mandatory)] [string[]] $Targets,
        [ValidateRange(1, 128)] [int] $ThrottleLimit = 8,
        [int]    $TimeoutMinutes = 0,
        [int]    $RebootTimeoutMinutes = 20,
        [int]    $MaxReboots = 3,
        [switch] $KeepRemoteFiles
    )
    $def = Get-ODPackageDefinition $Package
    $issues = @(Test-ODPackage -Package $def.Path)
    if ($issues.Count -gt 0) { throw "Package '$($def.Name)' has problems:`n  - $($issues -join "`n  - ")" }

    $Targets = @($Targets | ForEach-Object { "$_".Trim() } | Where-Object { $_ } | Sort-Object -Unique)
    if ($Targets.Count -eq 0) { throw 'No targets.' }

    $options = Get-ODValue $def.Data 'Options' @{}
    if ($TimeoutMinutes -le 0) { $TimeoutMinutes = [int](Get-ODValue $options 'TimeoutMinutes' 120) }
    $stepTimeout = [int](Get-ODValue $options 'StepTimeoutMinutes' 60)

    # Build the job: flatten nested packages into one list of steps
    $fileSources = New-Object System.Collections.ArrayList
    $steps = @(Expand-ODPackage -Definition $def -FileSources $fileSources -Chain @($def.Name))
    for ($i = 0; $i -lt $steps.Count; $i++) { $steps[$i] | Add-Member -NotePropertyName Index -NotePropertyValue $i -Force }

    $runId = [guid]::NewGuid().ToString('N')
    $job = [ordered]@{
        RunId              = $runId
        PackageName        = $def.Name
        PackageVersion     = $def.Version
        StartAtStep        = 0
        StepTimeoutMinutes = $stepTimeout
        Conditions         = @(@(Get-ODValue $def.Data 'Conditions' @()) | Where-Object { $null -ne $_ })
        Steps              = $steps
    }
    $jobJson = ConvertTo-Json -InputObject $job -Depth 20

    $runner = Get-ODRunnerPath
    $agent  = Join-Path $script:ODModuleRoot 'Agent\ODAgent.ps1'
    $worker = Get-Content -LiteralPath (Join-Path $script:ODModuleRoot 'Engine\Invoke-TargetDeployment.ps1') -Raw
    $workerOptions = @{
        TimeoutMinutes       = $TimeoutMinutes
        RebootTimeoutMinutes = $RebootTimeoutMinutes
        MaxReboots           = $MaxReboots
        KeepRemoteFiles      = [bool]$KeepRemoteFiles
    }

    $sync = [hashtable]::Synchronized(@{})
    foreach ($t in $Targets) { $sync[$t] = 'Queued' }
    $pool = [runspacefactory]::CreateRunspacePool(1, $ThrottleLimit)
    $pool.Open()
    $jobs = New-Object System.Collections.ArrayList
    foreach ($t in $Targets) {
        $ps = [powershell]::Create()
        $ps.RunspacePool = $pool
        [void]$ps.AddScript($worker).AddParameters(@{
            Computer    = $t
            RunId       = $runId
            JobJson     = $jobJson
            RunnerPath  = $runner
            AgentPath   = $agent
            FileSources = [string[]]@($fileSources)
            Sync        = $sync
            Options     = $workerOptions
        })
        [void]$jobs.Add([pscustomobject]@{ Computer = $t; PowerShell = $ps; Handle = $ps.BeginInvoke() })
    }

    [pscustomobject]@{
        PSTypeName     = 'OpenDeploy.DeploymentJob'
        Id             = $runId
        Package        = $def.Name
        PackageVersion = $def.Version
        StepCount      = $steps.Count
        Targets        = $Targets
        Started        = Get-Date
        Status         = $sync          # computer -> live status text
        Jobs           = $jobs
        Pool           = $pool
        Cancelled      = $false
        Summary        = $null
    }
}

function Get-ODDeploymentJobProgress {
    # Counts for a running job, without blocking.
    param([Parameter(Mandatory)] $Job)
    $done = @($Job.Jobs | Where-Object { $_.Handle.IsCompleted }).Count
    [pscustomobject]@{ Done = $done; Total = $Job.Targets.Count; IsComplete = ($done -eq $Job.Targets.Count) }
}

function Receive-ODDeploymentJob {
    <#
    .SYNOPSIS
        Collects results from a deployment started with Start-ODDeploymentJob,
        saves them to history and returns the summary. Returns nothing if the
        job is still running, unless -Wait is used.
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)] $Job, [switch] $Wait)

    if ($Job.Summary) { return $Job.Summary }
    while (-not (Get-ODDeploymentJobProgress $Job).IsComplete) {
        if (-not $Wait) { return }
        Start-Sleep -Milliseconds 500
    }

    $results = @(foreach ($j in $Job.Jobs) {
        $out = $null
        try { $out = $j.PowerShell.EndInvoke($j.Handle) | Select-Object -Last 1 } catch { }
        if (-not $out) {
            $err = if ($Job.Cancelled) { 'Cancelled' } else { "Console error: $($j.PowerShell.Streams.Error | Select-Object -First 1)" }
            $out = [pscustomobject]@{
                PSTypeName = 'OpenDeploy.TargetResult'; Computer = $j.Computer; Status = 'Failed'
                Message = $err; RebootRequired = $false
                StartTime = $Job.Started.ToString('o'); EndTime = (Get-Date).ToString('o'); DurationSeconds = 0; Steps = @()
            }
        }
        $out
    })
    foreach ($j in $Job.Jobs) { $j.PowerShell.Dispose() }
    $Job.Pool.Close(); $Job.Pool.Dispose()

    $summary = [pscustomobject][ordered]@{
        Id             = $Job.Id
        Package        = $Job.Package
        PackageVersion = $Job.PackageVersion
        Started        = $Job.Started.ToString('o')
        Finished       = (Get-Date).ToString('o')
        RunBy          = "$env:USERDOMAIN\$env:USERNAME"
        Console        = $env:COMPUTERNAME
        Targets        = $results.Count
        Success        = @($results | Where-Object Status -eq 'Success').Count
        Warning        = @($results | Where-Object Status -eq 'Warning').Count
        Skipped        = @($results | Where-Object Status -eq 'Skipped').Count
        Failed         = @($results | Where-Object Status -eq 'Failed').Count
        Offline        = @($results | Where-Object Status -eq 'Offline').Count
        Results        = $results
    }
    $histFile = Join-Path (Get-ODRoot) ("History\{0:yyyyMMdd-HHmmss}_{1}.json" -f $Job.Started, $Job.Id.Substring(0, 8))
    ConvertTo-Json -InputObject $summary -Depth 20 | Set-Content -LiteralPath $histFile -Encoding UTF8
    $summary.PSObject.TypeNames.Insert(0, 'OpenDeploy.Deployment')
    $Job.Summary = $summary
    $summary
}

function Stop-ODDeploymentJob {
    <#
    .SYNOPSIS
        Cancels a running deployment. Targets already mid-install finish the
        current step on their side; the console stops tracking them.
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)] $Job)
    $Job.Cancelled = $true
    foreach ($j in $Job.Jobs) {
        if (-not $j.Handle.IsCompleted) {
            $Job.Status[$j.Computer] = 'Done: Cancelled'
            try { [void]$j.PowerShell.BeginStop($null, $null) } catch { }
        }
    }
}

function Start-ODDeployment {
    <#
    .SYNOPSIS
        Pushes a package to one or more computers over ADMIN$ (no WinRM, no agent).
    .DESCRIPTION
        Runs as the current user, who needs local admin rights on every target.
        To deploy as a different account, start PowerShell with:
            runas /netonly /user:DOMAIN\deployadmin powershell.exe
    .EXAMPLE
        Start-ODDeployment -Package '7-Zip' -ComputerName PC01, PC02
    .EXAMPLE
        Start-ODDeployment -Package 'Google Chrome' -ADSearchBase 'OU=Workstations,DC=contoso,DC=com' -ThrottleLimit 16
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string] $Package,
        [string[]] $ComputerName,
        [string]   $TargetFile,
        [string]   $ADSearchBase,
        [string]   $ADGroup,
        [string]   $ADFilter,
        [ValidateRange(1, 128)] [int] $ThrottleLimit = 8,
        [int]    $TimeoutMinutes = 0,
        [int]    $RebootTimeoutMinutes = 20,
        [int]    $MaxReboots = 3,
        [switch] $KeepRemoteFiles
    )
    $def = Get-ODPackageDefinition $Package
    $targets = @(Resolve-ODTarget -ComputerName $ComputerName -TargetFile $TargetFile -ADSearchBase $ADSearchBase -ADGroup $ADGroup -ADFilter $ADFilter)
    if ($targets.Count -eq 0) { throw 'No targets. Use -ComputerName, -TargetFile, -ADSearchBase, -ADGroup or -ADFilter.' }
    if (-not $PSCmdlet.ShouldProcess("$($targets.Count) computer(s): $(($targets | Select-Object -First 5) -join ', ')$(if ($targets.Count -gt 5) { ', ...' })", "Deploy '$($def.Name)' $($def.Version)")) { return }

    $job = Start-ODDeploymentJob -Package $def.Path -Targets $targets -ThrottleLimit $ThrottleLimit -TimeoutMinutes $TimeoutMinutes `
        -RebootTimeoutMinutes $RebootTimeoutMinutes -MaxReboots $MaxReboots -KeepRemoteFiles:$KeepRemoteFiles
    Write-Host "Deploying '$($job.Package)' $($job.PackageVersion) ($($job.StepCount) step(s)) to $($targets.Count) computer(s), $ThrottleLimit at a time. Run ID $($job.Id)" -ForegroundColor Cyan

    $lastSeen = @{}
    try {
        while ($true) {
            $p = Get-ODDeploymentJobProgress $job
            foreach ($t in $job.Targets) {
                $s = $job.Status[$t]
                if ($lastSeen[$t] -ne $s) {
                    $lastSeen[$t] = $s
                    if ($s -ne 'Queued') {
                        $colour = if ($s -like 'Done: Success*') { 'Green' } elseif ($s -like 'Done: Failed*' -or $s -like 'Done: Offline*') { 'Red' } elseif ($s -like 'Done:*') { 'Yellow' } else { 'Gray' }
                        Write-Host ("  [{0:HH:mm:ss}] {1,-28} {2}" -f (Get-Date), $t, $s) -ForegroundColor $colour
                    }
                }
            }
            Write-Progress -Activity "Deploying $($job.Package)" -Status "$($p.Done) of $($p.Total) complete" -PercentComplete ([int](100 * $p.Done / $p.Total))
            if ($p.IsComplete) { break }
            Start-Sleep -Milliseconds 750
        }
    } finally {
        # Ctrl+C lands here: stop tracking the remaining targets cleanly
        if (-not (Get-ODDeploymentJobProgress $job).IsComplete) { Stop-ODDeploymentJob $job }
        Write-Progress -Activity "Deploying $($job.Package)" -Completed
    }

    $summary = Receive-ODDeploymentJob -Job $job -Wait
    Write-Host ("Finished: {0} succeeded, {1} with warnings, {2} skipped, {3} failed, {4} offline." -f `
        $summary.Success, $summary.Warning, $summary.Skipped, $summary.Failed, $summary.Offline) -ForegroundColor Cyan
    $summary.Results
}

function Get-ODDeployment {
    <#
    .SYNOPSIS
        Shows deployment history. With -Id, returns the per-computer results
        (including each step's exit code and output).
    .EXAMPLE
        Get-ODDeployment -Last 10
    .EXAMPLE
        (Get-ODDeployment -Id 3f2a9c1b).Results | Where-Object Status -ne 'Success'
    .EXAMPLE
        Get-ODDeployment -Id 3f2a9c1b -Computer PC01 | Select-Object -ExpandProperty Steps
    #>
    [CmdletBinding()]
    param(
        [string] $Id,
        [string] $Computer,
        [int]    $Last = 20
    )
    $files = Get-ChildItem -Path (Join-Path (Get-ODRoot) 'History') -Filter *.json | Sort-Object Name -Descending
    if ($Id) {
        $f = $files | Where-Object { $_.BaseName -like "*_$($Id.Substring(0, [Math]::Min(8, $Id.Length)))*" } | Select-Object -First 1
        if (-not $f) { throw "No deployment with ID $Id." }
        $d = Get-Content -LiteralPath $f.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
        foreach ($r in @($d.Results)) { $r.PSObject.TypeNames.Insert(0, 'OpenDeploy.TargetResult') }
        if ($Computer) { return @($d.Results) | Where-Object Computer -like $Computer }
        $d.PSObject.TypeNames.Insert(0, 'OpenDeploy.Deployment')
        return $d
    }
    $files | Select-Object -First $Last | ForEach-Object {
        $d = Get-Content -LiteralPath $_.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
        $d.PSObject.TypeNames.Insert(0, 'OpenDeploy.Deployment')
        $d
    }
}
