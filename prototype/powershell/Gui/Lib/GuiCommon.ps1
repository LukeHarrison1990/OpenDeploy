# OpenDeploy Console - shared GUI helpers (dot-sourced by OpenDeployConsole.ps1).
# Keep this file ASCII-only: Windows PowerShell 5.1 reads BOM-less scripts as ANSI.

# ------------------------------------------------------------------ basics --

function Get-ODGuiValue($Object, [string] $Key, $Default = $null) {
    if ($null -eq $Object) { return $Default }
    if ($Object -is [System.Collections.IDictionary]) {
        foreach ($k in @($Object.Keys)) {
            if ("$k" -eq $Key) {
                $v = $Object[$k]
                if ($null -eq $v -or "$v" -eq '') { return $Default }
                return $v
            }
        }
        return $Default
    }
    $p = $Object.PSObject.Properties[$Key]
    if ($null -eq $p -or $null -eq $p.Value -or "$($p.Value)" -eq '') { return $Default }
    return $p.Value
}

# Set a key, replacing any existing key that differs only by case.
function Set-ODGuiValue([System.Collections.IDictionary] $Data, [string] $Key, $Value) {
    foreach ($k in @($Data.Keys)) { if ("$k" -eq $Key -and "$k" -cne $Key) { $Data.Remove($k) } }
    $empty = ($null -eq $Value) -or ($Value -is [string] -and $Value.Trim() -eq '') -or
             (($Value -is [array]) -and $Value.Count -eq 0)
    if ($empty) { if ($Data.Contains($Key)) { $Data.Remove($Key) } }
    else { $Data[$Key] = $Value }
}

function Copy-ODDictionary($Source) {
    $copy = [ordered]@{}
    if ($Source) { foreach ($k in @($Source.Keys)) { $copy["$k"] = $Source[$k] } }
    return $copy
}

function ConvertTo-ODGuiSafeName([string] $Name) {
    $invalid = [IO.Path]::GetInvalidFileNameChars() -join ''
    $safe = ($Name -replace "[$([regex]::Escape($invalid))]", '_').Trim().TrimEnd('.')
    if (-not $safe) { $safe = 'Package' }
    return $safe
}

function Test-ODContains([string] $Text, [string] $Find) {
    if (-not $Find) { return $true }
    return ("$Text").IndexOf($Find, [StringComparison]::OrdinalIgnoreCase) -ge 0
}

function Get-ODFirstLine([string] $Text, [int] $Max = 80) {
    $line = @("$Text" -split "`r?`n" | Where-Object { $_.Trim() } | Select-Object -First 1)
    if ($line.Count -eq 0) { return '' }
    $l = $line[0].Trim()
    if ($l.Length -gt $Max) { $l = $l.Substring(0, $Max - 3) + '...' }
    return $l
}

function Show-ODMessage {
    param([string] $Text, [string] $Title = 'OpenDeploy', [string] $Icon = 'Information', [string] $Buttons = 'OK', $Owner)
    if ($Owner) { return [System.Windows.MessageBox]::Show($Owner, $Text, $Title, $Buttons, $Icon) }
    return [System.Windows.MessageBox]::Show($Text, $Title, $Buttons, $Icon)
}

function Confirm-OD([string] $Text, [string] $Title = 'OpenDeploy', $Owner) {
    return (Show-ODMessage -Text $Text -Title $Title -Icon 'Question' -Buttons 'YesNo' -Owner $Owner) -eq 'Yes'
}

function Show-ODError($ErrorRecord, $Owner) {
    $msg = if ($ErrorRecord -is [System.Management.Automation.ErrorRecord]) { $ErrorRecord.Exception.Message } else { "$ErrorRecord" }
    try {
        Add-Content -LiteralPath $script:LogFile -Value ("{0:u}  {1}`r`n{2}" -f (Get-Date), $msg, ($ErrorRecord | Out-String))
    } catch { }
    [void](Show-ODMessage -Text $msg -Title 'OpenDeploy - error' -Icon 'Error' -Owner $Owner)
}

# Run an action and show any error instead of losing it.
function Invoke-ODSafe([scriptblock] $Action, $Owner) {
    try { & $Action } catch { Show-ODError $_ $Owner }
}

function Set-ODStatus([string] $Text) {
    if ($script:ui) { $script:ui.StatusText.Text = $Text }
}

# ------------------------------------------------------------- windows --

function New-ODWindow([string] $Name) {
    $file = Join-Path $script:GuiRoot "Xaml\$Name.xaml"
    $xaml = (Get-Content -LiteralPath $file -Raw -Encoding UTF8).Replace('<!--STYLES-->', $script:StylesXaml)
    $win = [Windows.Markup.XamlReader]::Parse($xaml)
    $ui = @{ Window = $win }
    foreach ($m in [regex]::Matches($xaml, 'x:Name="(\w+)"')) {
        $n = $m.Groups[1].Value
        if (-not $ui.ContainsKey($n)) {
            $c = $win.FindName($n)
            if ($null -ne $c) { $ui[$n] = $c }
        }
    }
    return $ui
}

function Show-ODInput {
    param([string] $Prompt, [string] $Default = '', $Owner)
    $script:inp = New-ODWindow 'InputDialog'
    $script:inpResult = $null
    if ($Owner) { $script:inp.Window.Owner = $Owner }
    $script:inp.InPrompt.Text = $Prompt
    $script:inp.InText.Text = $Default
    $script:inp.InOk.Add_Click({
        $script:inpResult = $script:inp.InText.Text.Trim()
        $script:inp.Window.DialogResult = $true
    })
    $script:inp.Window.Add_ContentRendered({ $script:inp.InText.SelectAll(); [void]$script:inp.InText.Focus() })
    if ($script:inp.Window.ShowDialog()) { return $script:inpResult }
    return $null
}

function Select-ODFile {
    param([string] $Title = 'Choose files', [string] $Filter = 'All files (*.*)|*.*', [switch] $Multi, $Owner)
    $dlg = New-Object Microsoft.Win32.OpenFileDialog
    $dlg.Title = $Title
    $dlg.Filter = $Filter
    $dlg.Multiselect = [bool]$Multi
    if ($dlg.ShowDialog($Owner)) { return @($dlg.FileNames) }
    return @()
}

# Copy files into a package's files folder; returns their paths relative to it.
function Add-ODPackageFiles([string[]] $Paths, [string] $FilesPath) {
    if (-not (Test-Path -LiteralPath $FilesPath)) { New-Item -ItemType Directory -Path $FilesPath -Force | Out-Null }
    $root = (Resolve-Path -LiteralPath $FilesPath).ProviderPath.TrimEnd('\') + '\'
    foreach ($p in $Paths) {
        $full = (Resolve-Path -LiteralPath $p).ProviderPath
        if ($full.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) {
            $full.Substring($root.Length)          # already inside the package
        } else {
            $name = Split-Path -Leaf $full
            Copy-Item -LiteralPath $full -Destination (Join-Path $FilesPath $name) -Force
            $name
        }
    }
}

# ---------------------------------------------------------- background --
# Long jobs (WinGet search, downloads, update checks) run in their own
# runspace so the window stays responsive. The main timer collects results.

$script:Background = New-Object System.Collections.ArrayList

function Start-ODBackground {
    param(
        [Parameter(Mandatory)] [scriptblock] $Script,
        [hashtable] $Arguments = @{},
        [Parameter(Mandatory)] [scriptblock] $OnComplete,
        [string] $Status
    )
    $iss = [System.Management.Automation.Runspaces.InitialSessionState]::CreateDefault()
    $iss.ImportPSModule([string[]]@($script:ModulePath))
    $rs = [runspacefactory]::CreateRunspace($iss)
    $rs.Open()
    $ps = [powershell]::Create()
    $ps.Runspace = $rs
    [void]$ps.AddScript($Script.ToString())
    foreach ($k in $Arguments.Keys) { [void]$ps.AddParameter($k, $Arguments[$k]) }
    if ($Status) { Set-ODStatus $Status }
    [void]$script:Background.Add([pscustomobject]@{ PowerShell = $ps; Handle = $ps.BeginInvoke(); OnComplete = $OnComplete })
    $script:ui.Window.Cursor = [System.Windows.Input.Cursors]::AppStarting
}

function Update-ODBackground {
    foreach ($b in @($script:Background)) {
        if (-not $b.Handle.IsCompleted) { continue }
        $script:Background.Remove($b)
        $output = @()
        $errors = New-Object System.Collections.Generic.List[string]
        try {
            $output = @($b.PowerShell.EndInvoke($b.Handle))
        } catch {
            $ex = $_.Exception
            while ($ex.InnerException) { $ex = $ex.InnerException }
            $errors.Add($ex.Message)
        }
        foreach ($e in $b.PowerShell.Streams.Error) { $errors.Add($e.Exception.Message) }
        try { $b.PowerShell.Runspace.Dispose(); $b.PowerShell.Dispose() } catch { }
        $cb = $b.OnComplete
        Invoke-ODSafe { & $cb $output @($errors) }
    }
    if ($script:Background.Count -eq 0 -and $script:ui) { $script:ui.Window.Cursor = $null }
}

# ------------------------------------------------------------ packages --

function Get-ODPackageRows {
    $root = Get-ODRoot
    $rows = foreach ($dir in Get-ChildItem -LiteralPath (Join-Path $root 'Packages') -Directory) {
        $yaml = Join-Path $dir.FullName 'package.yaml'
        if (-not (Test-Path -LiteralPath $yaml)) { continue }
        $d = $null
        try { $d = ConvertFrom-Yaml (Get-Content -LiteralPath $yaml -Raw -Encoding UTF8) -Ordered } catch { }
        if ($null -eq $d) {
            [pscustomobject]@{ Name = $dir.Name; Version = ''; Steps = 0; Source = '(package.yaml could not be read)'
                Updated = ''; Description = ''; Path = $dir.FullName; WinGetId = $null; Data = $null }
            continue
        }
        $id = Get-ODGuiValue $d 'WinGetId'
        [pscustomobject]@{
            Name        = "$(Get-ODGuiValue $d 'Name' $dir.Name)"
            Version     = "$(Get-ODGuiValue $d 'Version' '')"
            Steps       = @(Get-ODGuiValue $d 'Steps' @()).Count
            Source      = if ($id) { "Library: $id" } else { 'Custom' }
            Updated     = "$(Get-ODGuiValue $d 'Updated' '')"
            Description = "$(Get-ODGuiValue $d 'Description' '')"
            Path        = $dir.FullName
            WinGetId    = $id
            Data        = $d
        }
    }
    @($rows | Sort-Object Name)
}

# --------------------------------------------------- schemas & summaries --

$script:StepInfo = [ordered]@{
    Install    = @{ Icon = [char]0xE896; Help = 'Runs an installer from the package files. MSI, MSP and MSU files get silent switches automatically.'
                    Fields = @(
                        @{ Key = 'File'; Label = 'Installer file'; Kind = 'File' },
                        @{ Key = 'Parameters'; Label = 'Parameters (for .exe installers, the silent switches, e.g. /S or /quiet)'; Kind = 'Text' }) }
    Command    = @{ Icon = [char]0xE756; Help = 'Runs commands as a batch file, in the package files folder, as SYSTEM.'
                    Fields = @(@{ Key = 'Command'; Label = 'Commands'; Kind = 'Code' }) }
    PowerShell = @{ Icon = [char]0xE943; Help = 'Runs a script in Windows PowerShell as SYSTEM. Use "exit 1" to make the step fail.'
                    Fields = @(@{ Key = 'Script'; Label = 'Script'; Kind = 'Code' }) }
    FileCopy   = @{ Icon = [char]0xE8C8; Help = 'Copies files or folders from the package files to a folder on the computer.'
                    Fields = @(
                        @{ Key = 'Source'; Label = 'Source (in the package files; wildcards allowed)'; Kind = 'Text' },
                        @{ Key = 'Destination'; Label = 'Destination folder (environment variables allowed, e.g. %ProgramData%\Contoso)'; Kind = 'Text' }) }
    Uninstall  = @{ Icon = [char]0xE74D; Help = 'Removes applications listed in Programs and Features. MSI products are removed silently; others use their quiet uninstall command.'
                    Fields = @(
                        @{ Key = 'Application'; Label = 'Application name(s) - one per line, wildcards allowed (e.g. Java 8 Update*)'; Kind = 'Lines' },
                        @{ Key = 'Parameters'; Label = 'Extra parameters for non-MSI uninstallers'; Kind = 'Text' }) }
    Reboot     = @{ Icon = [char]0xE777; Help = 'Restarts the computer. The deployment waits for it to come back, then carries on with the next step.'
                    Fields = @(@{ Key = 'DelaySeconds'; Label = 'Seconds before restarting (default 15)'; Kind = 'Number' }) }
    Sleep      = @{ Icon = [char]0xE916; Help = 'Waits before the next step.'
                    Fields = @(@{ Key = 'Seconds'; Label = 'Seconds to wait'; Kind = 'Number' }) }
    Message    = @{ Icon = [char]0xE8BD; Help = 'Shows a pop-up message to anyone logged on.'
                    Fields = @(
                        @{ Key = 'Text'; Label = 'Message'; Kind = 'Multiline' },
                        @{ Key = 'Seconds'; Label = 'Show for (seconds, default 60)'; Kind = 'Number' }) }
    Nested     = @{ Icon = [char]0xE8F1; Help = "Runs another package's steps here. That package's own conditions still apply."
                    Fields = @(@{ Key = 'Package'; Label = 'Package to run'; Kind = 'Package' }) }
}

$script:ConditionInfo = [ordered]@{
    Architecture = @{ Help = 'Processor architecture of the computer.'
        Fields = @(@{ Key = 'Value'; Label = 'Run on'; Kind = 'Checks'; Choices = @('x64', 'x86', 'arm64') }) }
    OS = @{ Help = 'Windows version and type. Versions look like 10.0.19045 (Windows 10 22H2) or 10.0.22631 (Windows 11 23H2).'
        Fields = @(
            @{ Key = 'ProductType'; Label = 'Type'; Kind = 'Checks'; Choices = @('Workstation', 'Server', 'DomainController') },
            @{ Key = 'MinVersion'; Label = 'Minimum version (optional)'; Kind = 'Text' },
            @{ Key = 'MaxVersion'; Label = 'Maximum version (optional)'; Kind = 'Text' },
            @{ Key = 'NameLike'; Label = 'Name matches (optional, wildcards, e.g. *Enterprise*)'; Kind = 'Text' }) }
    LoggedOnUser = @{ Help = 'Whether anyone is signed in at the console or over Remote Desktop.'
        Fields = @(@{ Key = 'State'; Label = 'Run when'; Kind = 'Choice'; Choices = @('NotLoggedOn', 'LoggedOn') }) }
    Application = @{ Help = 'An application in Programs and Features (32- and 64-bit). Names allow wildcards.'
        Fields = @(
            @{ Key = 'Name'; Label = 'Application name(s) - one per line'; Kind = 'Lines' },
            @{ Key = 'State'; Label = 'Run when the application'; Kind = 'Choice'; Choices = @('NotInstalledOrOlder', 'NotInstalled', 'Installed', 'OlderThan', 'AtLeast') },
            @{ Key = 'Version'; Label = 'Version (for the "older" / "at least" options)'; Kind = 'Text' }) }
    File = @{ Help = 'A file on the computer. Environment variables such as %ProgramFiles% work.'
        Fields = @(
            @{ Key = 'Path'; Label = 'File path'; Kind = 'Text' },
            @{ Key = 'State'; Label = 'Run when the file'; Kind = 'Choice'; Choices = @('Exists', 'NotExists', 'VersionLessThan', 'VersionAtLeast') },
            @{ Key = 'Version'; Label = 'File version (for version checks)'; Kind = 'Text' }) }
    Registry = @{ Help = 'A registry key or value, e.g. HKLM:\SOFTWARE\Contoso.'
        Fields = @(
            @{ Key = 'Path'; Label = 'Key'; Kind = 'Text' },
            @{ Key = 'ValueName'; Label = 'Value name (blank = test the key itself)'; Kind = 'Text' },
            @{ Key = 'State'; Label = 'Run when'; Kind = 'Choice'; Choices = @('Exists', 'NotExists', 'Equals', 'NotEquals', 'VersionLessThan', 'VersionAtLeast') },
            @{ Key = 'Value'; Label = 'Compare with'; Kind = 'Text' }) }
    PowerShell = @{ Help = 'Your own test. The condition passes when the last thing the script outputs is true.'
        Fields = @(@{ Key = 'Script'; Label = 'Script'; Kind = 'Code' }) }
}

function Get-ODStepSummary($Step) {
    $t = Get-ODGuiValue $Step 'Type'
    switch ($t) {
        'Install'    { return ("{0} {1}" -f (Get-ODGuiValue $Step 'File' '(no file chosen)'), (Get-ODGuiValue $Step 'Parameters' '')).Trim() }
        'Command'    { return Get-ODFirstLine (Get-ODGuiValue $Step 'Command' '') }
        'PowerShell' { return Get-ODFirstLine (Get-ODGuiValue $Step 'Script' '') }
        'FileCopy'   { return "$(Get-ODGuiValue $Step 'Source' '?') -> $(Get-ODGuiValue $Step 'Destination' '?')" }
        'Uninstall'  { return 'Remove ' + (@(Get-ODGuiValue $Step 'Application' @('?')) -join ', ') }
        'Reboot'     { return 'Restart, then continue' }
        'Sleep'      { return "Wait $(Get-ODGuiValue $Step 'Seconds' 10) seconds" }
        'Message'    { return Get-ODFirstLine (Get-ODGuiValue $Step 'Text' '') }
        'Nested'     { return "Run package '$(Get-ODGuiValue $Step 'Package' '?')'" }
        default      { return '' }
    }
}

function Get-ODConditionText($Condition) {
    $t = Get-ODGuiValue $Condition 'Type'
    $v = Get-ODGuiValue $Condition 'Version' ''
    $text = switch ($t) {
        'Architecture' { 'Architecture is ' + (@(Get-ODGuiValue $Condition 'Value' @()) -join ' or ') }
        'OS' {
            $parts = @()
            $pt = @(Get-ODGuiValue $Condition 'ProductType' @())
            if ($pt.Count) { $parts += ($pt -join ' or ') }
            if (Get-ODGuiValue $Condition 'MinVersion') { $parts += "version >= $(Get-ODGuiValue $Condition 'MinVersion')" }
            if (Get-ODGuiValue $Condition 'MaxVersion') { $parts += "version <= $(Get-ODGuiValue $Condition 'MaxVersion')" }
            if (Get-ODGuiValue $Condition 'NameLike')   { $parts += "name like $(Get-ODGuiValue $Condition 'NameLike')" }
            'Windows: ' + ($parts -join ', ')
        }
        'LoggedOnUser' { if ((Get-ODGuiValue $Condition 'State' 'NotLoggedOn') -eq 'LoggedOn') { 'Someone is logged on' } else { 'Nobody is logged on' } }
        'Application' {
            $names = (@(Get-ODGuiValue $Condition 'Name' @('?')) | Select-Object -First 1) -replace '`', ''
            $state = switch (Get-ODGuiValue $Condition 'State' 'Installed') {
                'Installed'           { 'is installed' }
                'NotInstalled'        { 'is not installed' }
                'OlderThan'           { "is older than $v" }
                'NotInstalledOrOlder' { "is missing or older than $v" }
                'AtLeast'             { "is at least $v" }
            }
            "'$names' $state"
        }
        'File'     { "File $(Get-ODGuiValue $Condition 'Path' '?') $(Get-ODGuiValue $Condition 'State' 'Exists') $v".Trim() }
        'Registry' {
            $vn = Get-ODGuiValue $Condition 'ValueName'
            $target = if ($vn) { "$(Get-ODGuiValue $Condition 'Path' '?')\$vn" } else { Get-ODGuiValue $Condition 'Path' '?' }
            "Registry $target $(Get-ODGuiValue $Condition 'State' 'Exists') $(Get-ODGuiValue $Condition 'Value' '')".Trim()
        }
        'PowerShell' { 'PowerShell: ' + (Get-ODFirstLine (Get-ODGuiValue $Condition 'Script' '')) }
        default { "$t" }
    }
    if ((Get-ODGuiValue $Condition 'Managed' $false) -eq $true) { $text += '   (from library)' }
    return $text
}

# ------------------------------------------------------- field builders --
# Builds labelled input controls for a list of field definitions and reads
# them back. Used by the step editor and the condition dialog.

function New-ODFieldControls {
    param(
        [Parameter(Mandatory)] $Panel,
        [Parameter(Mandatory)] [object[]] $Fields,
        [Parameter(Mandatory)] $Data,
        [string] $FilesPath,
        [string] $SelfName
    )
    $Panel.Children.Clear()
    $controls = [ordered]@{}
    foreach ($f in $Fields) {
        $label = New-Object System.Windows.Controls.TextBlock
        $label.Text = $f.Label
        $label.Style = $Panel.FindResource('FieldLabel')
        [void]$Panel.Children.Add($label)
        $value = Get-ODGuiValue $Data $f.Key

        switch ($f.Kind) {
            'Code' {
                $c = New-Object System.Windows.Controls.TextBox
                $c.Style = $Panel.FindResource('Code')
                $c.Height = 260
                $c.Text = "$value"
                [void]$Panel.Children.Add($c)
            }
            { $_ -in 'Multiline', 'Lines' } {
                $c = New-Object System.Windows.Controls.TextBox
                $c.Style = $Panel.FindResource('Multi')
                $c.Height = 76
                $c.Text = if ($f.Kind -eq 'Lines') { (@($value) | Where-Object { $_ }) -join "`r`n" } else { "$value" }
                [void]$Panel.Children.Add($c)
            }
            'Choice' {
                $c = New-Object System.Windows.Controls.ComboBox
                $c.ItemsSource = @($f.Choices)
                $c.SelectedItem = if ($value -and @($f.Choices) -contains "$value") { "$value" } else { $f.Choices[0] }
                [void]$Panel.Children.Add($c)
            }
            'Checks' {
                $c = New-Object System.Windows.Controls.WrapPanel
                $c.Margin = '0,2,0,0'
                foreach ($choice in $f.Choices) {
                    $cb = New-Object System.Windows.Controls.CheckBox
                    $cb.Content = $choice
                    $cb.IsChecked = @($value) -contains $choice
                    [void]$c.Children.Add($cb)
                }
                [void]$Panel.Children.Add($c)
            }
            'File' {
                $dock = New-Object System.Windows.Controls.DockPanel
                $btn = New-Object System.Windows.Controls.Button
                $btn.Content = 'Browse...'
                $btn.Margin = '6,0,0,0'
                [System.Windows.Controls.DockPanel]::SetDock($btn, 'Right')
                $c = New-Object System.Windows.Controls.TextBox
                $c.Text = "$value"
                $btn.Tag = @{ Box = $c; Files = $FilesPath }
                $btn.Add_Click({
                    $info = $this.Tag
                    Invoke-ODSafe {
                        $picked = Select-ODFile -Title 'Choose the installer' -Filter 'Installers (*.msi;*.exe;*.msp;*.msu;*.ps1;*.cmd;*.bat)|*.msi;*.exe;*.msp;*.msu;*.ps1;*.cmd;*.bat|All files (*.*)|*.*'
                        if ($picked.Count -gt 0) {
                            $rel = @(Add-ODPackageFiles -Paths $picked[0] -FilesPath $info.Files)
                            $info.Box.Text = $rel[0]
                            if (Get-Command Update-ODEditorFiles -ErrorAction SilentlyContinue) { Update-ODEditorFiles }
                        }
                    }
                })
                [void]$dock.Children.Add($btn)
                [void]$dock.Children.Add($c)
                [void]$Panel.Children.Add($dock)
            }
            'Package' {
                $c = New-Object System.Windows.Controls.ComboBox
                $c.IsEditable = $true
                $c.ItemsSource = @($script:PackageRows | Where-Object { $_.Name -ne $SelfName } | ForEach-Object { $_.Name })
                $c.Text = "$value"
                [void]$Panel.Children.Add($c)
            }
            default {
                $c = New-Object System.Windows.Controls.TextBox
                $c.Text = if ($null -ne $value) { "$value" } else { '' }
                [void]$Panel.Children.Add($c)
            }
        }
        $controls[$f.Key] = @{ Control = $c; Kind = $f.Kind }
    }
    return $controls
}

function Read-ODFieldControls($Controls, $Data) {
    foreach ($key in @($Controls.Keys)) {
        $e = $Controls[$key]
        $c = $e.Control
        $val = $null
        switch ($e.Kind) {
            'Choice'  { $val = "$($c.SelectedItem)" }
            'Package' { $val = $c.Text.Trim() }
            'Checks'  { $val = @($c.Children | Where-Object { $_.IsChecked } | ForEach-Object { "$($_.Content)" }) }
            'Lines' {
                $lines = @($c.Text -split "`r?`n" | ForEach-Object { $_.Trim() } | Where-Object { $_ })
                $val = if ($lines.Count -eq 1) { $lines[0] } else { $lines }
            }
            'Number' {
                $n = 0
                $val = if ([int]::TryParse($c.Text.Trim(), [ref] $n)) { $n } else { $null }
            }
            'Code'      { $val = $c.Text.TrimEnd() }
            'Multiline' { $val = $c.Text.Trim() }
            default     { $val = $c.Text.Trim() }
        }
        Set-ODGuiValue $Data $key $val
    }
}
