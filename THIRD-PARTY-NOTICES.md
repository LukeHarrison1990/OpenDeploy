# Third-party notices

OpenDeploy uses or includes the following. Each keeps its own licence.

| Component | Used for | Licence |
|---|---|---|
| [YamlDotNet](https://github.com/aaubry/YamlDotNet) | Reading package files and WinGet manifests | MIT |
| [WinGet community repository](https://github.com/microsoft/winget-pkgs) | Package library data, downloaded at run time; a few manifests are copied under `tests/OpenDeploy.Core.Tests/Fixtures/winget` as test data | MIT |
| [ASP.NET Core Negotiate authentication](https://github.com/dotnet/aspnetcore) | Windows sign-in for consoles on other computers | MIT |
| [WiX Toolset](https://github.com/wixtoolset/wix) | Building the installer; its standard dialogs and helper actions are part of the MSI | MS-RL |
| [WiX Toolset DTF](https://github.com/wixtoolset/wix) | The installer's service account check | MS-RL |
| [xUnit.net](https://github.com/xunit/xunit) | Tests only | Apache 2.0 |

Installers downloaded by the package library come from each software vendor and are covered by that vendor's own licence.
