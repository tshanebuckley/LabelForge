# Packages that aren't on nuget.org

`nuget.config` names this folder as a package source, so these restore like any other package.

| | |
| --- | --- |
| `LabLink*.nupkg` | from [lablink](https://github.com/tshanebuckley/lablink) |
| `LabDomain.nupkg` | the vocabulary shared with labtrack, from [labdomain](https://github.com/tshanebuckley/labdomain) |
| `LabDomain.GitHub.nupkg` | **not here: download it from labdomain's release** (11 MB, git-ignored) |

`LabDomain.GitHub` carries labdomain's Rust library for each system (Android, Windows, macOS, Linux), which is built by
labdomain's own workflow. Take `LabDomain.GitHub.<version>.nupkg` from the release that matches the version in
`src/LabelForge.App/LabelForge.App.csproj` and put it here; a copy built on one computer only has that computer's library
in it, and the app would then fail to look up codes on the phone.

For the version this app asks for now:

    gh release download v0.3.0 -R tshanebuckley/labdomain -p "LabDomain.GitHub.0.3.0.nupkg" -D packages/

That one holds all six: `runtimes/{android-arm64,android-x64,linux-x64,osx-arm64,osx-x64,win-x64}/native/`.
