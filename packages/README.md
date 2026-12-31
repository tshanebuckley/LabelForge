# Packages that aren't on nuget.org

`nuget.config` names this folder as a package source, so these restore like any other package.

| | |
| --- | --- |
| `LabLink*.nupkg` | from [lablink](https://github.com/tshanebuckley/lablink) |
| `LabDomain.nupkg` | **not here either: from [labdomain](https://github.com/tshanebuckley/labdomain)'s release, like the one below** |
| `LabDomain.GitHub.nupkg` | **not here: download it from labdomain's release** (11 MB, git-ignored) |

`LabDomain.GitHub` carries labdomain's Rust library for each system (Android, Windows, macOS, Linux), which is built by
labdomain's own workflow. Take `LabDomain.GitHub.<version>.nupkg` from the release that matches the version in
`src/LabelForge.App/LabelForge.App.csproj` and put it here; a copy built on one computer only has that computer's library
in it, and the app would then fail to look up codes on the phone.

For the version this app asks for now:

    gh release download v0.6.0 -R tshanebuckley/labdomain -p "LabDomain.0.6.0.nupkg" -D packages/
    gh release download v0.6.0 -R tshanebuckley/labdomain -p "LabDomain.GitHub.0.6.0.nupkg" -D packages/

That one holds all six: `runtimes/{android-arm64,android-x64,linux-x64,osx-arm64,osx-x64,win-x64}/native/`.

Both LabDomain packages come from the same release, so one command gets them:

    v=0.4.0
    gh release download "v$v" -R tshanebuckley/labdomain -D packages/ \
      -p "LabDomain.$v.nupkg" -p "LabDomain.GitHub.$v.nupkg"

A locally built `LabDomain.nupkg` is fine for the Core tests, but take both from the release for anything you ship: the
versions have to match, and only the released `LabDomain.GitHub` carries every system's library.
