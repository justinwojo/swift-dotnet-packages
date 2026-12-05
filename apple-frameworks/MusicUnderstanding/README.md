# SwiftBindings.Apple.MusicUnderstanding

Native .NET bindings for Apple's [MusicUnderstanding](https://developer.apple.com/documentation/musicunderstanding) framework: on-device analysis of music audio for rhythm (tempo, beats, bars), key, loudness, pace, song structure and instrument activity. These are not Objective-C proxy wrappers; they use .NET's native Swift interop for direct calls into Swift APIs from C#.

> 📖 **[Full usage guide →](https://github.com/justinwojo/swift-dotnet-packages/wiki/MusicUnderstanding)** — sessions, the six analysis types, typed results, streaming loudness, cancellation and errors, with the exact C# names emitted by the generator.

## Installation

```
dotnet add package SwiftBindings.Apple.MusicUnderstanding
```

## Requirements

- **Xcode 27.2 or later with .NET 10, or Xcode 27.2 with .NET 11.** Install the .NET workload released for your Xcode version (see [Choosing .NET and Xcode](https://github.com/justinwojo/swift-dotnet-bindings/wiki/Choosing-a-Toolchain)). MusicUnderstanding first ships in the Xcode 27 SDKs, so this package includes only Xcode 27.2 builds (`net10.0-ios27.2`, `net10.0-tvos27.2`, `net11.0-ios27.2`, `net11.0-tvos27.2`). There is no Xcode 26 build, so a .NET 10 app on Xcode 26 cannot restore it (`NU1202`).
- **Target framework: `net10.0-ios27.2` / `net10.0-tvos27.2`** (or the `net11.0-` equivalents). This is the compile-SDK pin, not your app's deployment minimum. An app built with Xcode 27.2 can also use versionless `net10.0-ios` or `net10.0-tvos`, which restores the 27.2 build. A .NET 10 class library with a versionless target framework compiles against platform 26.0 and fails restore with `NU1202`, so pin 27.2 there.
- **iOS 27.0 / tvOS 27.0 or later at runtime.** Every MusicUnderstanding API is 27.0+, and the generated members carry `[SupportedOSPlatform("ios27.0")]` / `[SupportedOSPlatform("tvos27.0")]`. Set the app's `SupportedOSPlatformVersion` to `27.0`, or guard calls with `OperatingSystem.IsIOSVersionAtLeast(27)`.
- The app's `Info.plist` needs a `UIApplicationSceneManifest`: the Xcode 27.2 workloads fail an iOS app without one (`MT7199`).

## Platforms

| Platform | Package | Validated |
|---|---|---|
| iOS | ✅ | iOS 27.2 Simulator: Mono (.NET 10), CoreCLR interpreter and ReadyToRun (.NET 11) |
| tvOS | ✅ | tvOS 27.2 Simulator: the same three engines |
| macOS, Mac Catalyst | not yet | MusicUnderstanding is in the macOS 27 / Mac Catalyst 27 SDKs, but needs macOS 27 at runtime, and no macOS 27 host has run the suite yet. These copies are left out until one has. |

## Usage

```csharp
using AVFoundation;
using CoreMedia;
using Foundation;
using MusicUnderstanding;

using var asset = new AVUrlAsset(NSUrl.FromFilename(path), (AVUrlAssetOptions?)null);

// A session analyses one asset once; create a new session for each analysis.
using var session = await MusicUnderstandingSession.CreateAsync(asset);
using var result = await session.AnalyzeAsync(new HashSet<AnalysisType>
{
    AnalysisType.Rhythm, AnalysisType.Key, AnalysisType.Loudness,
});

using var rhythm = result.Rhythm!;
Console.WriteLine($"{rhythm.BeatsPerMinute} BPM, first beats: "
    + string.Join(", ", rhythm.Beats.Take(4).Select(t => $"{t.Seconds:0.00}s")));

using var keys = result.Key!.Ranges;
using var first = keys[0];
using var signature = first.Value;
Console.WriteLine($"key {signature.Tonic} {signature.Mode.RawValue} from {first.Range.Start.Seconds:0.0}s");

using var loudness = result.Loudness!;
using var integrated = loudness.Integrated;
Console.WriteLine($"integrated loudness {integrated.Value:0.0} LUFS");
```

`MusicUnderstandingSession.CreateAsync` takes any `AVAsset` (Swift `any AVAsset & Sendable`), such as an `AVUrlAsset` for a file. Every analysis result is typed:

| Result | Members |
|---|---|
| `RhythmResult` | `BeatsPerMinute` (`float?`), `Beats` and `Bars` (`IReadOnlyList<CMTime>`) |
| `KeyResult` | `Ranges`: `RangedValue<KeySignature>` items, each a `CMTimeRange` and a `KeySignature` (`Tonic`, `Mode`) |
| `LoudnessResult` | `Integrated` and `Peak` (`TimedValue<float>`), `Momentary` and `ShortTerm` (lists of `TimedValue<float>`) |
| `PaceResult` | `Ranges`: `RangedValue<double>` items |
| `StructureResult` | `Sections`, `Phrases`, `Segments` (`IReadOnlyList<CMTimeRange>`) |
| `InstrumentActivityResult` | `Activity` (a `TimedValue<float>` curve per `Instrument`) and `Ranges` (`CMTimeRange`s per `Instrument`) |

`MusicUnderstandingSession.LoudnessResults` is an `IAsyncEnumerable<LoudnessResult>` that yields loudness values while an analysis runs. Swift errors arrive as `SwiftException<MusicUnderstandingError>` (`SessionInProgress`, `EmptyAnalysisSet`, `InvalidAsset`, ...). A `CancellationToken` passed to `AnalyzeAsync` asks the Swift task to cancel, and the returned task reports what the analysis actually did (see the guide's cancellation section). Each result type also provides JSON serialization via `EncodeToJson` and `DecodeFromJson`.

Not bound, with the reason in the generated `binding-report.json`:

- `init(audioProvider:)`, which takes a generic `AsyncSequence` of audio buffers. Analyse a file or other `AVAsset` instead.
- `Instrument.init?(codingKey:)` and the `CodingKeyRepresentable` conformance. They are Codable plumbing; use `Instrument.RawValue` or the static members (`Vocal`, `Drum`, `Bass`, `Other`).
- `unownedExecutor`, the actor's executor.

## Documentation

- [**Usage guide** (wiki)](https://github.com/justinwojo/swift-dotnet-packages/wiki/MusicUnderstanding) — full C# walkthrough of the binding surface
- [Apple MusicUnderstanding framework](https://developer.apple.com/documentation/musicunderstanding)
- `tests/Tests.cs` — an end-to-end run over a clip the test synthesizes with `AVAudioFile`, asserting tempo, beats, bars, key, loudness, pace, structure and instrument activity

## How It Works

These bindings are auto-generated by [Swift Dotnet Bindings](https://github.com/justinwojo/swift-dotnet-bindings) using .NET's native Swift interop via the [SwiftBindings SDK](https://www.nuget.org/packages/SwiftBindings.Sdk).

## License

The bindings are MIT licensed. MusicUnderstanding is part of the Apple SDK; refer to Apple's licensing for the underlying framework.
