# OpenDeploy - free, open-source, agentless software deployment for Windows.
$script:ODModuleRoot = $PSScriptRoot

foreach ($folder in 'Private', 'Public') {
    foreach ($file in Get-ChildItem -Path (Join-Path $PSScriptRoot $folder) -Filter *.ps1) {
        . $file.FullName
    }
}

# Friendly default table columns
Update-TypeData -TypeName OpenDeploy.TargetResult -DefaultDisplayPropertySet Computer, Status, RebootRequired, DurationSeconds, Message -Force
Update-TypeData -TypeName OpenDeploy.Deployment   -DefaultDisplayPropertySet Id, Package, PackageVersion, Started, Targets, Success, Failed, Offline -Force
Update-TypeData -TypeName OpenDeploy.Package      -DefaultDisplayPropertySet Name, Version, Steps, Source -Force

Export-ModuleMember -Function @(
    'Get-ODPackage', 'New-ODPackage', 'Test-ODPackage',
    'Resolve-ODTarget', 'Start-ODDeployment', 'Get-ODDeployment',
    'Find-ODLibraryPackage', 'Import-ODLibraryPackage', 'Update-ODLibraryPackage',
        'Start-ODDeploymentJob', 'Get-ODDeploymentJobProgress', 'Receive-ODDeploymentJob', 'Stop-ODDeploymentJob',
        'Get-ODPackageDefinition', 'Save-ODPackage', 'Copy-ODData', 'Get-ODRoot', 'Show-ODConsole'
)
