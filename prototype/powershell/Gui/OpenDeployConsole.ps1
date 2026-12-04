<#
    OpenDeploy Console - the desktop GUI for OpenDeploy.

    Start it with "OpenDeploy Console.cmd" in the module folder, or from
    PowerShell with:  Show-ODConsole
    To deploy as another account:  runas /netonly /user:DOMAIN\deployadmin "<module folder>\OpenDeploy Console.cmd"

    Keep this file ASCII-only: Windows PowerShell 5.1 reads BOM-less scripts as ANSI.
#>
param()
$ErrorActionPreference = 'Stop'

# WPF needs a single-threaded apartment; relaunch if we're not in one.
if ([System.Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') {
    $ps = Join-Path $env:windir 'System32\WindowsPowerShell\v1.0\powershell.exe'
    Start-Process -FilePath $ps -ArgumentList @('-NoProfile', '-STA', '-ExecutionPolicy', 'Bypass', '-WindowStyle', 'Hidden', '-File', "`"$PSCommandPath`"")
    return
}

Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase

$script:GuiRoot    = $PSScriptRoot
$script:ModulePath = Join-Path (Split-Path -Parent $PSScriptRoot) 'OpenDeploy.psd1'
$script:LogFile    = Join-Path $env:TEMP 'OpenDeployConsole.log'
$script:ui         = $null

. (Join-Path $PSScriptRoot 'Lib\GuiCommon.ps1')
. (Join-Path $PSScriptRoot 'Lib\GuiDialogs.ps1')
. (Join-Path $PSScriptRoot 'Lib\GuiEditor.ps1')

# ------------------------------------------------------------ startup --

try {
    if (-not (Get-Module -ListAvailable -Name powershell-yaml)) {
        $answer = Show-ODMessage -Icon Question -Buttons YesNo -Title 'OpenDeploy - one-time setup' -Text (
            "OpenDeploy needs the free 'powershell-yaml' module to read package files.`n`n" +
            "Install it now for your account from the PowerShell Gallery?")
        if ($answer -ne 'Yes') { return }
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        if (-not (Get-PackageProvider -ListAvailable -Name NuGet -ErrorAction SilentlyContinue | Where-Object { $_.Version -ge [version]'2.8.5.201' })) {
            Install-PackageProvider -Name NuGet -MinimumVersion 2.8.5.201 -Scope CurrentUser -Force | Out-Null
        }
        Install-Module powershell-yaml -Scope CurrentUser -Force
    }
    Import-Module powershell-yaml
    Import-Module $script:ModulePath -Force -DisableNameChecking
    $script:StylesXaml = [regex]::Match(
        (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Xaml\Styles.xaml') -Raw -Encoding UTF8),
        '(?s)<ResourceDictionary[^>]*>(.*)</ResourceDictionary>').Groups[1].Value
    $script:ui = New-ODWindow 'MainWindow'
} catch {
    Show-ODError $_
    return
}

$ui = $script:ui
$ui.RunAsText.Text = "Deploying as`n$env:USERDOMAIN\$env:USERNAME"
$ui.RootText.Text = "Data: $(Get-ODRoot)"
$script:PackageRows = @()
$script:Deployments = New-Object System.Collections.ArrayList
$script:LibraryItems = @()

# ---------------------------------------------------------- navigation --

function Show-ODView([string] $Name) {
    foreach ($v in 'Packages', 'Library', 'Deployments') {
        $script:ui["View$v"].Visibility = if ($v -eq $Name) { 'Visible' } else { 'Collapsed' }
    }
    $script:CurrentView = $Name
    Update-ODToolbar
}

function Update-ODToolbar {
    $hasPkg = ($script:CurrentView -eq 'Packages') -and ($null -ne $script:ui.PackagesGrid.SelectedItem)
    foreach ($b in 'TbEdit', 'TbDuplicate', 'TbDelete') { $script:ui[$b].IsEnabled = $hasPkg }
}

$ui.NavPackages.Add_Checked({ Show-ODView 'Packages' })
$ui.NavLibrary.Add_Checked({
    Show-ODView 'Library'
    if (-not $script:LibraryItems.Count) { Invoke-ODSafe { Show-ODPopular } }
})
$ui.NavDeployments.Add_Checked({ Show-ODView 'Deployments' })

# ------------------------------------------------------------ packages --

function Get-ODSelectedPackage { $script:ui.PackagesGrid.SelectedItem }

function Update-ODPackages {
    $selected = (Get-ODSelectedPackage).Name
    $script:PackageRows = @(Get-ODPackageRows)
    Update-ODPackageFilter $selected
    Update-ODLibraryFlags
}

function Update-ODPackageFilter([string] $Select) {
    $f = $script:ui.PkgFilter.Text.Trim()
    $rows = @($script:PackageRows | Where-Object {
        (Test-ODContains $_.Name $f) -or (Test-ODContains $_.Source $f) -or (Test-ODContains $_.Description $f)
    })
    $script:ui.PackagesGrid.ItemsSource = $rows
    if ($Select) {
        $match = $rows | Where-Object { $_.Name -eq $Select } | Select-Object -First 1
        if ($match) { $script:ui.PackagesGrid.SelectedItem = $match }
    }
    Set-ODStatus "$($script:PackageRows.Count) package(s)"
    Update-ODPackagePreview
}

function Update-ODPackagePreview {
    $row = Get-ODSelectedPackage
    if (-not $row -or -not $row.Data) {
        $script:ui.PkgPreviewTitle.Text = 'Steps'
        $script:ui.PkgPreviewSteps.ItemsSource = @()
        $script:ui.PkgPreviewConds.ItemsSource = @()
        Update-ODToolbar
        return
    }
    $script:ui.PkgPreviewTitle.Text = "Steps - $($row.Name) $($row.Version)"
    $i = 0
    $script:ui.PkgPreviewSteps.ItemsSource = @(@(Get-ODGuiValue $row.Data 'Steps' @()) | Where-Object { $_ } | ForEach-Object {
        $i++
        $off = if ((Get-ODGuiValue $_ 'Enabled' $true) -eq $false) { '  (disabled)' } else { '' }
        "{0}. {1}  [{2}]  {3}{4}" -f $i, (Get-ODGuiValue $_ 'Name' ''), (Get-ODGuiValue $_ 'Type' ''), (Get-ODStepSummary $_), $off
    })
    $conds = @(@(Get-ODGuiValue $row.Data 'Conditions' @()) | Where-Object { $_ } | ForEach-Object { Get-ODConditionText $_ })
    $script:ui.PkgPreviewConds.ItemsSource = if ($conds.Count) { $conds } else { @('None - runs on every target') }
    Update-ODToolbar
}

function New-ODGuiPackage {
    $name = Show-ODInput -Prompt 'Name for the new package' -Owner $script:ui.Window
    if (-not $name) { return }
    $dir = Join-Path (Get-ODRoot) "Packages\$(ConvertTo-ODGuiSafeName $name)"
    if (Test-Path -LiteralPath $dir) { throw "A package folder called '$(Split-Path -Leaf $dir)' already exists." }
    Save-ODPackage -Path $dir -Data ([ordered]@{
        Name = $name; Version = '1.0'; Description = ''
        Options = [ordered]@{ TimeoutMinutes = 120; StepTimeoutMinutes = 60 }
        Conditions = @(); Steps = @()
    })
    [void](Show-ODPackageEditor $dir)
    Update-ODPackages
    Select-ODPackage $name
}

function Select-ODPackage([string] $Name) {
    $match = @($script:ui.PackagesGrid.ItemsSource) | Where-Object { $_.Name -eq $Name } | Select-Object -First 1
    if ($match) { $script:ui.PackagesGrid.SelectedItem = $match; $script:ui.PackagesGrid.ScrollIntoView($match) }
}

function Edit-ODGuiPackage {
    $row = Get-ODSelectedPackage
    if (-not $row) { return }
    [void](Show-ODPackageEditor $row.Path)
    Update-ODPackages
}

function Copy-ODGuiPackage {
    $row = Get-ODSelectedPackage
    if (-not $row) { return }
    $name = Show-ODInput -Prompt 'Name for the copy' -Default "$($row.Name) (copy)" -Owner $script:ui.Window
    if (-not $name) { return }
    $dir = Join-Path (Get-ODRoot) "Packages\$(ConvertTo-ODGuiSafeName $name)"
    if (Test-Path -LiteralPath $dir) { throw "A package folder called '$(Split-Path -Leaf $dir)' already exists." }
    Copy-Item -LiteralPath $row.Path -Destination $dir -Recurse
    $def = Get-ODPackageDefinition $dir
    $data = $def.Data
    Set-ODGuiValue $data 'Name' $name
    # A copy is your own package: stop library updates touching it.
    foreach ($k in 'WinGetId', 'Source') { if ($data.Contains($k)) { $data.Remove($k) } }
    Save-ODPackage -Path $dir -Data $data
    Update-ODPackages
    Select-ODPackage $name
}

function Remove-ODGuiPackage {
    $row = Get-ODSelectedPackage
    if (-not $row) { return }
    $users = @($script:PackageRows | Where-Object {
        $_.Data -and @(@(Get-ODGuiValue $_.Data 'Steps' @()) | Where-Object { $_ -and (Get-ODGuiValue $_ 'Type') -eq 'Nested' -and (Get-ODGuiValue $_ 'Package') -eq $row.Name }).Count
    } | ForEach-Object { $_.Name })
    $warn = if ($users.Count) { "`n`nThese packages run it as a nested step and will stop working: $($users -join ', ')" } else { '' }
    if (-not (Confirm-OD "Delete the package '$($row.Name)' and all of its files? This can't be undone.$warn" 'Delete package' $script:ui.Window)) { return }
    Remove-Item -LiteralPath $row.Path -Recurse -Force
    Update-ODPackages
}

$ui.PackagesGrid.Add_SelectionChanged({ Invoke-ODSafe { Update-ODPackagePreview } })
$ui.PackagesGrid.Add_MouseDoubleClick({
    if ($_.OriginalSource -is [System.Windows.FrameworkElement] -and $_.OriginalSource.DataContext -eq $script:ui.PackagesGrid.SelectedItem) {
        Invoke-ODSafe { Edit-ODGuiPackage }
    }
})
$ui.PkgFilter.Add_TextChanged({ Invoke-ODSafe { Update-ODPackageFilter ((Get-ODSelectedPackage).Name) } })

# Right-click menu
$pkgMenu = New-Object System.Windows.Controls.ContextMenu
foreach ($entry in @(
        @{ H = 'Deploy...';           A = 'Deploy' },
        @{ H = 'Edit';                A = 'Edit' },
        @{ H = 'Duplicate';           A = 'Duplicate' },
        @{ H = 'Open package folder'; A = 'Folder' },
        @{ H = '-' },
        @{ H = 'Delete';              A = 'Delete' })) {
    if ($entry.H -eq '-') { [void]$pkgMenu.Items.Add((New-Object System.Windows.Controls.Separator)); continue }
    $mi = New-Object System.Windows.Controls.MenuItem
    $mi.Header = $entry.H
    $mi.Tag = $entry.A
    if ($entry.A -eq 'Deploy') { $mi.FontWeight = [System.Windows.FontWeights]::SemiBold }
    $mi.Add_Click({
        $action = "$($this.Tag)"
        Invoke-ODSafe {
            $row = Get-ODSelectedPackage
            switch ($action) {
                'Deploy'    { Start-ODGuiDeploy -Package $row.Name }
                'Edit'      { Edit-ODGuiPackage }
                'Duplicate' { Copy-ODGuiPackage }
                'Folder'    { if ($row) { Start-Process explorer.exe -ArgumentList "`"$($row.Path)`"" } }
                'Delete'    { Remove-ODGuiPackage }
            }
        }
    })
    [void]$pkgMenu.Items.Add($mi)
}
$ui.PackagesGrid.ContextMenu = $pkgMenu

# ------------------------------------------------------------- library --

function Show-ODLibraryItems($Items) {
    $script:LibraryItems = @($Items | Where-Object { $_ -and $_.Id } | ForEach-Object {
        $info = if ($_.PSObject.Properties['Category'] -and $_.Category) { $_.Category } elseif ($_.PSObject.Properties['Version']) { "$($_.Version)" } else { '' }
        [pscustomobject]@{ Name = "$($_.Name)"; Id = "$($_.Id)"; Info = $info; Imported = '' }
    })
    Update-ODLibraryFlags
}

function Update-ODLibraryFlags {
    $ids = @($script:PackageRows | Where-Object { $_.WinGetId } | ForEach-Object { "$($_.WinGetId)" })
    foreach ($item in $script:LibraryItems) { $item.Imported = if ($ids -contains $item.Id) { 'Imported' } else { '' } }
    $script:ui.LibraryGrid.ItemsSource = @($script:LibraryItems)
}

function Show-ODPopular {
    Show-ODLibraryItems @(Find-ODLibraryPackage)
    Set-ODStatus "Showing $($script:LibraryItems.Count) popular packages. Search to find anything else in WinGet."
}

function Search-ODLibrary {
    $q = $script:ui.LibSearch.Text.Trim()
    if (-not $q) { Show-ODPopular; return }
    Start-ODBackground -Status "Searching WinGet for '$q'..." -Arguments @{ Query = $q } -Script {
        param($Query)
        Find-ODLibraryPackage -Query $Query -WarningAction SilentlyContinue
    } -OnComplete {
        param($Output, $Errors)
        if ($Errors.Count -and -not $Output.Count) { throw ($Errors -join "`n") }
        Show-ODLibraryItems $Output
        Set-ODStatus "$($script:LibraryItems.Count) result(s)."
    }
}

function Import-ODGuiLibrary {
    $sel = @($script:ui.LibraryGrid.SelectedItems)
    if (-not $sel.Count) { [void](Show-ODMessage -Text 'Select one or more packages to import.' -Owner $script:ui.Window); return }
    $already = @($sel | Where-Object { $_.Imported })
    if ($already.Count) {
        [void](Show-ODMessage -Owner $script:ui.Window -Text ("Already in your packages (use 'Check for updates' below instead):`n`n" + (($already | ForEach-Object Name) -join "`n")))
        $sel = @($sel | Where-Object { -not $_.Imported })
        if (-not $sel.Count) { return }
    }
    $jobArgs = @{
        Ids          = [string[]]@($sel | ForEach-Object Id)
        Architecture = "$($script:ui.LibArch.SelectedItem.Content)"
        PreferType   = "$($script:ui.LibType.SelectedItem.Content)".ToLowerInvariant()
        VersionCheck = [bool]$script:ui.LibVersionCheck.IsChecked
    }
    $script:ui.LibImport.IsEnabled = $false
    Start-ODBackground -Status "Downloading and importing $($sel.Count) package(s)... this can take a few minutes." -Arguments $jobArgs -Script {
        param($Ids, $Architecture, $PreferType, $VersionCheck)
        foreach ($id in $Ids) {
            try {
                $p = Import-ODLibraryPackage -Id $id -Architecture $Architecture -PreferType $PreferType -NoVersionCheck:(-not $VersionCheck) -Confirm:$false
                [pscustomobject]@{ Id = $id; Ok = $true; Text = "$($p.Name) $($p.Version) ($($p.InstallerType))" }
            } catch {
                [pscustomobject]@{ Id = $id; Ok = $false; Text = "$id - $($_.Exception.Message)" }
            }
        }
    } -OnComplete {
        param($Output, $Errors)
        $script:ui.LibImport.IsEnabled = $true
        Update-ODPackages
        $ok = @($Output | Where-Object Ok)
        $bad = @($Output | Where-Object { -not $_.Ok })
        Set-ODStatus "Imported $($ok.Count) package(s)$(if ($bad.Count) { ", $($bad.Count) failed" })."
        $msg = ''
        if ($ok.Count)  { $msg += "Imported:`n" + (($ok | ForEach-Object Text) -join "`n") + "`n`n" }
        if ($bad.Count) { $msg += "Could not import:`n" + (($bad | ForEach-Object Text) -join "`n`n") }
        if ($Errors.Count) { $msg += "`n`n" + ($Errors -join "`n") }
        [void](Show-ODMessage -Text $msg.Trim() -Title 'Package Library' -Icon $(if ($bad.Count -or $Errors.Count) { 'Warning' } else { 'Information' }) -Owner $script:ui.Window)
    }
}

function Test-ODGuiUpdates {
    $script:ui.UpdCheck.IsEnabled = $false
    Start-ODBackground -Status 'Checking WinGet for newer versions...' -Script {
        Update-ODLibraryPackage -All -WhatIf -WarningAction SilentlyContinue 6>$null
    } -OnComplete {
        param($Output, $Errors)
        $script:ui.UpdCheck.IsEnabled = $true
        $rows = @($Output | Where-Object { $_.PSObject.Properties['UpdateAvailable'] } | ForEach-Object {
            [pscustomobject]@{
                Name = $_.Name; WinGetId = $_.WinGetId; Current = $_.Current; Latest = $_.Latest
                State = if ($_.UpdateAvailable) { 'Update available' } else { 'Up to date' }
            }
        } | Sort-Object @{ Expression = { $_.State -ne 'Update available' } }, Name)
        $script:ui.UpdatesGrid.ItemsSource = $rows
        $n = @($rows | Where-Object State -eq 'Update available').Count
        Set-ODStatus $(if ($rows.Count) { "$n of $($rows.Count) library package(s) have updates." } else { 'No library packages yet - import some above.' })
        if ($Errors.Count) { [void](Show-ODMessage -Text ($Errors -join "`n") -Icon Warning -Owner $script:ui.Window) }
    }
}

function Update-ODGuiLibrary([string[]] $Names) {
    if (-not $Names.Count) { return }
    $script:ui.UpdSelected.IsEnabled = $false; $script:ui.UpdAll.IsEnabled = $false
    Start-ODBackground -Status "Updating $($Names.Count) package(s)..." -Arguments @{ Names = $Names } -Script {
        param($Names)
        foreach ($n in $Names) { Update-ODLibraryPackage -Name $n -Confirm:$false -WarningAction Continue }
    } -OnComplete {
        param($Output, $Errors)
        $script:ui.UpdSelected.IsEnabled = $true; $script:ui.UpdAll.IsEnabled = $true
        $done = @($Output | Where-Object Updated)
        Update-ODPackages
        foreach ($r in @($script:ui.UpdatesGrid.ItemsSource)) {
            $u = $done | Where-Object { $_.Name -eq $r.Name } | Select-Object -First 1
            if ($u) { $r.Current = $u.Latest; $r.State = 'Updated' }
        }
        $script:ui.UpdatesGrid.Items.Refresh()
        Set-ODStatus "Updated $($done.Count) package(s)."
        if ($Errors.Count) { [void](Show-ODMessage -Text ($Errors -join "`n") -Icon Warning -Owner $script:ui.Window) }
    }
}

$ui.LibPopular.Add_Click({ Invoke-ODSafe { $script:ui.LibSearch.Text = ''; Show-ODPopular } })
$ui.LibSearchBtn.Add_Click({ Invoke-ODSafe { Search-ODLibrary } })
$ui.LibSearch.Add_KeyDown({ if ($_.Key -eq 'Return') { Invoke-ODSafe { Search-ODLibrary } } })
$ui.LibImport.Add_Click({ Invoke-ODSafe { Import-ODGuiLibrary } })
$ui.LibraryGrid.Add_MouseDoubleClick({ Invoke-ODSafe { Import-ODGuiLibrary } })
$ui.UpdCheck.Add_Click({ Invoke-ODSafe { Test-ODGuiUpdates } })
$ui.UpdSelected.Add_Click({ Invoke-ODSafe { Update-ODGuiLibrary @($script:ui.UpdatesGrid.SelectedItems | ForEach-Object Name) } })
$ui.UpdAll.Add_Click({
    Invoke-ODSafe {
        $rows = @($script:ui.UpdatesGrid.ItemsSource)
        if (-not $rows.Count) { [void](Show-ODMessage -Text "Click 'Check for updates' first." -Owner $script:ui.Window); return }
        Update-ODGuiLibrary @($rows | Where-Object State -eq 'Update available' | ForEach-Object Name)
    }
})

# --------------------------------------------------------- deployments --

function Format-ODDuration($Seconds) {
    if ($null -eq $Seconds -or "$Seconds" -eq '') { return '' }
    $t = [TimeSpan]::FromSeconds([double]$Seconds)
    if ($t.TotalHours -ge 1) { return '{0}:{1:mm\:ss}' -f [int][Math]::Floor($t.TotalHours), $t }
    return '{0:m\:ss}' -f $t
}

function ConvertTo-ODTargetRow($Result) {
    [pscustomobject]@{
        Computer     = "$($Result.Computer)"
        Status       = "$($Result.Status)"
        RebootText   = if ($Result.RebootRequired -eq $true) { 'Yes' } else { '' }
        DurationText = Format-ODDuration $Result.DurationSeconds
        Message      = "$($Result.Message)"
        Steps        = @($Result.Steps)
    }
}

function New-ODDeploymentRow($Summary) {
    $started = Get-Date
    try { $started = [datetime]::Parse("$($Summary.Started)") } catch { }
    $failed = [int]$Summary.Failed + [int]$Summary.Offline
    [pscustomobject]@{
        Id             = "$($Summary.Id)"
        State          = if ($failed) { 'Errors' } elseif ([int]$Summary.Warning) { 'Warning' } else { 'Completed' }
        Started        = $started
        StartedText    = $started.ToString('yyyy-MM-dd HH:mm')
        Package        = "$($Summary.Package)"
        PackageVersion = "$($Summary.PackageVersion)"
        Targets        = [int]$Summary.Targets
        DoneText       = "$($Summary.Targets)/$($Summary.Targets)"
        Success        = [int]$Summary.Success
        Failed         = [int]$Summary.Failed
        Offline        = [int]$Summary.Offline
        RunBy          = "$($Summary.RunBy)"
        TargetRows     = @(@($Summary.Results) | Where-Object { $_ } | ForEach-Object { ConvertTo-ODTargetRow $_ })
        Job            = $null
    }
}

function Update-ODHistory {
    $running = @($script:Deployments | Where-Object { $_.Job })
    $history = @(Get-ODDeployment -Last 300 -ErrorAction SilentlyContinue | ForEach-Object { New-ODDeploymentRow $_ })
    $script:Deployments = New-Object System.Collections.ArrayList
    foreach ($r in $running + $history) { [void]$script:Deployments.Add($r) }
    $script:ui.DeploymentsGrid.ItemsSource = @($script:Deployments)
}

function Start-ODGuiDeploy([string] $Package, [string[]] $Targets = @()) {
    if (-not $Package) { $Package = (Get-ODSelectedPackage).Name }
    $req = Show-ODDeployDialog -Package $Package -Targets $Targets
    if (-not $req) { return }

    $script:ui.Window.Cursor = [System.Windows.Input.Cursors]::Wait
    try {
        $job = Start-ODDeploymentJob -Package $req.Package -Targets $req.Targets -ThrottleLimit $req.ThrottleLimit `
            -TimeoutMinutes $req.TimeoutMinutes -RebootTimeoutMinutes $req.RebootTimeoutMinutes -KeepRemoteFiles:$req.KeepRemoteFiles
    } finally { $script:ui.Window.Cursor = $null }

    $row = [pscustomobject]@{
        Id = $job.Id; State = 'Running'; Started = $job.Started; StartedText = $job.Started.ToString('yyyy-MM-dd HH:mm')
        Package = $job.Package; PackageVersion = "$($job.PackageVersion)"; Targets = $job.Targets.Count
        DoneText = "0/$($job.Targets.Count)"; Success = 0; Failed = 0; Offline = 0
        RunBy = "$env:USERDOMAIN\$env:USERNAME"
        TargetRows = @($job.Targets | ForEach-Object {
            [pscustomobject]@{ Computer = $_; Status = 'Queued'; RebootText = ''; DurationText = ''; Message = ''; Steps = @() }
        })
        Job = $job
    }
    $script:Deployments.Insert(0, $row)
    $script:ui.DeploymentsGrid.ItemsSource = @($script:Deployments)
    $script:ui.NavDeployments.IsChecked = $true
    $script:ui.DeploymentsGrid.SelectedItem = $row
    Set-ODStatus "Deploying '$($job.Package)' to $($job.Targets.Count) computer(s)..."
    Update-ODRunningBadge
}

function Update-ODRunningBadge {
    $n = @($script:Deployments | Where-Object { $_.Job }).Count
    $script:ui.RunningBadge.Visibility = if ($n) { 'Visible' } else { 'Collapsed' }
    $script:ui.RunningBadgeText.Text = "$n running"
}

# Called by the timer: refresh live status of running deployments.
function Update-ODRunning {
    $changed = $false
    foreach ($row in @($script:Deployments | Where-Object { $_.Job })) {
        $job = $row.Job
        $done = 0; $ok = 0; $bad = 0; $off = 0
        foreach ($t in $row.TargetRows) {
            $s = "$($job.Status[$t.Computer])"
            if ($s -like 'Done: *') {
                $done++
                $st = $s.Substring(6)
                switch ($st) { 'Success' { $ok++ } 'Offline' { $off++ } 'Failed' { $bad++ } 'Cancelled' { $bad++ } }
                $new = $st; $msg = $t.Message
            } else {
                $new = if ($s -eq 'Queued') { 'Queued' } else { 'Running' }
                $msg = if ($s -eq 'Queued') { '' } else { $s }
            }
            if ($t.Status -ne $new -or $t.Message -ne $msg) { $t.Status = $new; $t.Message = $msg; $changed = $true }
        }
        if ($row.Success -ne $ok -or $row.Failed -ne $bad -or $row.Offline -ne $off -or $row.DoneText -ne "$done/$($row.Targets)") {
            $row.Success = $ok; $row.Failed = $bad; $row.Offline = $off; $row.DoneText = "$done/$($row.Targets)"; $changed = $true
        }

        if ((Get-ODDeploymentJobProgress $job).IsComplete) {
            $summary = Receive-ODDeploymentJob -Job $job
            $final = New-ODDeploymentRow $summary
            foreach ($p in 'State', 'DoneText', 'Success', 'Failed', 'Offline', 'TargetRows') { $row.$p = $final.$p }
            $row.Job = $null
            $changed = $true
            Set-ODStatus ("'{0}' finished: {1} succeeded, {2} failed, {3} offline, {4} skipped." -f $summary.Package, $summary.Success, $summary.Failed, $summary.Offline, $summary.Skipped)
            Update-ODRunningBadge
        }
    }
    if ($changed) {
        $script:ui.DeploymentsGrid.Items.Refresh()
        $sel = $script:ui.DeploymentsGrid.SelectedItem
        if ($sel) { Show-ODTargets $sel -KeepSelection }
    }
}

function Show-ODTargets($Row, [switch] $KeepSelection) {
    $prev = if ($KeepSelection -and $script:ui.TargetsGrid.SelectedItem) { $script:ui.TargetsGrid.SelectedItem.Computer } else { $null }
    if (-not $Row) {
        $script:ui.TargetsGrid.ItemsSource = @()
        $script:ui.TargetsTitle.Text = 'Computers'
        return
    }
    $script:ui.TargetsTitle.Text = "Computers - $($Row.Package) $($Row.PackageVersion)"
    $script:ui.TargetsGrid.ItemsSource = @($Row.TargetRows)
    $script:ui.TargetsGrid.Items.Refresh()
    if ($prev) {
        $match = @($Row.TargetRows) | Where-Object { $_.Computer -eq $prev } | Select-Object -First 1
        if ($match) { $script:ui.TargetsGrid.SelectedItem = $match }
    }
    $script:ui.DepCancel.IsEnabled = [bool]$Row.Job
    $script:ui.DepRedeploy.IsEnabled = (-not $Row.Job) -and (($Row.Failed + $Row.Offline) -gt 0)
}

function Show-ODSteps($Target) {
    if (-not $Target) {
        $script:ui.StepsGrid.ItemsSource = @()
        $script:ui.StepOutput.Text = ''
        $script:ui.StepsTitle.Text = 'Steps'
        return
    }
    $script:ui.StepsTitle.Text = "Steps - $($Target.Computer)"
    $script:ui.StepsGrid.ItemsSource = @(@($Target.Steps) | Where-Object { $_ } | ForEach-Object {
        [pscustomobject]@{
            No = [int]$_.Index + 1; Name = "$($_.Name)"; Type = "$($_.Type)"; Status = "$($_.Status)"
            ExitCode = $_.ExitCode; DurationSeconds = $_.DurationSeconds; Output = "$($_.Output)"; Message = "$($_.Message)"
        }
    })
    $script:ui.StepOutput.Text = if ($Target.Message) { $Target.Message } else { 'Select a step to see its output.' }
}

$ui.DeploymentsGrid.Add_SelectionChanged({ Invoke-ODSafe { Show-ODTargets $script:ui.DeploymentsGrid.SelectedItem; Show-ODSteps $null } })
$ui.TargetsGrid.Add_SelectionChanged({ Invoke-ODSafe { Show-ODSteps $script:ui.TargetsGrid.SelectedItem } })
$ui.StepsGrid.Add_SelectionChanged({
    $s = $script:ui.StepsGrid.SelectedItem
    if ($s) {
        $text = ''
        if ($s.Message) { $text += "$($s.Message)`r`n`r`n" }
        if ($s.Output) { $text += ($s.Output -replace "(?<!`r)`n", "`r`n") } else { $text += '(no output)' }
        $script:ui.StepOutput.Text = $text
    }
})
$ui.DepCancel.Add_Click({
    Invoke-ODSafe {
        $row = $script:ui.DeploymentsGrid.SelectedItem
        if (-not $row -or -not $row.Job) { return }
        if (-not (Confirm-OD "Cancel the deployment of '$($row.Package)'?`n`nComputers part-way through an installer will finish that step on their own; the rest won't start." 'Cancel deployment' $script:ui.Window)) { return }
        Stop-ODDeploymentJob -Job $row.Job
        Set-ODStatus 'Cancelling...'
    }
})
$ui.DepRedeploy.Add_Click({
    Invoke-ODSafe {
        $row = $script:ui.DeploymentsGrid.SelectedItem
        if (-not $row -or $row.Job) { return }
        $targets = @($row.TargetRows | Where-Object { $_.Status -in 'Failed', 'Offline' } | ForEach-Object Computer)
        if (-not ($script:PackageRows | Where-Object { $_.Name -eq $row.Package })) { throw "The package '$($row.Package)' no longer exists." }
        Start-ODGuiDeploy -Package $row.Package -Targets $targets
    }
})
$ui.DepOpenHistory.Add_Click({ Start-Process explorer.exe -ArgumentList "`"$(Join-Path (Get-ODRoot) 'History')`"" })

# ------------------------------------------------------------- toolbar --

$ui.TbDeploy.Add_Click({ Invoke-ODSafe { Start-ODGuiDeploy } })
$ui.TbNew.Add_Click({ Invoke-ODSafe { $script:ui.NavPackages.IsChecked = $true; New-ODGuiPackage } })
$ui.TbEdit.Add_Click({ Invoke-ODSafe { Edit-ODGuiPackage } })
$ui.TbDuplicate.Add_Click({ Invoke-ODSafe { Copy-ODGuiPackage } })
$ui.TbDelete.Add_Click({ Invoke-ODSafe { Remove-ODGuiPackage } })
$ui.TbRefresh.Add_Click({ Invoke-ODSafe { Update-ODPackages; Update-ODHistory } })
$ui.TbFolder.Add_Click({ Start-Process explorer.exe -ArgumentList "`"$(Get-ODRoot)`"" })
$ui.TbHelp.Add_Click({
    $readme = Join-Path (Split-Path -Parent $script:GuiRoot) 'README.md'
    Start-Process notepad.exe -ArgumentList "`"$readme`""
})

$ui.Window.Add_KeyDown({
    $k = $_
    $ctrl = ([System.Windows.Input.Keyboard]::Modifiers -band [System.Windows.Input.ModifierKeys]::Control) -ne 0
    if ($k.Key -eq 'F5') { Invoke-ODSafe { Update-ODPackages; Update-ODHistory }; $k.Handled = $true }
    elseif ($ctrl -and $k.Key -eq 'N') { Invoke-ODSafe { New-ODGuiPackage }; $k.Handled = $true }
    elseif ($ctrl -and $k.Key -eq 'D') { Invoke-ODSafe { Start-ODGuiDeploy }; $k.Handled = $true }
})

$ui.Window.Add_Closing({
    $e = $_
    $running = @($script:Deployments | Where-Object { $_.Job })
    if ($running.Count) {
        $ok = Confirm-OD ("$($running.Count) deployment(s) are still running. Closing stops tracking them and their results won't be saved " +
            "(installs already started on computers will still finish).`n`nClose anyway?") 'Deployments running' $script:ui.Window
        if (-not $ok) { $e.Cancel = $true; return }
        foreach ($r in $running) { try { Stop-ODDeploymentJob -Job $r.Job } catch { } }
    }
    $script:Timer.Stop()
})

# --------------------------------------------------------------- timer --

$script:Timer = New-Object System.Windows.Threading.DispatcherTimer
$script:Timer.Interval = [TimeSpan]::FromMilliseconds(700)
$script:Timer.Add_Tick({
    try { Update-ODBackground } catch { }
    try { Update-ODRunning } catch { Set-ODStatus "Status update error: $($_.Exception.Message)" }
})

# ----------------------------------------------------------------- go --

Invoke-ODSafe {
    Update-ODPackages
    Update-ODHistory
    Show-ODView 'Packages'
    if (-not $script:PackageRows.Count) {
        Set-ODStatus "No packages yet. Open 'Package Library' to import ready-made ones, or click New."
    }
}
$script:Timer.Start()
[void]$ui.Window.ShowDialog()
