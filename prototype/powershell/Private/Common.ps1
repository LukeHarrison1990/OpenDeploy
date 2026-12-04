# Shared helpers used across the module (not exported).

function Get-ODRoot {
    $root = $env:OPENDEPLOY_ROOT
    if (-not $root) { $root = Join-Path $env:ProgramData 'OpenDeploy' }
    foreach ($sub in 'Packages', 'History', 'bin', 'Cache') {
        $p = Join-Path $root $sub
        if (-not (Test-Path -LiteralPath $p)) { New-Item -ItemType Directory -Path $p -Force | Out-Null }
    }
    return $root
}

function Assert-ODYaml {
    if (-not (Get-Command ConvertFrom-Yaml -ErrorAction SilentlyContinue)) {
        if (Get-Module -ListAvailable -Name powershell-yaml) {
            Import-Module powershell-yaml -ErrorAction Stop
        } else {
            throw "OpenDeploy needs the 'powershell-yaml' module to read packages. Install it once with:  Install-Module powershell-yaml -Scope CurrentUser"
        }
    }
}

# Read a key from a hashtable / ordered dictionary / PSObject, with a default.
function Get-ODValue($Object, [string] $Key, $Default = $null) {
    if ($null -eq $Object) { return $Default }
    if ($Object -is [System.Collections.IDictionary]) {
        # YAML keys may be case-sensitive; match them case-insensitively.
        $match = $null
        if ($Object.Contains($Key)) { $match = $Key }
        else { foreach ($k in $Object.Keys) { if ("$k" -eq $Key) { $match = $k; break } } }
        if ($null -ne $match -and $null -ne $Object[$match] -and "$($Object[$match])" -ne '') { return $Object[$match] }
        return $Default
    }
    $p = $Object.PSObject.Properties[$Key]
    if ($null -eq $p -or $null -eq $p.Value -or "$($p.Value)" -eq '') { return $Default }
    return $p.Value
}

function ConvertTo-ODSafeName([string] $Name) {
    $invalid = [IO.Path]::GetInvalidFileNameChars() -join ''
    $safe = ($Name -replace "[$([regex]::Escape($invalid))]", '_').Trim().TrimEnd('.')
    if (-not $safe) { $safe = 'Package' }
    return $safe
}

function ConvertTo-ODLdapValue([string] $Value) {
    $sb = New-Object System.Text.StringBuilder
    foreach ($c in $Value.ToCharArray()) {
        switch ($c) {
            '\' { [void]$sb.Append('\5c') }
            '*' { [void]$sb.Append('\2a') }
            '(' { [void]$sb.Append('\28') }
            ')' { [void]$sb.Append('\29') }
            default { [void]$sb.Append($c) }
        }
    }
    return $sb.ToString()
}

# Build (or reuse) the runner service executable with the C# compiler that
# ships with .NET Framework 4.x on every Windows machine.
function Get-ODRunnerPath {
    $root = Get-ODRoot
    $exe  = Join-Path $root 'bin\ODRunner.exe'
    $src  = Join-Path $script:ODModuleRoot 'Agent\ODRunner.cs'
    if ((Test-Path -LiteralPath $exe) -and (Get-Item -LiteralPath $exe).LastWriteTimeUtc -ge (Get-Item -LiteralPath $src).LastWriteTimeUtc) {
        return $exe
    }
    $csc = @(
        (Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'),
        (Join-Path $env:windir 'Microsoft.NET\Framework\v4.0.30319\csc.exe')
    ) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (-not $csc) { throw 'Could not find csc.exe from .NET Framework 4.x to build the runner service.' }

    Write-Verbose "Building runner service with $csc"
    $out = & $csc /nologo /target:exe /platform:anycpu "/out:$exe" /reference:System.ServiceProcess.dll $src 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $exe)) {
        throw "Building ODRunner.exe failed:`n$out"
    }
    return $exe
}

$script:ODStepTypes      = 'Install', 'Command', 'PowerShell', 'FileCopy', 'Uninstall', 'Reboot', 'Sleep', 'Message', 'Nested'
$script:ODConditionTypes = 'Architecture', 'OS', 'LoggedOnUser', 'File', 'Registry', 'Application', 'PowerShell'

# Minimal YAML writer for package files. Every string is quoted so versions
# such as '1.10' or '26.06' can never be read back as numbers.
function ConvertTo-ODYamlScalar($Value) {
    if ($null -eq $Value) { return 'null' }
    if ($Value -is [bool]) { if ($Value) { return 'true' } else { return 'false' } }
    if ($Value -is [int] -or $Value -is [long] -or $Value -is [double] -or $Value -is [decimal]) {
        return ([IFormattable]$Value).ToString($null, [Globalization.CultureInfo]::InvariantCulture)
    }
    return "'" + ("$Value" -replace "'", "''") + "'"
}

function Test-ODYamlList($Value) {
    return ($Value -is [System.Collections.IEnumerable]) -and -not ($Value -is [string]) -and -not ($Value -is [System.Collections.IDictionary])
}

function ConvertTo-ODYamlLines($Value, [int] $Indent) {
    $pad = ' ' * $Indent
    if ($Value -is [System.Collections.IDictionary]) {
        foreach ($k in $Value.Keys) {
            $v = $Value[$k]
            if ($v -is [System.Collections.IDictionary]) {
                if ($v.Count -eq 0) { "$pad$k`: {}" } else { "$pad$k`:"; ConvertTo-ODYamlLines $v ($Indent + 2) }
            } elseif (Test-ODYamlList $v) {
                $items = @($v)
                if ($items.Count -eq 0) { "$pad$k`: []" } else { "$pad$k`:"; ConvertTo-ODYamlLines $items ($Indent + 2) }
            } elseif ($v -is [string] -and $v.Contains("`n")) {
                "$pad$k`: |2"     # explicit indent so scripts starting with spaces survive
                foreach ($line in ($v.TrimEnd() -split "`r?`n")) { "$pad  $line" }
            } else {
                "$pad$k`: $(ConvertTo-ODYamlScalar $v)"
            }
        }
        return
    }
    foreach ($item in @($Value)) {
        if ($item -is [System.Collections.IDictionary] -and $item.Count -gt 0) {
            $lines = @(ConvertTo-ODYamlLines $item ($Indent + 2))
            "$pad- " + $lines[0].Substring($Indent + 2)
            if ($lines.Count -gt 1) { $lines[1..($lines.Count - 1)] }
        } elseif (Test-ODYamlList $item) {
            "$pad- [" + ((@($item) | ForEach-Object { ConvertTo-ODYamlScalar $_ }) -join ', ') + ']'
        } else {
            "$pad- $(ConvertTo-ODYamlScalar $item)"
        }
    }
}

function ConvertTo-ODYaml($Data) {
    (@(ConvertTo-ODYamlLines $Data 0) -join "`r`n") + "`r`n"
}
