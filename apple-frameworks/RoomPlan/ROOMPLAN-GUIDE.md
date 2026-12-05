# RoomPlan for .NET — Usage Guide

`SwiftBindings.Apple.RoomPlan` exposes Apple's [RoomPlan](https://developer.apple.com/documentation/roomplan)
framework — LiDAR-based 3D room capture and structured-floorplan reconstruction —
to C# through .NET's native Swift interop. This is an orientation guide: it
maps the Swift capture/build/result workflow onto the generated C# surface and
points out the few naming transforms that aren't obvious. RoomPlan capture is a
device-only, LiDAR-only API, so most of what you can exercise off-device is the
*result* side (inspecting and exporting a `CapturedRoom`).

## Contents

- [Requirements & install](#requirements--install)
- [Naming conventions](#naming-conventions)
- [Quick start: build a room from captured data](#quick-start-build-a-room-from-captured-data)
- [Live capture: RoomCaptureSession](#live-capture-roomcapturesession)
- [The RoomCaptureView shortcut](#the-roomcaptureview-shortcut)
- [Inspecting a CapturedRoom](#inspecting-a-capturedroom)
- [Exporting USDZ](#exporting-usdz)
- [Errors & instructions](#errors--instructions)
- [Memory & threading](#memory--threading)
- [Reference links](#reference-links)

## Requirements & install

- .NET 10 with Xcode 26 or 27, or .NET 11 with Xcode 27.2. Install the .NET workload released for your Xcode version (see [Choosing .NET and Xcode](https://github.com/justinwojo/swift-dotnet-bindings/wiki/Choosing-a-Toolchain)).
- **Target framework:** Use versionless `net10.0-ios` or `net11.0-ios`. The package includes a build for each supported .NET and Xcode pairing, and NuGet restores the one matching your toolchain. Pinning an older platform version (for example, `net10.0-ios18.0`) fails restore with `NU1202`. The target framework sets the .NET platform version you compile against, not your app's deployment minimum.
- **Deployment minimum is separate** — set your app's real minimum OS with `<SupportedOSPlatformVersion>` (independent of the TFM above). RoomPlan's own runtime availability follows Apple's framework (iOS 16/17+); individual APIs that need a newer OS are gated by generated `[SupportedOSPlatform]` attributes, and the C# compiler flags a call that isn't valid for your target.
- macOS host for development
- **A LiDAR-equipped iPhone or iPad Pro for live capture** — there is no simulator
  path for scanning. Only the result/export types (`CapturedRoom` and friends)
  are reachable without LiDAR hardware.
- Camera + ARKit usage descriptions in `Info.plist`

```
dotnet add package SwiftBindings.Apple.RoomPlan
```

```csharp
using RoomPlan;
```

## Naming conventions

| Swift | C# | Rule |
|---|---|---|
| `func capturedRoom(from:) async throws` | `CapturedRoomAsync(...)` | `async` methods gain an `Async` suffix and return `Task<T>` plus a trailing `CancellationToken` |
| `session.run(configuration:)` | `session.Run(configuration)` | first argument label dropped |
| `enum CaptureError` (plain) | `RoomCaptureSession.CaptureError` C# `enum` | plain Swift enums project to C# enums with the same case names |
| `enum Category { case wall(...) }` | nested `CategoryKind` class with `.Tag` + `.CaseTag` | enums-with-payload become a class carrying a `CaseTag` discriminator |
| `error.errorDescription` | `error.GetErrorDescription()` | localized strings surface as extension methods, e.g. `RoomCaptureSessionCaptureErrorExtensions.GetErrorDescription` |
| `struct ConfigurationOptions: OptionSet` | `RoomBuilder.ConfigurationOptions` | an `OptionSet`, **not** a settable struct — see below |

> **`RoomBuilder.ConfigurationOptions` is an `OptionSet`, not a plain struct.**
> There is no parameterless constructor. Use the static member
> `RoomBuilder.ConfigurationOptions.BeautifyObjects`, or build an empty set with
> `new RoomBuilder.ConfigurationOptions(0)` (the `rawValue` constructor).

## Quick start: build a room from captured data

The reconstruction half of the API works from a `CapturedRoomData` buffer (the
payload your capture-session delegate hands you, or a `CapturedRoomData` decoded
from JSON). `RoomBuilder` turns it into a structured `CapturedRoom`:

```csharp
using RoomPlan;

// Empty option set (or use RoomBuilder.ConfigurationOptions.BeautifyObjects)
using var options = new RoomBuilder.ConfigurationOptions(0);
using var builder = new RoomBuilder(options);

// capturedRoomData comes from your RoomCaptureSession delegate callback
CapturedRoom room = await builder.CapturedRoomAsync(capturedRoomData);

Console.WriteLine($"Walls: {room.Walls.Count}, objects: {room.Objects.Count}");
```

`StructureBuilder` is the multi-room counterpart — it merges several
`CapturedRoom`s into one `CapturedStructure`:

```csharp
using var structureBuilder = new StructureBuilder(new RoomBuilder.ConfigurationOptions(0));
CapturedStructure structure = await structureBuilder.CapturedStructureAsync(new[] { roomA, roomB });
```

## Live capture: RoomCaptureSession

Live scanning is a delegate-driven flow. `RoomCaptureSession` is device-only and
requires LiDAR; `RoomCaptureSession.IsSupported` gates it.

```csharp
if (!RoomCaptureSession.IsSupported)
    return; // no LiDAR — bail out

using var session = new RoomCaptureSession();
session.Delegate = new MyCaptureDelegate();

using var config = new RoomCaptureSession.Configuration();
config.IsCoachingEnabled = true;
session.Run(config);

// later, when the user finishes:
session.Stop();                 // or session.Stop(pauseARSession: true)
```

Implement `IRoomCaptureSessionDelegate` to receive results. It has **seven**
callbacks, all Swift overloads of `captureSession(_:...)`. Because overloads that
differ only by argument label would collide in C#, every one of the seven carries
its Swift label as a method-name suffix — `CaptureSessionDidUpdate`, `DidAdd`,
`DidChange`, `DidRemove`, `DidProvide`, `DidStartWith`, `DidEndWithError`. There
is no plain `CaptureSession(...)` overload on the interface:

```csharp
internal sealed class MyCaptureDelegate : IRoomCaptureSessionDelegate
{
    // partial-room updates during scanning (didUpdate / didAdd / didChange / didRemove)
    public void CaptureSessionDidUpdate(RoomCaptureSession session, CapturedRoom room) { }
    public void CaptureSessionDidAdd(RoomCaptureSession session, CapturedRoom room) { }
    public void CaptureSessionDidChange(RoomCaptureSession session, CapturedRoom room) { }
    public void CaptureSessionDidRemove(RoomCaptureSession session, CapturedRoom room) { }

    // user-guidance instruction (move closer to wall, slow down, …)
    public void CaptureSessionDidProvide(RoomCaptureSession session, RoomCaptureSession.Instruction instruction) { }

    // configuration the session started with
    public void CaptureSessionDidStartWith(RoomCaptureSession session, RoomCaptureSession.Configuration configuration) { }

    // final result + optional error — feed `data` into RoomBuilder.CapturedRoomAsync
    public void CaptureSessionDidEndWithError(RoomCaptureSession session, CapturedRoomData data, Swift.Foundation.AnyError? error) { }
}
```

`RoomCaptureSession.ArSession` exposes the underlying `ARKit.ARSession`, and the
constructor optionally takes one: `new RoomCaptureSession(arSession)`.

## The RoomCaptureView shortcut

`RoomCaptureView` is a `UIView` subclass that wires up a session, the AR camera
feed, and the coaching overlay for you. Construct it with a frame (and optionally
an `ARSession`):

```csharp
using CGRect = Swift.CGRect;

var view = new RoomCaptureView(new CGRect(0, 0, 390, 844));
view.IsModelEnabled = true;            // show the live reconstructed model
view.Delegate = new MyViewDelegate();  // IRoomCaptureViewDelegate — see caveat
```

The bound surface on `RoomCaptureView` is intentionally thin — `Delegate` and
`IsModelEnabled` are the two settable members. Drive the actual scan through the
view's session as you would normally in Swift; refer to Apple's docs for the
full view lifecycle.

> **Implement both `IRoomCaptureViewDelegate` methods.** The view calls your
> `Delegate` back through both `CaptureView` overloads. An overload your class
> does not implement falls back to a default body that throws
> `NotSupportedException`. Both overloads carry an `SB0003` warning because C#
> cannot call them on a delegate that Swift supplies. This package's tests do not
> run a capture, so these callbacks are not exercised here. The
> `RoomCaptureSession` delegate (see [Live capture](#live-capture-roomcapturesession))
> also reports capture progress and the final result.

## Inspecting a CapturedRoom

`CapturedRoom` is the structured result. Its surfaces and objects are exposed as
`IReadOnlyList`s:

| Member | Type | |
|---|---|---|
| `Walls` | `IReadOnlyList<CapturedRoom.Surface>` | wall surfaces |
| `Doors` | `IReadOnlyList<CapturedRoom.Surface>` | |
| `Windows` | `IReadOnlyList<CapturedRoom.Surface>` | |
| `Openings` | `IReadOnlyList<CapturedRoom.Surface>` | |
| `Floors` | `IReadOnlyList<CapturedRoom.Surface>` | |
| `Objects` | `IReadOnlyList<CapturedRoom.Object>` | furniture, fixtures |
| `Sections` | `IReadOnlyList<CapturedRoom.Section>` | room sections (living room, bedroom, …) |
| `Identifier` | `System.Guid` | |
| `Story` | `int` | |
| `Version` | `int` | |

Each `CapturedRoom.Surface` carries:

| Member | Type | |
|---|---|---|
| `Category` | `CapturedRoom.Surface.CategoryKind` | Door / Wall / Opening / Window / Floor — discriminate via `.Tag` (a `CaseTag`) |
| `Confidence` | `CapturedRoom.Confidence` | `High` / `Medium` / `Low` |
| `Dimensions` | `System.Numerics.Vector3` | |
| `Transform` | `System.Numerics.Matrix4x4` | world placement |
| `CompletedEdges` | `IReadOnlySet<CapturedRoom.Surface.Edge>` | |
| `PolygonCorners` | `IReadOnlyList<System.Numerics.Vector3>` | |
| `Identifier` / `ParentIdentifier` | `System.Guid` / `System.Guid?` | |
| `Story` | `int` | |
| `Curve` | `CapturedRoom.Surface.CurveInfo?` | non-null for curved walls |

`CapturedRoom.Object` is similar (`Category` is `CapturedRoom.Object.CategoryKind`,
plus `Confidence`, `Dimensions`, `Transform`, `Identifier`, `ParentIdentifier`,
`Story`). Object subcategory detail is modeled by the top-level value types
`ChairType`, `SofaType`, `TableType`, `StorageType`, `TableShapeType`,
`ChairLegType`, `ChairArmType`, `ChairBackType` — each a tagged value exposing
static cases (e.g. `ChairType.Dining`, `SofaType.LShaped`) and a `.Tag`.

```csharp
foreach (var wall in room.Walls)
{
    Console.WriteLine($"wall {wall.Identifier} {wall.Dimensions} conf={wall.Confidence}");
    if (wall.Category.Tag == CapturedRoom.Surface.CategoryKind.CaseTag.Window)
        Console.WriteLine("  (this surface is a window)");
}
```

Both `CapturedRoom` and its `Surface`/`Object` members support
`EncodeToJson()` / `DecodeFromJson(byte[])` for persistence, and
`CapturedRoomData` likewise (`DecodeFromJson`).

## Exporting USDZ

`CapturedRoom.Export` writes a USDZ model to disk. The simplest overload takes a
single destination URL; richer overloads accept a metadata URL, a custom
`ModelProvider`, and `USDExportOptions`:

```csharp
using Foundation;

var url = NSUrl.FromFilename("/path/to/room.usdz");
room.Export(url);

// or with options. USDExportOptions is also an OptionSet — construct it from a
// raw value (0 == default model export):
using var exportOptions = new CapturedRoom.USDExportOptions(0);
room.Export(url, exportOptions);
```

## Errors & instructions

The error and instruction enums are plain C# enums. Compare cases by name, because the numeric
values do not match Swift's case order.

- `RoomCaptureSession.CaptureError` — `ExceedSceneSizeLimit`, `WorldTrackingFailure`,
  `InvalidARConfiguration`, `DeviceTooHot`, `DeviceNotSupported`, `InternalError`
- `RoomCaptureSession.Instruction` — `MoveCloseToWall`, `MoveAwayFromWall`,
  `SlowDown`, `TurnOnLight`, `Normal`, `LowTexture`
- `RoomBuilder.BuildError` — `InsufficientInput`, `InvalidInput`,
  `ExceedSceneSizeLimit`, `DeviceNotSupported`, `InternalError`
- `StructureBuilder.BuildError` — `InsufficientInput`, `InvalidInput`,
  `InvalidRoomLocation`, `ExceedSceneSizeLimit`, `DeviceNotSupported`, `InternalError`
- `CapturedRoom.Error` — `UrlInvalidScheme`, `UrlInvalidFilePath`,
  `UrlMissingFileExtension`, `UrlInvalidFileExtension`, `DeviceNotSupported`

Localized descriptions come through generated extension classes (the names are
verbose because they mirror the fully-qualified Swift type):

```csharp
string? msg = RoomCaptureSessionCaptureErrorExtensions
    .GetErrorDescription(RoomCaptureSession.CaptureError.ExceedSceneSizeLimit);

// these are C# extension methods, so the instance-style call works too:
string? buildMsg = RoomBuilder.BuildError.InsufficientInput.GetErrorDescription();
```

Other available description extensions: `StructureBuilderBuildErrorExtensions`,
`CapturedRoomErrorExtensions`. `CapturedRoomSurfaceEdgeExtensions.AllCases`
enumerates the `Surface.Edge` cases.

## Memory & threading

Generated types implement `ISwiftObject` / `IDisposable`. For short-lived locals
the finalizer cleans up, but `using var` is the recommended pattern for
deterministic cleanup — `Dispose` is safe on every generated type and
double-Dispose is a no-op.

```csharp
using var builder = new RoomBuilder(new RoomBuilder.ConfigurationOptions(0));
```

- `CapturedRoomAsync` / `CapturedStructureAsync` are `async` and accept a trailing
  `CancellationToken`. Build work runs off the calling thread; marshal back to the
  UI thread before touching `UIView`s.
- `RoomCaptureSession` and `RoomCaptureView` are UIKit-adjacent — create and drive
  them on the main thread.
- Delegate callbacks (`IRoomCaptureSessionDelegate`) arrive on the session's queue;
  hop to the main thread before updating UI.

## Reference links

- [Apple — RoomPlan](https://developer.apple.com/documentation/roomplan)
- [Apple — Create a 3D model of an interior room (RoomPlan sample)](https://developer.apple.com/documentation/roomplan/create-a-3d-model-of-an-interior-room-by-guiding-the-user-through-an-ar-experience)
