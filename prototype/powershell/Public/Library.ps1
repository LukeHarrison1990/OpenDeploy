# Package library backed by the WinGet community repository
# (github.com/microsoft/winget-pkgs, MIT licence). Manifests give the
# installer URL, SHA256 hash, installer type and silent switches, which is
# everything needed to build a silent OpenDeploy package.

$script:ODWinGetRaw = 'https://raw.githubusercontent.com/microsoft/winget-pkgs/master'
$script:ODWinGetApi = 'https://api.github.com/repos/microsoft/winget-pkgs/contents'

function Initialize-ODWeb {
    # Windows PowerShell 5.1 defaults to old TLS versions
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
}

function Invoke-ODGitHub([string] $Url, [switch] $Raw) {
    Initialize-ODWeb
    $headers = @{ 'User-Agent' = 'OpenDeploy' }
    if ($env:GITHUB_TOKEN -and -not $Raw) { $headers['Authorization'] = "Bearer $env:GITHUB_TOKEN" }
    try {
        if ($Raw) { return (Invoke-WebRequest -Uri $Url -Headers $headers -UseBasicParsing).Content }
        return Invoke-RestMethod -Uri $Url -Headers $headers
    } catch {
        $code = $null
        try { $code = [int]$_.Exception.Response.StatusCode } catch { }
        if ($code -eq 404) { return $null }
        if ($code -eq 403) { throw "GitHub refused the request (rate limit is 60 lookups an hour without a token). Set `$env:GITHUB_TOKEN to a personal access token to raise it. $Url" }
        throw
    }
}

function Get-ODWinGetPath([string] $Id) {
    if ($Id -notmatch '^[^.\s]+(\.[^.\s]+)+$') { throw "'$Id' doesn't look like a WinGet package ID (for example Google.Chrome)." }
    'manifests/{0}/{1}' -f $Id.Substring(0, 1).ToLowerInvariant(), ($Id -replace '\.', '/')
}

function Compare-ODLibraryVersion([string] $A, [string] $B) {
    $pa = @([regex]::Matches($A, '\d+') | ForEach-Object { [long]$_.Value })
    $pb = @([regex]::Matches($B, '\d+') | ForEach-Object { [long]$_.Value })
    for ($i = 0; $i -lt [Math]::Max($pa.Count, $pb.Count); $i++) {
        $x = if ($i -lt $pa.Count) { $pa[$i] } else { 0 }
        $y = if ($i -lt $pb.Count) { $pb[$i] } else { 0 }
        if ($x -ne $y) { return [Math]::Sign($x - $y) }
    }
    return 0
}

function Get-ODWinGetManifest {
    param([Parameter(Mandatory)] [string] $Id, [string] $Version)
    Assert-ODYaml
    $base = Get-ODWinGetPath $Id

    if ($Version) {
        $candidates = @($Version)
    } else {
        $listing = Invoke-ODGitHub "$script:ODWinGetApi/$base"
        if (-not $listing) { throw "WinGet package '$Id' not found. IDs are case-sensitive; try Find-ODLibraryPackage." }
        # Folders here are versions, plus sub-packages (e.g. Google.Chrome.Beta) - try newest first.
        $dirs = @($listing | Where-Object { $_.type -eq 'dir' -and $_.name -match '^\d' } | Select-Object -ExpandProperty name)
        $sorted = New-Object System.Collections.Generic.List[string]
        foreach ($d in $dirs) {
            $pos = 0
            while ($pos -lt $sorted.Count -and (Compare-ODLibraryVersion $sorted[$pos] $d) -ge 0) { $pos++ }
            $sorted.Insert($pos, $d)
        }
        $candidates = @($sorted | Select-Object -First 5)
        if ($candidates.Count -eq 0) { throw "No versions found for '$Id'." }
    }

    foreach ($v in $candidates) {
        $installerYaml = Invoke-ODGitHub "$script:ODWinGetRaw/$base/$v/$Id.installer.yaml" -Raw
        if (-not $installerYaml) { continue }
        $installer = ConvertFrom-Yaml $installerYaml -Ordered

        # Friendly name and publisher from the default locale manifest
        $locale = $null
        $versionYaml = Invoke-ODGitHub "$script:ODWinGetRaw/$base/$v/$Id.yaml" -Raw
        if ($versionYaml) {
            $vm = ConvertFrom-Yaml $versionYaml
            $dl = Get-ODValue $vm 'DefaultLocale' 'en-US'
            $localeYaml = Invoke-ODGitHub "$script:ODWinGetRaw/$base/$v/$Id.locale.$dl.yaml" -Raw
            if ($localeYaml) { $locale = ConvertFrom-Yaml $localeYaml }
        }
        return [pscustomobject]@{
            Id          = $Id
            Version     = [string](Get-ODValue $installer 'PackageVersion' $v)
            Name        = Get-ODValue $locale 'PackageName' $Id
            Publisher   = Get-ODValue $locale 'Publisher' ''
            Description = Get-ODValue $locale 'ShortDescription' ''
            Installer   = $installer
        }
    }
    throw "Could not read an installer manifest for '$Id'$(if ($Version) { " version $Version" })."
}

# Merge top-level defaults into each installer entry and pick the best one.
function Select-ODWinGetInstaller {
    param(
        [Parameter(Mandatory)] $Manifest,
        [ValidateSet('x64', 'x86', 'arm64')] [string] $Architecture = 'x64',
        [ValidateSet('msi', 'exe')] [string] $PreferType = 'msi',
        [string] $Locale = 'en-US'
    )
    $inherit = 'InstallerType', 'Scope', 'InstallerSwitches', 'InstallerSuccessCodes', 'ExpectedReturnCodes',
               'ProductCode', 'AppsAndFeaturesEntries', 'Platform', 'MinimumOSVersion', 'InstallerLocale',
               'NestedInstallerType', 'InstallModes'
    $archRank = switch ($Architecture) {
        'x64'   { @{ x64 = 0; neutral = 1; x86 = 2 } }
        'x86'   { @{ x86 = 0; neutral = 1 } }
        'arm64' { @{ arm64 = 0; neutral = 1; x64 = 2; x86 = 3 } }
    }
    $candidates = foreach ($raw in @(Get-ODValue $Manifest 'Installers' @())) {
        $i = [ordered]@{}
        foreach ($k in $inherit) { $v = Get-ODValue $Manifest $k; if ($null -ne $v) { $i[$k] = $v } }
        foreach ($k in $raw.Keys) {
            if ($k -eq 'InstallerSwitches' -and $i.Contains('InstallerSwitches')) {
                $merged = [ordered]@{}
                foreach ($sk in $i['InstallerSwitches'].Keys) { $merged[$sk] = $i['InstallerSwitches'][$sk] }
                foreach ($sk in $raw[$k].Keys) { $merged[$sk] = $raw[$k][$sk] }
                $i[$k] = $merged
            } else { $i[$k] = $raw[$k] }
        }

        $type  = "$(Get-ODValue $i 'InstallerType')".ToLowerInvariant()
        $arch  = "$(Get-ODValue $i 'Architecture')".ToLowerInvariant()
        $scope = "$(Get-ODValue $i 'Scope')".ToLowerInvariant()
        $plat  = @(Get-ODValue $i 'Platform' @())
        $silent = Get-ODValue (Get-ODValue $i 'InstallerSwitches' @{}) 'Silent'

        if (-not $archRank.ContainsKey($arch)) { continue }
        if ($scope -eq 'user') { continue }                        # runs as SYSTEM, so machine-wide only
        if ($plat.Count -gt 0 -and $plat -notcontains 'Windows.Desktop') { continue }
        if ($type -notin 'msi', 'wix', 'burn', 'nullsoft', 'inno', 'exe') { continue }   # zip/msix/portable not supported yet
        if ($type -eq 'exe' -and -not $silent) { continue }        # no known silent switch

        if ($PreferType -eq 'msi') {
            $typeRank = if ($type -in 'msi', 'wix') { 0 } elseif ($type -in 'nullsoft', 'inno', 'burn') { 1 } else { 2 }
        } else {
            $typeRank = if ($type -in 'msi', 'wix') { 1 } else { 0 }
        }
        $loc = "$(Get-ODValue $i 'InstallerLocale')"
        $locRank = if ($loc -eq $Locale) { 0 } elseif (-not $loc) { 1 } elseif ($loc -like 'en*') { 2 } else { 3 }
        $scopeRank = if ($scope -eq 'machine') { 0 } else { 1 }

        [pscustomobject]@{
            Rank      = ($archRank[$arch] * 1000) + ($typeRank * 100) + ($locRank * 10) + $scopeRank
            Installer = $i
        }
    }
    $best = @($candidates) | Sort-Object Rank | Select-Object -First 1
    if (-not $best) {
        throw "No installer suitable for silent machine-wide deployment on $Architecture (needs MSI, or an EXE with known silent switches; user-scope, MSIX and ZIP installers aren't supported yet)."
    }
    return $best.Installer
}

function Get-ODInstallerArguments($Installer) {
    $type = "$(Get-ODValue $Installer 'InstallerType')".ToLowerInvariant()
    $sw = Get-ODValue $Installer 'InstallerSwitches' @{}
    $silent = Get-ODValue $sw 'Silent'
    $custom = Get-ODValue $sw 'Custom' ''
    $arguments = switch ($type) {
        { $_ -in 'msi', 'wix' } { '' }   # the Install step adds /qn /norestart for .msi files
        'nullsoft' { if ($silent) { $silent } else { '/S' } }
        'inno' {
            $a = if ($silent) { $silent } else { '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-' }
            if ("$(Get-ODValue $Installer 'Scope')" -eq 'machine' -and "$a $custom" -notmatch 'ALLUSERS') { $a += ' /ALLUSERS' }
            $a
        }
        'burn' { if ($silent) { $silent } else { '/quiet /norestart' } }
        default { $silent }
    }
    # Drop exact duplicate switches (silent and custom switches sometimes overlap)
    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $tokens = @(("$arguments $custom").Trim() -split '\s+' | Where-Object { $_ -and $seen.Add($_) })
    return ($tokens -join ' ')
}

function Get-ODInstallerSuccessCodes($Installer) {
    $codes = New-Object System.Collections.Generic.List[long]
    foreach ($c in 0, 3010, 1641) { $codes.Add($c) }
    foreach ($c in @(Get-ODValue $Installer 'InstallerSuccessCodes' @())) { if ($null -ne $c -and -not $codes.Contains([long]$c)) { $codes.Add([long]$c) } }
    foreach ($e in @(Get-ODValue $Installer 'ExpectedReturnCodes' @())) {
        $resp = Get-ODValue $e 'ReturnResponse'
        $code = Get-ODValue $e 'InstallerReturnCode'
        if ($null -ne $code -and $resp -in 'alreadyInstalled', 'rebootRequiredToFinish', 'rebootInitiated' -and -not $codes.Contains([long]$code)) {
            $codes.Add([long]$code)
        }
    }
    return @($codes)
}

function Save-ODInstaller {
    param([Parameter(Mandatory)] $Installer, [Parameter(Mandatory)] [string] $Destination)
    Initialize-ODWeb
    $url = Get-ODValue $Installer 'InstallerUrl'
    $uri = [uri]$url
    $name = [uri]::UnescapeDataString($uri.Segments[-1]).Trim('/')
    $name = ConvertTo-ODSafeName $name
    $type = "$(Get-ODValue $Installer 'InstallerType')".ToLowerInvariant()
    $wantExt = if ($type -in 'msi', 'wix') { '.msi' } else { '.exe' }
    if ([IO.Path]::GetExtension($name).ToLowerInvariant() -ne $wantExt) { $name += $wantExt }

    $path = Join-Path $Destination $name
    $tmp = "$path.download"
    Write-Verbose "Downloading $url"
    $old = $ProgressPreference; $ProgressPreference = 'SilentlyContinue'   # progress bar makes 5.1 downloads very slow
    try {
        Invoke-WebRequest -Uri $url -OutFile $tmp -UseBasicParsing -UserAgent 'OpenDeploy/0.1 (+https://github.com/microsoft/winget-pkgs)'
    } finally { $ProgressPreference = $old }

    $expected = Get-ODValue $Installer 'InstallerSha256'
    if ($expected) {
        $actual = (Get-FileHash -LiteralPath $tmp -Algorithm SHA256).Hash
        if ($actual -ne $expected.ToUpperInvariant()) {
            Remove-Item -LiteralPath $tmp -Force
            throw "SHA256 mismatch for $name (expected $expected, got $actual). The download was discarded."
        }
    } else {
        Write-Warning "The manifest has no SHA256 hash for $name, so the download could not be verified."
    }
    if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
    Move-Item -LiteralPath $tmp -Destination $path
    return $name
}

function New-ODManagedParts {
    param($Meta, $Installer, [string] $FileName, [switch] $NoVersionCheck)
    $arch = "$(Get-ODValue $Installer 'Architecture')".ToLowerInvariant()
    $conditions = New-Object System.Collections.ArrayList
    if ($arch -in 'x64', 'arm64') {
        [void]$conditions.Add([ordered]@{ Type = 'Architecture'; Value = @($arch); Managed = $true })
    }
    $minOs = Get-ODValue $Installer 'MinimumOSVersion'
    if ($minOs -and (Compare-ODLibraryVersion $minOs '10.0.0.0') -gt 0) {
        [void]$conditions.Add([ordered]@{ Type = 'OS'; MinVersion = "$minOs"; Managed = $true })
    }
    if (-not $NoVersionCheck) {
        $arp = @(Get-ODValue $Installer 'AppsAndFeaturesEntries' @()) | Select-Object -First 1
        $displayName = Get-ODValue $arp 'DisplayName' $Meta.Name
        $displayVersion = Get-ODValue $arp 'DisplayVersion' $Meta.Version
        # Locale suffixes like "(en-US)" differ from what Windows registers, e.g. "Mozilla Firefox (x64 en-US)"
        $base = [System.Management.Automation.WildcardPattern]::Escape(($displayName -replace '\s*\([a-z]{2}(-[A-Za-z]{2,4})?\)$', ''))
        [void]$conditions.Add([ordered]@{
            Type    = 'Application'
            Name    = @($base, "$base *", "$base.*")   # exact, "Name 1.2 (x64)", "Name.1.2" - but not "NameSomethingElse"
            State   = 'NotInstalledOrOlder'
            Version = "$displayVersion"
            Managed = $true
        })
    }
    $step = [ordered]@{
        Name         = "Install $($Meta.Name) $($Meta.Version)"
        Type         = 'Install'
        File         = $FileName
        Parameters   = (Get-ODInstallerArguments $Installer)
        SuccessCodes = (Get-ODInstallerSuccessCodes $Installer)
        ErrorMode    = 'Stop'
        Managed      = $true
    }
    return @{ Conditions = @($conditions); Step = $step }
}

function Save-ODPackageYaml([string] $Path, $Data) {
    $header = @"
# OpenDeploy package generated from the WinGet community repository.
# Items marked 'Managed: true' are rewritten by Update-ODLibraryPackage;
# add your own steps and conditions freely (comments are not preserved on update).

"@
    Set-Content -LiteralPath $Path -Value ($header + (ConvertTo-ODYaml $Data)) -Encoding UTF8
}

function Find-ODLibraryPackage {
    <#
    .SYNOPSIS
        Searches the WinGet community repository for packages to import.
        With no query, lists the curated popular packages.
    .EXAMPLE
        Find-ODLibraryPackage chrome
    .EXAMPLE
        Find-ODLibraryPackage            # popular packages
    #>
    [CmdletBinding()]
    param([Parameter(Position = 0)] [string] $Query)

    $popularFile = Join-Path $script:ODModuleRoot 'Library\popular.json'
    $popular = @(Get-Content -LiteralPath $popularFile -Raw | ConvertFrom-Json)
    if (-not $Query) {
        return $popular | ForEach-Object { [pscustomobject]@{ Id = $_.Id; Name = $_.Name; Category = $_.Category; Source = 'popular' } }
    }

    if (Get-Command Find-WinGetPackage -ErrorAction SilentlyContinue) {
        return Find-WinGetPackage -Query $Query -Source winget | ForEach-Object {
            [pscustomobject]@{ Id = $_.Id; Name = $_.Name; Version = $_.Version; Source = 'winget' }
        }
    }

    $winget = Get-Command winget.exe -ErrorAction SilentlyContinue
    if ($winget) {
        $lines = & $winget.Source search --query $Query --source winget --accept-source-agreements 2>$null
        $header = $lines | Where-Object { $_ -match '^\s*Name\s+Id\s+Version' } | Select-Object -First 1
        if ($header) {
            $header = $header.TrimStart()
            $idCol = $header.IndexOf(' Id ') + 1
            $verCol = $header.IndexOf(' Version') + 1
            $m = [regex]::Match($header.Substring($verCol), '\s{2,}\S')
            $nextCol = if ($m.Success) { $verCol + $m.Index + $m.Length - 1 } else { [int]::MaxValue }
            $start = [array]::IndexOf($lines, ($lines | Where-Object { $_ -match '^-{5,}' } | Select-Object -First 1)) + 1
            return $lines[$start..($lines.Count - 1)] | Where-Object { $_.Length -gt $verCol } | ForEach-Object {
                $l = $_
                [pscustomobject]@{
                    Id      = $l.Substring($idCol, $verCol - $idCol).Trim()
                    Name    = $l.Substring(0, $idCol).Trim()
                    Version = $l.Substring($verCol, [Math]::Min($l.Length, $nextCol) - $verCol).Trim()
                    Source  = 'winget'
                }
            }
        }
    }

    Write-Warning 'winget is not available on this machine, so only the popular list was searched. Find any package ID at https://winget.run or https://winstall.app and pass it to Import-ODLibraryPackage.'
    $popular | Where-Object { $_.Name -like "*$Query*" -or $_.Id -like "*$Query*" } |
        ForEach-Object { [pscustomobject]@{ Id = $_.Id; Name = $_.Name; Category = $_.Category; Source = 'popular' } }
}

function Import-ODLibraryPackage {
    <#
    .SYNOPSIS
        Creates a ready-to-deploy package from the WinGet community repository:
        picks a silent machine-wide installer, downloads it, checks its SHA256
        hash and writes package.yaml with the right switches and conditions.
    .EXAMPLE
        Import-ODLibraryPackage -Id Google.Chrome
    .EXAMPLE
        Import-ODLibraryPackage -Id 7zip.7zip -PreferType exe -Architecture x86
    .EXAMPLE
        'Mozilla.Firefox', 'VideoLAN.VLC', 'Notepad++.Notepad++' | Import-ODLibraryPackage
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory, ValueFromPipeline, ValueFromPipelineByPropertyName)] [string] $Id,
        [string] $Version,
        [string] $Name,
        [ValidateSet('x64', 'x86', 'arm64')] [string] $Architecture = 'x64',
        [ValidateSet('msi', 'exe')] [string] $PreferType = 'msi',
        [string] $Locale = 'en-US',
        [switch] $NoVersionCheck,
        [switch] $Force
    )
    process {
        $meta = Get-ODWinGetManifest -Id $Id -Version $Version
        $inst = Select-ODWinGetInstaller -Manifest $meta.Installer -Architecture $Architecture -PreferType $PreferType -Locale $Locale
        $pkgName = if ($Name) { $Name } else { $meta.Name }
        $dir = Join-Path (Get-ODRoot) "Packages\$(ConvertTo-ODSafeName $pkgName)"
        if ((Test-Path -LiteralPath $dir) -and -not $Force) {
            throw "Package '$pkgName' already exists. Use Update-ODLibraryPackage to update it, or -Force to replace it."
        }
        if (-not $PSCmdlet.ShouldProcess("$Id $($meta.Version) ($($inst.InstallerType), $($inst.Architecture))", "Import as package '$pkgName'")) { return }

        if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
        $files = Join-Path $dir 'files'
        New-Item -ItemType Directory -Path $files -Force | Out-Null
        try {
            $fileName = Save-ODInstaller -Installer $inst -Destination $files
        } catch {
            Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
            throw
        }
        $parts = New-ODManagedParts -Meta $meta -Installer $inst -FileName $fileName -NoVersionCheck:$NoVersionCheck

        $data = [ordered]@{
            Name          = $pkgName
            Version       = $meta.Version
            Description   = $meta.Description
            Publisher     = $meta.Publisher
            Source        = 'winget'
            WinGetId      = $Id
            Architecture  = $Architecture
            PreferType    = $PreferType
            Locale        = $Locale
            VersionCheck  = (-not $NoVersionCheck)
            InstallerType = "$($inst.InstallerType)"
            Updated       = (Get-Date).ToString('yyyy-MM-dd')
            Options       = [ordered]@{ TimeoutMinutes = 60; StepTimeoutMinutes = 45 }
            Conditions    = $parts.Conditions
            Steps         = @($parts.Step)
        }
        Save-ODPackageYaml (Join-Path $dir 'package.yaml') $data

        [pscustomobject]@{
            PSTypeName    = 'OpenDeploy.Package'
            Name          = $pkgName
            Version       = $meta.Version
            Steps         = 1
            Source        = "winget:$Id"
            InstallerType = "$($inst.InstallerType)"
            File          = $fileName
            Parameters    = $parts.Step.Parameters
            Path          = $dir
        }
    }
}

function Update-ODLibraryPackage {
    <#
    .SYNOPSIS
        Checks library packages for newer versions in WinGet and updates them in
        place, keeping any steps and conditions you added yourself.
    .EXAMPLE
        Update-ODLibraryPackage -All
    .EXAMPLE
        Update-ODLibraryPackage -Name 'Google Chrome' -WhatIf
    #>
    [CmdletBinding(SupportsShouldProcess, DefaultParameterSetName = 'ByName')]
    param(
        [Parameter(Mandatory, ParameterSetName = 'ByName', ValueFromPipelineByPropertyName)] [string] $Name,
        [Parameter(Mandatory, ParameterSetName = 'All')] [switch] $All,
        [switch] $Force
    )
    process {
        $names = if ($All) { Get-ODPackage | Where-Object Source -eq 'winget' | Select-Object -ExpandProperty Name } else { @($Name) }
        foreach ($n in $names) {
            try {
                $def = Get-ODPackageDefinition $n
                $d = $def.Data
                $id = Get-ODValue $d 'WinGetId'
                if (-not $id) { Write-Warning "'$n' was not imported from the library; skipping."; continue }

                $meta = Get-ODWinGetManifest -Id $id
                $current = "$(Get-ODValue $d 'Version' '0')"
                $newer = (Compare-ODLibraryVersion $meta.Version $current) -gt 0
                $result = [pscustomobject]@{ Name = $def.Name; WinGetId = $id; Current = $current; Latest = $meta.Version; UpdateAvailable = $newer; Updated = $false }
                if (-not $newer -and -not $Force) { $result; continue }
                if (-not $PSCmdlet.ShouldProcess($def.Name, "Update $current -> $($meta.Version)")) { $result; continue }

                $inst = Select-ODWinGetInstaller -Manifest $meta.Installer -Architecture (Get-ODValue $d 'Architecture' 'x64') `
                    -PreferType (Get-ODValue $d 'PreferType' 'msi') -Locale (Get-ODValue $d 'Locale' 'en-US')
                $fileName = Save-ODInstaller -Installer $inst -Destination $def.FilesPath
                $parts = New-ODManagedParts -Meta $meta -Installer $inst -FileName $fileName -NoVersionCheck:(-not (Get-ODValue $d 'VersionCheck' $true))

                # Replace managed items, keep the user's own ones in place
                $oldFiles = @()
                $steps = foreach ($s in @(Get-ODValue $d 'Steps' @())) {
                    if ((Get-ODValue $s 'Managed' $false) -eq $true) { $oldFiles += Get-ODValue $s 'File'; $parts.Step } else { $s }
                }
                $conds = @(@(Get-ODValue $d 'Conditions' @()) | Where-Object { $_ -and (Get-ODValue $_ 'Managed' $false) -ne $true }) + @($parts.Conditions)
                $d['Steps'] = @($steps)
                $d['Conditions'] = @($conds)
                $d['Version'] = $meta.Version
                $d['InstallerType'] = "$($inst.InstallerType)"
                $d['Updated'] = (Get-Date).ToString('yyyy-MM-dd')
                Save-ODPackageYaml $def.File $d

                foreach ($f in $oldFiles | Where-Object { $_ -and $_ -ne $fileName }) {
                    Remove-Item -LiteralPath (Join-Path $def.FilesPath $f) -Force -ErrorAction SilentlyContinue
                }
                $result.Updated = $true
                $result
            } catch {
                Write-Warning "Could not update '$n': $($_.Exception.Message)"
            }
        }
    }
}
