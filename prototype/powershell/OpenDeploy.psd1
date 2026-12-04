@{
    RootModule        = 'OpenDeploy.psm1'
    ModuleVersion     = '0.1.0'
    GUID              = '6f0a3c1e-9b52-4f0e-a6c4-2d7e8b1f5a90'
    Author            = 'OpenDeploy contributors'
    Description       = 'Free, open-source, agentless software deployment for Windows: multi-step packages, conditions, nested packages and a package library built on the WinGet community repository.'
    PowerShellVersion = '5.1'
    FunctionsToExport = @(
        'Get-ODPackage', 'New-ODPackage', 'Test-ODPackage',
        'Resolve-ODTarget', 'Start-ODDeployment', 'Get-ODDeployment',
        'Find-ODLibraryPackage', 'Import-ODLibraryPackage', 'Update-ODLibraryPackage',
        'Start-ODDeploymentJob', 'Get-ODDeploymentJobProgress', 'Receive-ODDeploymentJob', 'Stop-ODDeploymentJob',
        'Get-ODPackageDefinition', 'Save-ODPackage', 'Copy-ODData', 'Get-ODRoot', 'Show-ODConsole'
    )
    CmdletsToExport   = @()
    VariablesToExport = @()
    AliasesToExport   = @()
    PrivateData       = @{
        PSData = @{
            Tags       = @('Deployment', 'SoftwareDeployment', 'WinGet', 'SysAdmin', 'PDQ')
            LicenseUri = 'https://opensource.org/licenses/MIT'
        }
    }
}
