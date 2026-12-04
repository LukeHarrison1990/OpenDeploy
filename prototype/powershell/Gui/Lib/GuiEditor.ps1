# OpenDeploy Console - package editor window.
# Keep this file ASCII-only.

function Get-ODEditorSnapshot {
    # Text form of the package being edited, used to detect unsaved changes.
    $mod = Get-Module OpenDeploy
    & $mod { param($d) ConvertTo-ODYaml $d } (Get-ODEditorData)
}

function Get-ODEditorData {
    Save-ODEditorStep
    $d = $script:edData
    Set-ODGuiValue $d 'Name' $script:ed.PkgName.Text.Trim()
    Set-ODGuiValue $d 'Version' $script:ed.PkgVersion.Text.Trim()
    Set-ODGuiValue $d 'Description' $script:ed.PkgDescription.Text.Trim()
    $opt = Get-ODGuiValue $d 'Options' $null
    if ($opt -isnot [System.Collections.IDictionary]) { $opt = [ordered]@{} }
    $n = 0
    Set-ODGuiValue $opt 'TimeoutMinutes' $(if ([int]::TryParse($script:ed.PkgTimeout.Text.Trim(), [ref] $n)) { $n } else { $null })
    $n = 0
    Set-ODGuiValue $opt 'StepTimeoutMinutes' $(if ([int]::TryParse($script:ed.PkgStepTimeout.Text.Trim(), [ref] $n)) { $n } else { $null })
    if ($opt.Count -gt 0) { $d['Options'] = $opt } elseif ($d.Contains('Options')) { $d.Remove('Options') }
    $d['Steps'] = @($script:edSteps)
    if (-not $d.Contains('Conditions')) { $d['Conditions'] = @() }
    return $d
}

# ------------------------------------------------------------- steps --

function Update-ODEditorSteps([int] $Select = -2) {
    if ($Select -eq -2) { $Select = $script:edIndex }
    $items = for ($i = 0; $i -lt $script:edSteps.Count; $i++) {
        $s = $script:edSteps[$i]
        $type = Get-ODGuiValue $s 'Type' '?'
        $enabled = (Get-ODGuiValue $s 'Enabled' $true) -ne $false
        [pscustomobject]@{
            Title    = "{0}. {1}" -f ($i + 1), (Get-ODGuiValue $s 'Name' $type)
            Subtitle = "$type  |  $(Get-ODStepSummary $s)" + $(if (-not $enabled) { '  (disabled)' })
            Opacity  = if ($enabled) { 1.0 } else { 0.45 }
        }
    }
    $script:edRebuilding = $true
    try {
        $script:ed.StepsList.ItemsSource = @($items)
        if ($Select -ge 0 -and $Select -lt $script:edSteps.Count) { $script:ed.StepsList.SelectedIndex = $Select }
        else { $script:ed.StepsList.SelectedIndex = -1 }
    } finally { $script:edRebuilding = $false }
    Show-ODEditorStep $script:ed.StepsList.SelectedIndex
}

# Copy what's on screen back into the current step.
function Save-ODEditorStep {
    $i = $script:edIndex
    if ($i -lt 0 -or $i -ge $script:edSteps.Count -or $null -eq $script:edFields) { return }
    $s = $script:edSteps[$i]
    Set-ODGuiValue $s 'Name' $script:ed.StepName.Text.Trim()
    Set-ODGuiValue $s 'Enabled' $(if ($script:ed.StepEnabled.IsChecked) { $null } else { $false })
    Set-ODGuiValue $s 'ErrorMode' $(if ($script:ed.StepErrorMode.SelectedIndex -eq 1) { 'Continue' } else { $null })
    $n = 0
    Set-ODGuiValue $s 'TimeoutMinutes' $(if ([int]::TryParse($script:ed.StepTimeout.Text.Trim(), [ref] $n)) { $n } else { $null })
    $codes = @($script:ed.StepSuccessCodes.Text -split '[,;\s]+' | Where-Object { $_ -match '^-?\d+$' } | ForEach-Object { [long]$_ })
    $isDefault = ($codes.Count -eq 3 -and ($codes -join ',') -eq '0,3010,1641')
    Set-ODGuiValue $s 'SuccessCodes' $(if ($codes.Count -and -not $isDefault) { $codes } else { $null })
    if ($script:ed.ManagedNote.Visibility -eq 'Visible') {
        Set-ODGuiValue $s 'Managed' $(if ($script:ed.StepManaged.IsChecked) { $true } else { $null })
    }
    Read-ODFieldControls $script:edFields $s
}

function Show-ODEditorStep([int] $Index) {
    $script:edIndex = $Index
    $script:edFields = $null
    if ($Index -lt 0 -or $Index -ge $script:edSteps.Count) {
        $script:ed.StepPanel.Visibility = 'Collapsed'
        $script:ed.NoStepText.Visibility = 'Visible'
        return
    }
    $s = $script:edSteps[$Index]
    $type = Get-ODGuiValue $s 'Type' 'Install'
    $info = $script:StepInfo[$type]
    $script:ed.StepPanel.Visibility = 'Visible'
    $script:ed.NoStepText.Visibility = 'Collapsed'
    $script:ed.StepTypeTitle.Text = "Step $($Index + 1): $type"
    $script:ed.StepTypeHelp.Text = $info.Help
    $script:ed.StepName.Text = "$(Get-ODGuiValue $s 'Name' '')"
    $script:ed.StepEnabled.IsChecked = (Get-ODGuiValue $s 'Enabled' $true) -ne $false
    $script:ed.StepErrorMode.SelectedIndex = if ((Get-ODGuiValue $s 'ErrorMode' 'Stop') -eq 'Continue') { 1 } else { 0 }
    $script:ed.StepTimeout.Text = "$(Get-ODGuiValue $s 'TimeoutMinutes' '')"
    $script:ed.StepSuccessCodes.Text = (@(Get-ODGuiValue $s 'SuccessCodes' @(0, 3010, 1641)) -join ', ')
    $managed = (Get-ODGuiValue $s 'Managed' $null)
    $script:ed.ManagedNote.Visibility = if ($null -ne $managed) { 'Visible' } else { 'Collapsed' }
    $script:ed.StepManaged.IsChecked = ($managed -eq $true)

    $script:edFields = New-ODFieldControls -Panel $script:ed.StepFields -Fields $info.Fields -Data $s `
        -FilesPath $script:edFilesPath -SelfName $script:edOriginalName
    Update-ODConditionList $script:ed.StepCondList $s
}

function Add-ODEditorStep([string] $Type) {
    Save-ODEditorStep
    $defaultNames = @{
        Install = 'Install'; Command = 'Run command'; PowerShell = 'Run PowerShell'; FileCopy = 'Copy files'
        Uninstall = 'Uninstall'; Reboot = 'Restart'; Sleep = 'Wait'; Message = 'Notify user'; Nested = 'Run package'
    }
    $step = [ordered]@{ Name = $defaultNames[$Type]; Type = $Type }
    $at = if ($script:edIndex -ge 0) { $script:edIndex + 1 } else { $script:edSteps.Count }
    $script:edSteps.Insert($at, $step)
    $script:edIndex = -1      # nothing to save for the new step yet
    Update-ODEditorSteps $at
    [void]$script:ed.StepName.Focus()
}

function Move-ODEditorStep([int] $Delta) {
    $i = $script:edIndex
    $j = $i + $Delta
    if ($i -lt 0 -or $j -lt 0 -or $j -ge $script:edSteps.Count) { return }
    Save-ODEditorStep
    $tmp = $script:edSteps[$i]
    $script:edSteps[$i] = $script:edSteps[$j]
    $script:edSteps[$j] = $tmp
    $script:edIndex = -1
    Update-ODEditorSteps $j
}

# --------------------------------------------------------------- files --

function Update-ODEditorFiles {
    $root = $script:edFilesPath
    $script:ed.FilesPathText.Text = "Installers and other files the steps use. Stored in $root"
    if (-not (Test-Path -LiteralPath $root)) { $script:ed.FilesList.ItemsSource = @(); return }
    $base = (Resolve-Path -LiteralPath $root).ProviderPath.TrimEnd('\') + '\'
    $script:ed.FilesList.ItemsSource = @(Get-ChildItem -LiteralPath $root -Recurse -File | ForEach-Object {
        $size = if ($_.Length -ge 1MB) { '{0:N1} MB' -f ($_.Length / 1MB) } else { '{0:N0} KB' -f [Math]::Ceiling($_.Length / 1KB) }
        "{0}    ({1})" -f $_.FullName.Substring($base.Length), $size
    })
}

# --------------------------------------------------------------- save --

function Save-ODEditor {
    $d = Get-ODEditorData
    if (-not (Get-ODGuiValue $d 'Name')) {
        [void](Show-ODMessage -Text 'The package needs a name.' -Icon Warning -Owner $script:ed.Window)
        return $false
    }
    Save-ODPackage -Path $script:edPath -Data $d
    $script:edSnapshot = Get-ODEditorSnapshot
    $script:edSaved = $true
    $issues = @(Test-ODPackage -Package $script:edPath)
    if ($issues.Count) {
        $script:ed.EdStatus.Text = "Saved at $(Get-Date -Format 'HH:mm'). $($issues.Count) problem(s) must be fixed before it can be deployed."
        [void](Show-ODMessage -Owner $script:ed.Window -Icon Warning -Title 'Saved, with problems' `
            -Text ("The package was saved, but it can't be deployed until these are fixed:`n`n- " + ($issues -join "`n- ")))
    } else {
        $script:ed.EdStatus.Text = "Saved at $(Get-Date -Format 'HH:mm'). Ready to deploy."
    }
    return $true
}

# ------------------------------------------------------------- window --

function Show-ODPackageEditor([string] $Path) {
    $def = Get-ODPackageDefinition $Path
    $script:ed = New-ODWindow 'PackageEditor'
    $script:ed.Window.Owner = $script:ui.Window
    $script:edPath = $def.Path
    $script:edFilesPath = $def.FilesPath
    $script:edData = Copy-ODData $def.Data
    $script:edOriginalName = $def.Name
    $script:edSaved = $false
    $script:edIndex = -1
    $script:edFields = $null
    $script:edRebuilding = $false
    $script:edSteps = New-Object System.Collections.ArrayList
    foreach ($s in @(Get-ODGuiValue $script:edData 'Steps' @())) { if ($s) { [void]$script:edSteps.Add($s) } }

    $ed = $script:ed
    $ed.Window.Title = "Package - $($def.Name)"
    $ed.PkgName.Text = "$(Get-ODGuiValue $script:edData 'Name' $def.Name)"
    $ed.PkgVersion.Text = "$(Get-ODGuiValue $script:edData 'Version' '')"
    $ed.PkgDescription.Text = "$(Get-ODGuiValue $script:edData 'Description' '')"
    $opt = Get-ODGuiValue $script:edData 'Options' @{}
    $ed.PkgTimeout.Text = "$(Get-ODGuiValue $opt 'TimeoutMinutes' '')"
    $ed.PkgStepTimeout.Text = "$(Get-ODGuiValue $opt 'StepTimeoutMinutes' '')"

    # Add-step menu
    $menu = New-Object System.Windows.Controls.ContextMenu
    foreach ($t in $script:StepInfo.Keys) {
        $mi = New-Object System.Windows.Controls.MenuItem
        $mi.Header = $t
        $icon = New-Object System.Windows.Controls.TextBlock
        $icon.Text = $script:StepInfo[$t].Icon
        $icon.FontFamily = 'Segoe MDL2 Assets'
        $mi.Icon = $icon
        $mi.Tag = $t
        $mi.Add_Click({ $t = "$($this.Tag)"; Invoke-ODSafe { Add-ODEditorStep $t } $script:ed.Window })
        [void]$menu.Items.Add($mi)
    }
    $ed.StepAdd.ContextMenu = $menu
    $ed.StepAdd.Add_Click({ Open-ODButtonMenu $this })

    $ed.StepsList.Add_SelectionChanged({
        if ($script:edRebuilding) { return }
        Invoke-ODSafe {
            Save-ODEditorStep
            $sel = $script:ed.StepsList.SelectedIndex
            Update-ODEditorSteps $sel      # refresh titles, then show the selected step
        } $script:ed.Window
    })
    $ed.StepUp.Add_Click({ Invoke-ODSafe { Move-ODEditorStep -1 } $script:ed.Window })
    $ed.StepDown.Add_Click({ Invoke-ODSafe { Move-ODEditorStep 1 } $script:ed.Window })
    $ed.StepCopy.Add_Click({
        Invoke-ODSafe {
            $i = $script:edIndex
            if ($i -lt 0) { return }
            Save-ODEditorStep
            $copy = Copy-ODData ([ordered]@{ S = $script:edSteps[$i] })
            $new = $copy['S']
            Set-ODGuiValue $new 'Name' ("$(Get-ODGuiValue $new 'Name' 'Step') (copy)")
            if ($new.Contains('Managed')) { $new.Remove('Managed') }
            $script:edSteps.Insert($i + 1, $new)
            $script:edIndex = -1
            Update-ODEditorSteps ($i + 1)
        } $script:ed.Window
    })
    $ed.StepRemove.Add_Click({
        Invoke-ODSafe {
            $i = $script:edIndex
            if ($i -lt 0) { return }
            $name = Get-ODGuiValue $script:edSteps[$i] 'Name' 'this step'
            if (-not (Confirm-OD "Remove step '$name'?" 'Remove step' $script:ed.Window)) { return }
            $script:edSteps.RemoveAt($i)
            $script:edIndex = -1
            Update-ODEditorSteps ([Math]::Min($i, $script:edSteps.Count - 1))
        } $script:ed.Window
    })

    # Step conditions
    $ed.StepCondAdd.ContextMenu = New-ODConditionMenu {
        param($type)
        $s = $script:edSteps[$script:edIndex]
        if (Add-ODCondition $s $type $script:ed.Window) { Update-ODConditionList $script:ed.StepCondList $s }
    }
    $ed.StepCondAdd.Add_Click({ if ($script:edIndex -ge 0) { Open-ODButtonMenu $this } })
    $script:edStepCondEdit = {
        if ($script:edIndex -lt 0) { return }
        $s = $script:edSteps[$script:edIndex]
        if (Edit-ODCondition $s $script:ed.StepCondList.SelectedIndex $script:ed.Window) { Update-ODConditionList $script:ed.StepCondList $s }
    }
    $ed.StepCondEdit.Add_Click({ Invoke-ODSafe $script:edStepCondEdit $script:ed.Window })
    $ed.StepCondList.Add_MouseDoubleClick({ Invoke-ODSafe $script:edStepCondEdit $script:ed.Window })
    $ed.StepCondRemove.Add_Click({
        Invoke-ODSafe {
            if ($script:edIndex -lt 0) { return }
            $s = $script:edSteps[$script:edIndex]
            if (Remove-ODCondition $s $script:ed.StepCondList.SelectedIndex) { Update-ODConditionList $script:ed.StepCondList $s }
        } $script:ed.Window
    })

    # Package conditions
    $ed.PkgCondAdd.ContextMenu = New-ODConditionMenu {
        param($type)
        if (Add-ODCondition $script:edData $type $script:ed.Window) { Update-ODConditionList $script:ed.PkgCondList $script:edData }
    }
    $ed.PkgCondAdd.Add_Click({ Open-ODButtonMenu $this })
    $script:edPkgCondEdit = {
        if (Edit-ODCondition $script:edData $script:ed.PkgCondList.SelectedIndex $script:ed.Window) { Update-ODConditionList $script:ed.PkgCondList $script:edData }
    }
    $ed.PkgCondEdit.Add_Click({ Invoke-ODSafe $script:edPkgCondEdit $script:ed.Window })
    $ed.PkgCondList.Add_MouseDoubleClick({ Invoke-ODSafe $script:edPkgCondEdit $script:ed.Window })
    $ed.PkgCondRemove.Add_Click({
        Invoke-ODSafe {
            if (Remove-ODCondition $script:edData $script:ed.PkgCondList.SelectedIndex) { Update-ODConditionList $script:ed.PkgCondList $script:edData }
        } $script:ed.Window
    })

    # Files
    $ed.FilesAdd.Add_Click({
        Invoke-ODSafe {
            $picked = @(Select-ODFile -Title 'Add files to the package' -Multi -Owner $script:ed.Window)
            if ($picked.Count) { [void](Add-ODPackageFiles -Paths $picked -FilesPath $script:edFilesPath); Update-ODEditorFiles }
        } $script:ed.Window
    })
    $ed.FilesRemove.Add_Click({
        Invoke-ODSafe {
            $sel = @($script:ed.FilesList.SelectedItems | ForEach-Object { ($_ -split '    \(')[0] })
            if (-not $sel.Count) { return }
            if (-not (Confirm-OD "Delete $($sel.Count) file(s) from the package?`n`n$($sel -join "`n")" 'Remove files' $script:ed.Window)) { return }
            foreach ($f in $sel) { Remove-Item -LiteralPath (Join-Path $script:edFilesPath $f) -Force }
            Update-ODEditorFiles
        } $script:ed.Window
    })
    $ed.FilesOpen.Add_Click({
        if (-not (Test-Path -LiteralPath $script:edFilesPath)) { New-Item -ItemType Directory -Path $script:edFilesPath -Force | Out-Null }
        Start-Process explorer.exe -ArgumentList "`"$script:edFilesPath`""
    })

    # Save / close
    $ed.EdSave.Add_Click({ Invoke-ODSafe { [void](Save-ODEditor) } $script:ed.Window })
    $ed.EdSaveClose.Add_Click({
        Invoke-ODSafe {
            if (Save-ODEditor) { $script:edClosingOk = $true; $script:ed.Window.Close() }
        } $script:ed.Window
    })
    $ed.EdCancel.Add_Click({ $script:ed.Window.Close() })
    $script:edClosingOk = $false
    $ed.Window.Add_Closing({
        $e = $_
        if ($script:edClosingOk) { return }
        try {
            if ((Get-ODEditorSnapshot) -ne $script:edSnapshot) {
                if (-not (Confirm-OD 'Close without saving your changes?' 'Unsaved changes' $script:ed.Window)) { $e.Cancel = $true }
            }
        } catch { }
    })

    Update-ODEditorSteps $(if ($script:edSteps.Count) { 0 } else { -1 })
    Update-ODConditionList $ed.PkgCondList $script:edData
    Update-ODEditorFiles
    $script:edSnapshot = Get-ODEditorSnapshot
    [void]$ed.Window.ShowDialog()
    return $script:edSaved
}
