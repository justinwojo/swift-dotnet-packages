# Toolchain pairings

One file per supported .NET + Xcode pairing. Each is the single record of that pairing for
this repository: `scripts/use-toolchain.sh` selects a shell's toolchain from it, the Nuke
harness reads it for paths, simulators and engines, and `Directory.Build.props` derives
the target frameworks and copy labels from the pairing name alone.

| Field | Meaning |
|---|---|
| `pairing` | the name; must match the file name |
| `sdkVersion`, `workloadVersion` | exact .NET SDK and workload set (written to `global.json`, roll-forward disabled) |
| `dotnetRoot` | the dotnet root holding that SDK (`~` expands) |
| `developerDirectory`, `xcodeVersion` | the Xcode the pairing builds and runs with (`DEVELOPER_DIR`) |
| `ciRunner` | the GitHub Actions runner image that carries this pairing's Xcode (`macos-26` for Xcode 26.3, `xcode-27` for Xcode 27.2) |
| `targetFramework`, `tfmPlatformVersion` | the build TFM (`net10.0-ios`, `net10.0-ios27.2`, `net11.0-ios27.2`); `tfmPlatformVersion` is empty on net10-xcode26 because an explicit 26.0 selects a workload pack that demands Xcode 26.0 exactly; must agree with `Directory.Build.props` |
| `platformLabel` | the platform version of the package copy (`lib/net10.0-ios26.0/`, `lib/net10.0-ios27.2/`, `lib/net11.0-ios27.2/`); the merge requires exactly these |
| `engines` | what the pairing's simulator, tvOS and Mac Catalyst apps run on: `mono` (.NET 10), or `coreclr-interpreter` (.NET 11 Debug) and `coreclr-r2r` (.NET 11 Release). The regression matrix runs one cell per engine and checks the built bundle proves it. |
| `simRuntimes`, `tvSimRuntimes` | simulator runtimes of that Xcode, preferred first |

The versions mirror the SwiftBindings SDK's own toolchain profiles; bump them together.

## Packages that need a newer Xcode

A package for a framework that first ships in a newer SDK does not exist on the older
pairings. Its package csproj declares the oldest Xcode it builds with:

```xml
<SwiftBindingsMinimumXcode>27.0</SwiftBindingsMinimumXcode>
```

The value is `major.minor` and unconditional. It applies to the whole library directory (the harness, CI and release work per library), so in a multi-product library every product takes the strictest floor any product declares. Every consumer reads this one property, and
nothing else decides where a package exists:

| Reader | On a pairing whose `xcodeVersion` is older |
|---|---|
| `Directory.Build.targets` | restore, build and pack stop with `SWIFTPKG001`, naming the pairing and the Xcode it needs |
| `RegressionValidate` | plans no cells and lists the package as **not applicable** with its reason (matrix row `N/A`, `notApplicable[]` in the artifact). That is neither a failure nor missing coverage; a run with only N/A packages is verdict `NOT-APPLICABLE`, exit 0 |
| `PackAllPairings` / `MergePackages` | skip the pairing; the merge runs on the oldest applicable pairing, requires every applicable copy and refuses a copy from an inapplicable one |
| `ListChangedLibraries --json`, `ci.yml`, `release.yml` | build, pack, test and consume only on the applicable pairings; merge on the oldest of them |

`dotnet nuke TestPairingApplicability` (part of `TestHarness`) covers the reader, the
verdicts and the merge checks. `SwiftBindingsXcodeVersion` in `Directory.Build.props`
must agree with each pairing's `xcodeVersion`; the self-test checks that too.
