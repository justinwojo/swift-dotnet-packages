# MusicUnderstanding for .NET — Usage Guide

`SwiftBindings.Apple.MusicUnderstanding` exposes Apple's [MusicUnderstanding](https://developer.apple.com/documentation/musicunderstanding) framework to C# through .NET's native Swift interop — direct Swift calls, not Objective-C proxy wrappers. MusicUnderstanding analyses music audio on the device: tempo, beats and bars, key, loudness, pace, song structure and instrument activity. This guide maps the Swift workflow to the generated C# surface.

The model is small. You open a `MusicUnderstandingSession` on an `AVAsset`, ask it for a set of `AnalysisType`s once, and read the typed results off the `SessionResult` it returns. A session is single-use.

## Contents

- [Requirements & install](#requirements--install)
- [Naming conventions](#naming-conventions)
- [Quick start](#quick-start)
- [Sessions](#sessions)
- [Choosing analyses](#choosing-analyses)
- [Reading results](#reading-results)
  - [Rhythm](#rhythm)
  - [Key](#key)
  - [Loudness](#loudness)
  - [Pace](#pace)
  - [Structure](#structure)
  - [Instrument activity](#instrument-activity)
- [Streaming loudness while an analysis runs](#streaming-loudness-while-an-analysis-runs)
- [Cancellation](#cancellation)
- [Errors](#errors)
- [JSON (Codable) bridge](#json-codable-bridge)
- [What is not bound](#what-is-not-bound)
- [Memory & threading](#memory--threading)
- [Reference links](#reference-links)

## Requirements & install

- **Xcode 27.2 or later with .NET 10, or Xcode 27.2 with .NET 11.** Install the .NET workload released for your Xcode version (see [Choosing .NET and Xcode](https://github.com/justinwojo/swift-dotnet-bindings/wiki/Choosing-a-Toolchain)). MusicUnderstanding first ships in the Xcode 27 SDKs, so the package includes only Xcode 27.2 builds (`net10.0-ios27.2`, `net10.0-tvos27.2`, `net11.0-ios27.2`, `net11.0-tvos27.2`). There is no Xcode 26 build, so a .NET 10 app on Xcode 26 cannot restore it (`NU1202`).
- **Target framework `net10.0-ios27.2` / `net10.0-tvos27.2`** (or the `net11.0-` equivalents). This is the compile-SDK pin, not the deployment minimum. An app built with Xcode 27.2 can also use versionless `net10.0-ios` or `net10.0-tvos`, which restores the 27.2 build. A .NET 10 class library with a versionless target framework compiles against platform 26.0 and fails restore with `NU1202`, so pin 27.2 there.
- **iOS 27.0 / tvOS 27.0 or later at runtime.** Set `<SupportedOSPlatformVersion>27.0</SupportedOSPlatformVersion>`, or guard calls with `OperatingSystem.IsIOSVersionAtLeast(27)` / `OperatingSystem.IsTvOSVersionAtLeast(27)`.
- The app's `Info.plist` needs a `UIApplicationSceneManifest` (the Xcode 27.2 workloads fail an app without one, `MT7199`).
- macOS and Mac Catalyst are not in the package yet: the framework is in their 27 SDKs, but no macOS 27 host has run the suite.

```
dotnet add package SwiftBindings.Apple.MusicUnderstanding
```

```csharp
using AVFoundation;
using CoreMedia;
using Foundation;
using MusicUnderstanding;
using Swift.Runtime;  // SwiftException<T>
```

## Naming conventions

| Swift | C# |
|---|---|
| `MusicUnderstandingSession(asset:)` (async) | `MusicUnderstandingSession.CreateAsync(AVAsset)` |
| `session.analyze(_:)` (async throws) | `session.AnalyzeAsync(IReadOnlySet<AnalysisType>, CancellationToken)` |
| `session.analyze()` | `session.AnalyzeAsync()` (the framework's default set) |
| `session.cancel()` | `session.CancelAsync()` |
| `session.loudnessResults` (`some AsyncSequence`) | `session.LoudnessResults` (`IAsyncEnumerable<LoudnessResult>`) |
| `AnalysisType.rhythm` | `AnalysisType.Rhythm` (a struct with static members, `RawValue` `"rhythm"`) |
| `KeyResult.Tonic.fSharp` | `KeyResult.Tonic.FSharp` (a C# enum; `ToRawValue()` / `KeyResultTonicExtensions.FromRawValue`) |
| `KeyResult.Mode.major` | `KeyResult.Mode.Major` (`RawValue`, `Tag`, `FromRawValue`) |
| `CMTime`, `CMTimeRange` | `CoreMedia.CMTime`, `CoreMedia.CMTimeRange` |
| `MusicUnderstandingError.invalidAsset` | `MusicUnderstandingError.InvalidAsset`, thrown as `SwiftException<MusicUnderstandingError>` |

## Quick start

```csharp
using var asset = new AVUrlAsset(NSUrl.FromFilename(path), (AVUrlAssetOptions?)null);
using var session = await MusicUnderstandingSession.CreateAsync(asset);
using var result = await session.AnalyzeAsync(new HashSet<AnalysisType>
{
    AnalysisType.Rhythm, AnalysisType.Key,
});

using var rhythm = result.Rhythm!;
Console.WriteLine($"{rhythm.BeatsPerMinute:0.#} BPM, {rhythm.Beats.Count} beats, {rhythm.Bars.Count} bars");

using var ranges = result.Key!.Ranges;
using var first = ranges[0];
using var signature = first.Value;
Console.WriteLine($"{signature.Tonic} {signature.Mode.RawValue} from {first.Range.Start.Seconds:0.0}s");
```

## Sessions

`MusicUnderstandingSession` is a Swift actor. `CreateAsync` takes any `AVAsset` (Swift's `any AVAsset & Sendable`): an `AVUrlAsset` for a file, or any other asset with an audio track.

A session analyses its asset **once**. A second `AnalyzeAsync` on the same session throws `SwiftException<MusicUnderstandingError>` with `Error == MusicUnderstandingError.SessionInProgress`; create a new session for each analysis.

An asset without audio (an empty `AVMutableComposition`, for instance) creates a session, and its `AnalyzeAsync` throws `MusicUnderstandingError.InvalidAsset`.

## Choosing analyses

`AnalyzeAsync` takes an `IReadOnlySet<AnalysisType>`; a `HashSet<AnalysisType>` or a `SwiftSet<AnalysisType>` both work. `AnalysisType` has `Rhythm`, `Key`, `Loudness`, `Pace`, `Structure` and `InstrumentActivity`. Only the requested analyses come back: every other property of the `SessionResult` is `null`. An empty set throws `MusicUnderstandingError.EmptyAnalysisSet`. `AnalyzeAsync()` without a set runs the framework's default selection.

## Reading results

`SessionResult` exposes one nullable property per analysis type. The result types are Swift values held by .NET wrappers; dispose them (`using`) when you are done.

### Rhythm

`RhythmResult.BeatsPerMinute` is a `float?`. `Beats` and `Bars` are `IReadOnlyList<CMTime>`, in time order.

```csharp
using var rhythm = result.Rhythm!;
var beatTimes = rhythm.Beats.Select(t => t.Seconds).ToList();
```

### Key

`KeyResult.Ranges` is a list of `MusicUnderstandingSession.RangedValue<KeyResult.KeySignature>`. Each item has a `Range` (`CMTimeRange`) and a `Value` (`KeySignature` with `Tonic` and `Mode`). The ranges are in time order and do not overlap.

```csharp
using var key = result.Key!;
using var ranges = key.Ranges;
for (int i = 0; i < ranges.Count; i++)
{
    using var ranged = ranges[i];
    using var sig = ranged.Value;
    Console.WriteLine($"{sig.Tonic} {sig.Mode.RawValue}: {ranged.Range.Start.Seconds:0.#}s + {ranged.Range.Duration.Seconds:0.#}s");
}
```

`KeySignature` has no public initializer in Swift; its Codable conformance is the construction path (`KeyResult.KeySignature.DecodeFromJson`).

### Loudness

`LoudnessResult.Integrated` and `Peak` are `TimedValue<float>` (`Value`, `Time`). `Momentary` and `ShortTerm` are lists of `TimedValue<float>` over the clip.

```csharp
using var loudness = result.Loudness!;
using var integrated = loudness.Integrated;
using var peak = loudness.Peak;
Console.WriteLine($"{integrated.Value:0.0} LUFS integrated, peak {peak.Value:0.0}");
```

### Pace

`PaceResult.Ranges` is a list of `RangedValue<double>`: a `CMTimeRange` and a pace value.

### Structure

`StructureResult.Sections`, `Phrases` and `Segments` are `IReadOnlyList<CMTimeRange>`.

### Instrument activity

`InstrumentActivityResult.Activity` maps each `InstrumentActivityResult.Instrument` (`Vocal`, `Drum`, `Bass`, `Other`) to a `TimedValue<float>` curve; `Ranges` maps each instrument to the `CMTimeRange`s where it plays.

```csharp
using var instruments = result.InstrumentActivity!;
using var activity = instruments.Activity;
if (activity.ContainsKey(InstrumentActivityResult.Instrument.Bass))
{
    using var bass = activity[InstrumentActivityResult.Instrument.Bass];
    Console.WriteLine($"{bass.Count} bass activity values");
}
```

## Streaming loudness while an analysis runs

`session.LoudnessResults` is an `IAsyncEnumerable<LoudnessResult>` (Swift's opaque `some AsyncSequence`). Start reading it before the analysis and it yields loudness values while `AnalyzeAsync` runs:

```csharp
using var session = await MusicUnderstandingSession.CreateAsync(asset);
using var stop = new CancellationTokenSource();
var reader = Task.Run(async () =>
{
    try
    {
        await foreach (var value in session.LoudnessResults.WithCancellation(stop.Token))
            using (value)
            using (var integrated = value.Integrated)
                Console.WriteLine($"{integrated.Value:0.0} LUFS so far");
    }
    catch (OperationCanceledException) { }   // stopped below, if the sequence had not finished
});
using var result = await session.AnalyzeAsync(new HashSet<AnalysisType> { AnalysisType.Loudness });
stop.CancelAfter(TimeSpan.FromSeconds(5));
await reader;
```

## Cancellation

A `CancellationToken` passed to `AnalyzeAsync` asks the underlying Swift task to cancel. The returned task then reports what the analysis actually did, so handle every outcome:

- If the token is already canceled when you call `AnalyzeAsync`, the call never reaches Swift and the task is canceled with your token (`OperationCanceledException`).
- If you cancel while the analysis runs, it may still complete, return early with only part of what you requested (the missing results are `null`), or fault with the framework's own error as a `SwiftException`. The task is canceled only if Swift throws `CancellationError`.

To stop waiting right away, use `task.WaitAsync(token)`. `session.CancelAsync()` asks the session to stop whatever it is doing, and completes on an idle session too.

## Errors

Swift errors surface as `SwiftException<MusicUnderstandingError>`; the case is `ex.Error`:

| Case | When |
|---|---|
| `SessionInProgress` | the session has already analysed (sessions are single-use) |
| `EmptyAnalysisSet` | `AnalyzeAsync` got an empty set |
| `InvalidAsset` | the asset has no analysable audio |
| `HasProtectedContent` | the asset is DRM-protected |
| `InternalError` | the framework failed internally |

```csharp
try
{
    using var r = await session.AnalyzeAsync(new HashSet<AnalysisType>());
}
catch (SwiftException<MusicUnderstandingError> ex) when (ex.Error == MusicUnderstandingError.EmptyAnalysisSet)
{
    // ask for at least one analysis
}
```

## JSON (Codable) bridge

`SessionResult`, every result type, `AnalysisType` and `KeySignature` keep their Codable conformance as `EncodeToJson()` (UTF-8 bytes) and a static `DecodeFromJson(byte[])`. A whole `SessionResult` round-trips: `MusicUnderstandingSession.SessionResult.DecodeFromJson(result.EncodeToJson())`.

## What is not bound

The generated `binding-report.json` lists each with its reason:

- `init(audioProvider:)` takes a generic `AsyncSequence` of audio buffers. Analyse a file or other `AVAsset` instead.
- `Instrument.init?(codingKey:)` and the `CodingKeyRepresentable` conformance are Codable plumbing. Use `Instrument.RawValue` or the static members.
- `unownedExecutor`, the actor's executor.

## Memory & threading

- The result types (`SessionResult`, `RhythmResult`, `KeyResult`, the `RangedValue` and `TimedValue` items, …) wrap Swift values. Dispose them with `using`; double-dispose is a no-op.
- The session is a Swift actor: its methods are async and safe to call from any thread. On the UIKit main thread, `await` them; never block on the returned task (`.Result`, `.Wait()`), because a Swift continuation that hops back to the main queue would deadlock against a blocked main thread.
- Analyses of a 24-second clip finish in a few seconds on the iOS 27.2 simulator.

## Reference links

- [Apple — MusicUnderstanding framework](https://developer.apple.com/documentation/musicunderstanding)
- [Apple — AVFoundation `AVAsset`](https://developer.apple.com/documentation/avfoundation/avasset)
- `tests/Tests.cs` in this package directory — the end-to-end suite, over a clip it synthesizes with `AVAudioFile`
