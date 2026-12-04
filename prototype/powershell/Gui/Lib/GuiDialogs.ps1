# OpenDeploy Console - dialogs: condition editor, Active Directory picker, deploy.
# Keep this file ASCII-only.

# ---------------------------------------------------------- condition --

function Show-ODConditionDialog {
    param([Parameter(Mandatory)] $Condition, $Owner)
    $script:cd = New-ODWindow 'ConditionDialog'
    if ($Owner) { $script:cd.Window.Owner = $Owner }
    $script:cdData = Copy-ODDictionary $Condition
    $script:cdResult = $null
    $script:cdControls = $null

    $render = {
        $type = "$($script:cd.CondType.SelectedItem)"
        $info = $script:ConditionInfo[$type]
        $script:cd.CondHelp.Text = $info.Help
        if ((Get-ODGuiValue $script:cdData 'Type') -ne $type) { $script:cdData = [ordered]@{ Type = $type } }
        $script:cdControls = New-ODFieldControls -Panel $script:cd.CondFields -Fields $info.Fields -Data $script:cdData
    }
    $script:cdRender = $render

    $script:cd.CondType.ItemsSource = @($script:ConditionInfo.Keys)
    $type = Get-ODGuiValue $Condition 'Type' 'Application'
    $script:cd.CondType.SelectedItem = $type
    & $render
    $script:cd.CondType.Add_SelectionChanged({ Invoke-ODSafe { & $script:cdRender } $script:cd.Window })

    $script:cd.CondCancel.Add_Click({ $script:cd.Window.DialogResult = $false })
    $script:cd.CondOk.Add_Click({
        Invoke-ODSafe {
            Read-ODFieldControls $script:cdControls $script:cdData
            $t = Get-ODGuiValue $script:cdData 'Type'
            $first = $script:ConditionInfo[$t].Fields[0].Key
            if ($t -ne 'OS' -and $null -eq (Get-ODGuiValue $script:cdData $first)) {
                [void](Show-ODMessage -Text "Please fill in '$($script:ConditionInfo[$t].Fields[0].Label)'." -Icon Warning -Owner $script:cd.Window)
                return
            }
            # Edited conditions are yours from now on; library updates won't replace them.
            if ($script:cdData.Contains('Managed')) { $script:cdData.Remove('Managed') }
            $script:cdResult = $script:cdData
            $script:cd.Window.DialogResult = $true
        } $script:cd.Window
    })
    if ($script:cd.Window.ShowDialog()) { return $script:cdResult }
    return $null
}

# A condition list (package or step level) shown in a ListBox with Add/Edit/Remove.
# $GetOwner returns the dictionary whose 'Conditions' key is being edited.
function Update-ODConditionList($ListBox, $Owner) {
    $items = @(@(Get-ODGuiValue $Owner 'Conditions' @()) | Where-Object { $_ } | ForEach-Object { Get-ODConditionText $_ })
    $ListBox.ItemsSource = $items
}

function Add-ODCondition($Owner, [string] $Type, $Window) {
    $new = Show-ODConditionDialog -Condition ([ordered]@{ Type = $Type }) -Owner $Window
    if ($null -eq $new) { return $false }
    $list = New-Object System.Collections.ArrayList
    foreach ($c in @(Get-ODGuiValue $Owner 'Conditions' @())) { if ($c) { [void]$list.Add($c) } }
    [void]$list.Add($new)
    Set-ODGuiValue $Owner 'Conditions' @($list)
    return $true
}

function Edit-ODCondition($Owner, [int] $Index, $Window) {
    $list = @(@(Get-ODGuiValue $Owner 'Conditions' @()) | Where-Object { $_ })
    if ($Index -lt 0 -or $Index -ge $list.Count) { return $false }
    $new = Show-ODConditionDialog -Condition $list[$Index] -Owner $Window
    if ($null -eq $new) { return $false }
    $list[$Index] = $new
    Set-ODGuiValue $Owner 'Conditions' @($list)
    return $true
}

function Remove-ODCondition($Owner, [int] $Index) {
    $list = @(@(Get-ODGuiValue $Owner 'Conditions' @()) | Where-Object { $_ })
    if ($Index -lt 0 -or $Index -ge $list.Count) { return $false }
    $keep = for ($i = 0; $i -lt $list.Count; $i++) { if ($i -ne $Index) { $list[$i] } }
    Set-ODGuiValue $Owner 'Conditions' @($keep)
    return $true
}

# Context menu listing condition types; $OnPick receives the type name.
function New-ODConditionMenu([scriptblock] $OnPick) {
    $menu = New-Object System.Windows.Controls.ContextMenu
    foreach ($t in $script:ConditionInfo.Keys) {
        $mi = New-Object System.Windows.Controls.MenuItem
        $mi.Header = $t
        $mi.Tag = @{ Type = $t; OnPick = $OnPick }
        $mi.Add_Click({
            $info = $this.Tag
            $pick = $info.OnPick
            $type = $info.Type
            Invoke-ODSafe { & $pick $type }
        })
        [void]$menu.Items.Add($mi)
    }
    return $menu
}

function Open-ODButtonMenu($Button) {
    $Button.ContextMenu.PlacementTarget = $Button
    $Button.ContextMenu.Placement = 'Bottom'
    $Button.ContextMenu.IsOpen = $true
}

# ------------------------------------------------------ active directory --

function Show-ODADDialog($Owner) {
    $script:ad = New-ODWindow 'ADDialog'
    if ($Owner) { $script:ad.Window.Owner = $Owner }
    $script:adFound = @()
    $script:adResult = @()

    $script:adSearch = {
        $ou = $script:ad.AdOU.Text.Trim()
        $grp = $script:ad.AdGroup.Text.Trim()
        $flt = $script:ad.AdFilter.Text.Trim()
        $params = @{ IncludeDisabled = [bool]$script:ad.AdDisabled.IsChecked }
        if ($ou)  { $params.ADSearchBase = $ou }
        if ($grp) { $params.ADGroup = $grp }
        $params.ADFilter = if ($flt) { $flt } elseif (-not $ou -and -not $grp) { '(objectClass=computer)' } else { $null }
        if (-not $params.ADFilter) { $params.Remove('ADFilter') }
        $script:ad.Window.Cursor = [System.Windows.Input.Cursors]::Wait
        try { $script:adFound = @(Resolve-ODTarget @params) }
        finally { $script:ad.Window.Cursor = $null }
        $script:ad.AdResults.ItemsSource = $script:adFound
        $script:ad.AdCount.Text = "$($script:adFound.Count) computer(s) found"
    }

    $script:ad.AdPreview.Add_Click({ Invoke-ODSafe { & $script:adSearch } $script:ad.Window })
    $script:ad.AdCancel.Add_Click({ $script:ad.Window.DialogResult = $false })
    $script:ad.AdAdd.Add_Click({
        Invoke-ODSafe {
            if ($script:adFound.Count -eq 0) { & $script:adSearch }
            if ($script:adFound.Count -eq 0) { return }
            $script:adResult = $script:adFound
            $script:ad.Window.DialogResult = $true
        } $script:ad.Window
    })
    if ($script:ad.Window.ShowDialog()) { return $script:adResult }
    return @()
}

# ------------------------------------------------------------- deploy --

function Split-ODTargetText([string] $Text) {
    @($Text -split '[\s,;]+' | ForEach-Object { $_.Trim() } | Where-Object { $_ } | Sort-Object -Unique)
}

function Show-ODDeployDialog {
    param([string] $Package, [string[]] $Targets = @())
    $script:dd = New-ODWindow 'DeployDialog'
    $script:dd.Window.Owner = $script:ui.Window
    $script:ddResult = $null

    $script:dd.DlgPackage.ItemsSource = @($script:PackageRows | ForEach-Object { $_.Name })
    $script:dd.DlgRunAs.Text = "Runs as $env:USERDOMAIN\$env:USERNAME"
    $script:dd.DlgTargets.Text = ($Targets -join "`r`n")

    $script:ddInfo = {
        $row = $script:PackageRows | Where-Object { $_.Name -eq "$($script:dd.DlgPackage.SelectedItem)" } | Select-Object -First 1
        $script:dd.DlgPackageInfo.Text = if ($row) {
            "Version $($row.Version)  |  $($row.Steps) step(s)  |  $($row.Source)" + $(if ($row.Description) { "`n$($row.Description)" })
        } else { '' }
    }
    $script:ddCount = {
        $n = @(Split-ODTargetText $script:dd.DlgTargets.Text).Count
        $script:dd.DlgCount.Text = if ($n -eq 1) { '1 computer' } else { "$n computers" }
    }
    $script:dd.DlgPackage.Add_SelectionChanged({ & $script:ddInfo })
    $script:dd.DlgTargets.Add_TextChanged({ & $script:ddCount })
    if ($Package) { $script:dd.DlgPackage.SelectedItem = $Package }
    & $script:ddInfo
    & $script:ddCount

    $script:ddAppend = {
        param([string[]] $Names)
        $all = @(Split-ODTargetText $script:dd.DlgTargets.Text) + @($Names) | Sort-Object -Unique
        $script:dd.DlgTargets.Text = (@($all) -join "`r`n")
    }
    $script:dd.DlgFromAD.Add_Click({
        Invoke-ODSafe {
            $names = @(Show-ODADDialog -Owner $script:dd.Window)
            if ($names.Count) { & $script:ddAppend $names }
        } $script:dd.Window
    })
    $script:dd.DlgFromFile.Add_Click({
        Invoke-ODSafe {
            $f = @(Select-ODFile -Title 'Choose a list of computers' -Filter 'Text or CSV (*.txt;*.csv)|*.txt;*.csv|All files (*.*)|*.*' -Owner $script:dd.Window)
            if ($f.Count) { & $script:ddAppend @(Resolve-ODTarget -TargetFile $f[0]) }
        } $script:dd.Window
    })
    $script:dd.DlgClear.Add_Click({ $script:dd.DlgTargets.Text = '' })
    $script:dd.DlgCancel.Add_Click({ $script:dd.Window.DialogResult = $false })
    $script:dd.DlgDeploy.Add_Click({
        Invoke-ODSafe {
            $w = $script:dd.Window
            $name = "$($script:dd.DlgPackage.SelectedItem)"
            $row = $script:PackageRows | Where-Object { $_.Name -eq $name } | Select-Object -First 1
            if (-not $row) { [void](Show-ODMessage -Text 'Choose a package to deploy.' -Icon Warning -Owner $w); return }
            $targets = @(Split-ODTargetText $script:dd.DlgTargets.Text)
            if ($targets.Count -eq 0) { [void](Show-ODMessage -Text 'Add at least one target computer.' -Icon Warning -Owner $w); return }
            $throttle = 0
            if (-not [int]::TryParse($script:dd.DlgThrottle.Text.Trim(), [ref] $throttle) -or $throttle -lt 1 -or $throttle -gt 128) {
                [void](Show-ODMessage -Text "'Computers at once' must be a number from 1 to 128." -Icon Warning -Owner $w); return
            }
            $timeout = 0
            [void][int]::TryParse($script:dd.DlgTimeout.Text.Trim(), [ref] $timeout)
            $reboot = 20
            if (-not [int]::TryParse($script:dd.DlgRebootTimeout.Text.Trim(), [ref] $reboot) -or $reboot -lt 1) { $reboot = 20 }

            $preview = ($targets | Select-Object -First 8) -join ', '
            if ($targets.Count -gt 8) { $preview += ", and $($targets.Count - 8) more" }
            if (-not (Confirm-OD "Deploy '$name' $($row.Version) to $($targets.Count) computer(s)?`n`n$preview" 'Confirm deployment' $w)) { return }

            $script:ddResult = @{
                Package = $row.Path; PackageName = $name; Targets = $targets; ThrottleLimit = $throttle
                TimeoutMinutes = $timeout; RebootTimeoutMinutes = $reboot; KeepRemoteFiles = [bool]$script:dd.DlgKeepFiles.IsChecked
            }
            $w.DialogResult = $true
        } $script:dd.Window
    })
    if ($script:dd.Window.ShowDialog()) { return $script:ddResult }
    return $null
}
