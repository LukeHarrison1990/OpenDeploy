# Package commands: create, list, load and validate packages.
#
# A package is a folder under <Root>\Packages\<Name>\ containing:
#   package.yaml   - steps, conditions and options
#   files\         - installers and any other files the steps use

function Get-ODPackageDefinition {
    [CmdletBinding()]
    param([Parameter(Mandatory)] [string] $Package)

    Assert-ODYaml
    $root = Get-ODRoot
    $candidates = @()
    if (Test-Path -LiteralPath $Package) {
        $item = Get-Item -LiteralPath $Package
        $candidates += if ($item.PSIsContainer) { Join-Path $item.FullName 'package.yaml' } else { $item.FullName }
    } else {
        $candidates += Join-Path $root "Packages\$(ConvertTo-ODSafeName $Package)\package.yaml"
    }

    $file = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (-not $file) {
        # Fall back to matching the Name inside each package.yaml
        $file = Get-ChildItem -Path (Join-Path $root 'Packages') -Filter package.yaml -Recurse -Depth 1 -ErrorAction SilentlyContinue |
            Where-Object { (ConvertFrom-Yaml (Get-Content -LiteralPath $_.FullName -Raw)).Name -eq $Package } |
            Select-Object -First 1 -ExpandProperty FullName
    }
    if (-not $file) { throw "Package '$Package' not found. Run Get-ODPackage to list packages." }

    $data = ConvertFrom-Yaml (Get-Content -LiteralPath $file -Raw) -Ordered
    if ($null -eq $data) { throw "Package file $file is empty." }
    $dir = Split-Path -Parent $file
    [pscustomobject]@{
        Name      = (Get-ODValue $data 'Name' (Split-Path -Leaf $dir))
        Version   = (Get-ODValue $data 'Version' '')
        Path      = $dir
        File      = $file
        FilesPath = (Join-Path $dir 'files')
        Data      = $data
    }
}

function Get-ODPackage {
    <#
    .SYNOPSIS
        Lists packages in the OpenDeploy repository.
    .EXAMPLE
        Get-ODPackage
    .EXAMPLE
        Get-ODPackage -Name 'Google*'
    #>
    [CmdletBinding()]
    param([string] $Name = '*')

    Assert-ODYaml
    $root = Get-ODRoot
    Get-ChildItem -Path (Join-Path $root 'Packages') -Directory | ForEach-Object {
        $yaml = Join-Path $_.FullName 'package.yaml'
        if (-not (Test-Path -LiteralPath $yaml)) { return }
        try {
            $d = ConvertFrom-Yaml (Get-Content -LiteralPath $yaml -Raw)
            $pkgName = Get-ODValue $d 'Name' $_.Name
            if ($pkgName -notlike $Name) { return }
            [pscustomobject]@{
                PSTypeName  = 'OpenDeploy.Package'
                Name        = $pkgName
                Version     = Get-ODValue $d 'Version' ''
                Steps       = @(Get-ODValue $d 'Steps' @()).Count
                Source      = Get-ODValue $d 'Source' 'Custom'
                Description = Get-ODValue $d 'Description' ''
                Path        = $_.FullName
            }
        } catch {
            Write-Warning "Could not read $yaml : $($_.Exception.Message)"
        }
    }
}

function New-ODPackage {
    <#
    .SYNOPSIS
        Creates a new package folder with a commented template package.yaml.
    .EXAMPLE
        New-ODPackage -Name 'Company Wallpaper'
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string] $Name,
        [string] $Description = '',
        [switch] $Force
    )
    $dir = Join-Path (Get-ODRoot) "Packages\$(ConvertTo-ODSafeName $Name)"
    if ((Test-Path -LiteralPath $dir) -and -not $Force) { throw "Package folder already exists: $dir (use -Force to overwrite package.yaml)" }
    if (-not $PSCmdlet.ShouldProcess($dir, 'Create package')) { return }

    New-Item -ItemType Directory -Path (Join-Path $dir 'files') -Force | Out-Null
    $template = @"
# OpenDeploy package. Put installers and other files in the 'files' folder
# next to this file; step paths are relative to it.
Name: $Name
Version: "1.0"
Description: $Description

Options:
  TimeoutMinutes: 120        # whole deployment, per target
  StepTimeoutMinutes: 60     # default for each step

# Package conditions: if any fails, the target is marked Skipped.
Conditions:
  - Type: OS
    ProductType: [Workstation, Server]

Steps:
  - Name: Install
    Type: Install
    File: setup.msi          # .msi/.msp/.msu get silent switches automatically
    Parameters: ''           # extra arguments (for .exe: the silent switches)
    SuccessCodes: [0, 3010, 1641]
    ErrorMode: Stop          # Stop | Continue

  # - Name: Configure
  #   Type: PowerShell
  #   Script: |
  #     Set-ItemProperty -Path 'HKLM:\SOFTWARE\Example' -Name Setting -Value 1
  #   Conditions:
  #     - Type: Registry
  #       Path: HKLM:\SOFTWARE\Example
  #       State: Exists
"@
    Set-Content -LiteralPath (Join-Path $dir 'package.yaml') -Value $template -Encoding UTF8
    Get-Item -LiteralPath $dir
}

function Test-ODPackage {
    <#
    .SYNOPSIS
        Checks a package for mistakes before it is deployed. Returns a list of
        problems; nothing means the package is valid.
    .EXAMPLE
        Test-ODPackage -Package '7-Zip'
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] [string] $Package,
        [string[]] $Chain = @()
    )
    $def = Get-ODPackageDefinition $Package
    $issues = New-Object System.Collections.Generic.List[string]
    $d = $def.Data
    $steps = @(Get-ODValue $d 'Steps' @())
    if ($steps.Count -eq 0) { $issues.Add("[$($def.Name)] has no steps.") }

    $checkConditions = {
        param($conds, [string] $where)
        foreach ($c in @($conds)) {
            if ($null -eq $c) { continue }
            $t = Get-ODValue $c 'Type'
            if ($t -notin $script:ODConditionTypes) { $issues.Add("$where`: unknown condition type '$t'. Valid: $($script:ODConditionTypes -join ', ')"); continue }
            $need = switch ($t) {
                'Architecture' { 'Value' }
                'File'         { 'Path' }
                'Registry'     { 'Path' }
                'Application'  { 'Name' }
                'PowerShell'   { 'Script' }
                default        { $null }
            }
            if ($need -and -not (Get-ODValue $c $need)) { $issues.Add("$where`: $t condition needs '$need'.") }
            if ($t -eq 'Application' -and (Get-ODValue $c 'State' 'Installed') -in 'OlderThan', 'NotInstalledOrOlder', 'AtLeast' -and -not (Get-ODValue $c 'Version')) {
                $issues.Add("$where`: Application condition with State $(Get-ODValue $c 'State') needs 'Version'.")
            }
            if ($t -eq 'File' -and (Get-ODValue $c 'State' 'Exists') -in 'VersionLessThan', 'VersionAtLeast' -and -not (Get-ODValue $c 'Version')) {
                $issues.Add("$where`: File condition with State $(Get-ODValue $c 'State') needs 'Version'.")
            }
        }
    }

    & $checkConditions (Get-ODValue $d 'Conditions' @()) "[$($def.Name)] package conditions"

    $n = 0
    foreach ($s in $steps) {
        $n++
        $where = "[$($def.Name)] step $n ($(Get-ODValue $s 'Name' (Get-ODValue $s 'Type')))"
        $t = Get-ODValue $s 'Type'
        if ($t -notin $script:ODStepTypes) { $issues.Add("$where`: unknown step type '$t'. Valid: $($script:ODStepTypes -join ', ')"); continue }
        $em = Get-ODValue $s 'ErrorMode' 'Stop'
        if ($em -notin 'Stop', 'Continue') { $issues.Add("$where`: ErrorMode must be Stop or Continue.") }
        switch ($t) {
            'Install' {
                $f = Get-ODValue $s 'File'
                if (-not $f) { $issues.Add("$where`: Install step needs 'File'.") }
                elseif (-not (Test-Path -LiteralPath (Join-Path $def.FilesPath $f))) { $issues.Add("$where`: file '$f' not found in $($def.FilesPath).") }
            }
            'Command'    { if (-not (Get-ODValue $s 'Command')) { $issues.Add("$where`: Command step needs 'Command'.") } }
            'PowerShell' { if (-not (Get-ODValue $s 'Script'))  { $issues.Add("$where`: PowerShell step needs 'Script'.") } }
            'FileCopy' {
                if (-not (Get-ODValue $s 'Source') -or -not (Get-ODValue $s 'Destination')) { $issues.Add("$where`: FileCopy step needs 'Source' and 'Destination'.") }
            }
            'Uninstall' { if (-not (Get-ODValue $s 'Application')) { $issues.Add("$where`: Uninstall step needs 'Application' (Programs and Features name, wildcards allowed).") } }
            'Message'   { if (-not (Get-ODValue $s 'Text')) { $issues.Add("$where`: Message step needs 'Text'.") } }
            'Nested' {
                $child = Get-ODValue $s 'Package'
                if (-not $child) { $issues.Add("$where`: Nested step needs 'Package'.") }
                elseif ($Chain -contains $child -or $child -eq $def.Name) { $issues.Add("$where`: nested package loop via '$child'.") }
                else {
                    try { Test-ODPackage -Package $child -Chain ($Chain + $def.Name) | ForEach-Object { $issues.Add($_) } }
                    catch { $issues.Add("$where`: $($_.Exception.Message)") }
                }
            }
        }
        & $checkConditions (Get-ODValue $s 'Conditions' @()) $where
    }
    $issues
}

# Flatten a package and its nested packages into one ordered list of steps.
# Each package's files go into files\<n> on the target.
function Expand-ODPackage {
    param(
        [Parameter(Mandatory)] $Definition,
        [Parameter(Mandatory)] [AllowEmptyCollection()] [System.Collections.ArrayList] $FileSources,
        [string[]] $Chain = @(),
        [object[]] $InheritedConditions = @()
    )
    $index = $FileSources.Count
    [void]$FileSources.Add($Definition.FilesPath)

    foreach ($s in @(Get-ODValue $Definition.Data 'Steps' @())) {
        if ((Get-ODValue $s 'Enabled' $true) -eq $false) { continue }
        $stepConds = @(Get-ODValue $s 'Conditions' @()) | Where-Object { $null -ne $_ }

        if ((Get-ODValue $s 'Type') -eq 'Nested') {
            $childName = Get-ODValue $s 'Package'
            $child = Get-ODPackageDefinition $childName
            if ($Chain -contains $child.Name) { throw "Nested package loop: $(($Chain + $child.Name) -join ' -> ')" }
            $childConds = @(Get-ODValue $child.Data 'Conditions' @()) | Where-Object { $null -ne $_ }
            Expand-ODPackage -Definition $child -FileSources $FileSources -Chain ($Chain + $child.Name) `
                -InheritedConditions (@($InheritedConditions) + @($stepConds) + @($childConds))
            continue
        }

        $copy = [ordered]@{}
        foreach ($k in $s.Keys) { $copy[$k] = $s[$k] }
        $copy['FilesRoot']  = "files\$index"
        $copy['Package']    = $Definition.Name
        $copy['Conditions'] = @(@($InheritedConditions) + @($stepConds) | Where-Object { $null -ne $_ })
        if (-not $copy.Contains('Name')) { $copy['Name'] = $copy['Type'] }
        [pscustomobject]$copy
    }
}

function Save-ODPackage {
    <#
    .SYNOPSIS
        Writes package data (an ordered dictionary) to a package folder's package.yaml.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] [string] $Path,
        [Parameter(Mandatory)] [System.Collections.IDictionary] $Data
    )
    if (Test-Path -LiteralPath $Path -PathType Leaf) { $Path = Split-Path -Parent $Path }
    New-Item -ItemType Directory -Path (Join-Path $Path 'files') -Force | Out-Null
    $header = "# OpenDeploy package. Edit here or in the OpenDeploy Console.`r`n`r`n"
    Set-Content -LiteralPath (Join-Path $Path 'package.yaml') -Value ($header + (ConvertTo-ODYaml $Data)) -Encoding UTF8 -NoNewline
}

function Copy-ODData {
    # Deep copy of package data, so editors can work on a copy and cancel safely.
    param([Parameter(Mandatory)] $Data)
    Assert-ODYaml
    ConvertFrom-Yaml (ConvertTo-ODYaml $Data) -Ordered
}

function Show-ODConsole {
    <#
    .SYNOPSIS
        Opens the OpenDeploy Console (GUI) in its own window.
    #>
    [CmdletBinding()]
    param()
    $gui = Join-Path $script:ODModuleRoot 'Gui\OpenDeployConsole.ps1'
    $ps = Join-Path $env:windir 'System32\WindowsPowerShell\v1.0\powershell.exe'
    Start-Process -FilePath $ps -ArgumentList @('-NoProfile', '-STA', '-ExecutionPolicy', 'Bypass', '-WindowStyle', 'Hidden', '-File', "`"$gui`"")
}
