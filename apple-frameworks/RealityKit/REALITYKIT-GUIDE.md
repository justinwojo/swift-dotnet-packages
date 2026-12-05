# RealityKit for .NET — Usage Guide

`SwiftBindings.Apple.RealityKit` exposes the **RealityKit-specific** surface of
Apple's [RealityKit](https://developer.apple.com/documentation/realitykit)
framework to C# through .NET's native Swift interop — primarily `ARView`, the
entity gesture recognizers, and the render/debug/environment options that hang off
the view. This is an **orientation guide** covering those entry points and the
runtime gaps you must work around.

> **Most of RealityKit's type surface lives elsewhere.** `Entity`, `Component`,
> `Scene`, `Transform`, `ModelEntity`, `MeshResource`, materials, and animation are
> bound in the sibling **`SwiftBindings.Apple.RealityFoundation`** package, which
> this package depends on (it's pulled in automatically on restore). For the ECS /
> scene / transform surface, see the
> [RealityFoundation guide](https://github.com/justinwojo/swift-dotnet-packages/wiki/RealityFoundation)
> — including its [Known limitations](https://github.com/justinwojo/swift-dotnet-packages/wiki/RealityFoundation#known-limitations),
> which apply whenever you touch those types through an `ARView`.

## Contents

- [Requirements & install](#requirements--install)
- [Naming conventions](#naming-conventions)
- [Quick start: create an ARView and read its scene](#quick-start-create-an-arview-and-read-its-scene)
- [ARView](#arview)
- [Hit-testing & projection](#hit-testing--projection)
- [Entity gestures](#entity-gestures)
- [Render, debug & environment options](#render-debug--environment-options)
- [Known limitations](#known-limitations)
- [Memory & threading](#memory--threading)
- [Reference links](#reference-links)

## Requirements & install

- .NET 10 with Xcode 26 or 27, or .NET 11 with Xcode 27.2. Install the .NET workload released for your Xcode version (see [Choosing .NET and Xcode](https://github.com/justinwojo/swift-dotnet-bindings/wiki/Choosing-a-Toolchain)).
- **Target framework:** Use versionless `net10.0-ios` or `net11.0-ios`. The package includes a build for each supported .NET and Xcode pairing, and NuGet restores the one matching your toolchain. Pinning an older platform version (for example, `net10.0-ios18.0`) fails restore with `NU1202`. The target framework sets the .NET platform version you compile against, not your app's deployment minimum.
- **Deployment minimum is separate** — set your app's real minimum OS with `<SupportedOSPlatformVersion>` (independent of the TFM above). Individual APIs that need a newer OS at runtime are gated by generated `[SupportedOSPlatform]` attributes; the C# compiler flags a call that isn't valid for your target.
- macOS host for development
- AR features require a physical device with a back camera; a simulator can host a
  **non-AR** `ARView` (use `CameraModeKind.NonAR`) for view/scene wiring.

```
dotnet add package SwiftBindings.Apple.RealityKit
```

```csharp
using RealityKit;          // ARView and the RealityKit-specific surface
using RealityFoundation;   // Entity, Scene, Transform, … (sibling package)
```

## Naming conventions

| Swift | C# | Rule |
|---|---|---|
| `arView.scene` | `arView.Scene` | properties are PascalCase |
| `enum CameraMode` (plain) | `ARView.CameraModeKind` enum | nested enums gain a `Kind` suffix and keep Swift's case names |
| `ARView.DebugOptions` (OptionSet) | `ARView.DebugOptionsInfo` | nested option-set/struct types gain an `Info` suffix |
| `ARView.Environment` | `ARView.EnvironmentInfo` | (same `Info` suffix rule) |
| `view.hitTest(_:)` | `view.HitTest(point)` | first label dropped |
| `view.project(_:)` | `view.Project(point)` returning `Swift.CGPoint?` | optionals project to `T?` / `Swift.SwiftOptional<T>` |

The `…Kind` / `…Info` suffix on `CameraModeKind`, `DebugOptionsInfo`,
`RenderOptionsInfo`, `EnvironmentInfo`, etc. is the generator disambiguating a
nested type from a same-named member on `ARView`. Enum-like nested types take
`Kind`; struct- and option-set-like nested types take `Info`.

## Quick start: create an ARView and read its scene

A non-AR `ARView` can be created and inspected even on the simulator (no camera
session is started). This is the path that's verified working:

```csharp
using System.Numerics;
using RealityKit;
using RealityFoundation;
using CGRect = Swift.CGRect;   // disambiguate from UIKit's CoreGraphics.CGRect

// NonAR avoids starting an ARSession (no back camera needed)
using var arView = new ARView(
    new CGRect(0, 0, 320, 240),
    ARView.CameraModeKind.NonAR,
    automaticallyConfigureSession: false);

// Scene is a RealityFoundation.Scene reached across the module boundary
Scene scene = arView.Scene;
string sceneName = scene.Name;

// Read the camera transform (identity reads round-trip correctly)
using var camera = arView.CameraTransform;
Vector3 cameraPos = camera.Translation;

// Read environment / render / debug option values
using var env = arView.Environment;
using var debug = arView.DebugOptions;
using var render = arView.RenderOptions;
```

## ARView

`ARView` is a `UIKit.UIView` subclass. Constructors:

```csharp
new ARView(CGRect frame);
new ARView(CGRect frame, ARView.CameraModeKind cameraMode, bool automaticallyConfigureSession);
```

`ARView.CameraModeKind` is a plain enum with the cases `Ar` and `NonAR`. Compare cases by name, because the numeric values of this C# enum do not match Swift's case order.

Key properties:

| Member | Type | |
|---|---|---|
| `Scene` | `RealityFoundation.Scene` | the entity scene graph |
| `CameraTransform` | `RealityFoundation.Transform` | current camera transform (read) |
| `CameraMode` | `ARView.CameraModeKind` | |
| `Environment` | `ARView.EnvironmentInfo` | background, lighting, scene-understanding, reverb |
| `DebugOptions` | `ARView.DebugOptionsInfo` | |
| `RenderOptions` | `ARView.RenderOptionsInfo` | |
| `RenderCallbacks` | `ARView.RenderCallbacksInfo` | |
| `Session` | `ARKit.ARSession` | underlying AR session |
| `AudioListener` | `RealityFoundation.Entity?` | |
| `PhysicsOrigin` | `RealityFoundation.Entity?` | |
| `AutomaticallyConfigureSession` | `bool` | |
| `ContentScaleFactor` | `double` | |

## Hit-testing & projection

`ARView` binds the screen↔world conversion calls. These return meaningful results
only when an AR session is running; on a non-AR simulator they exercise the
marshalling path but typically return `null`/empty.

```csharp
using CGPoint = Swift.CGPoint;

// World point -> screen point (optional)
CGPoint? screen = arView.Project(new Vector3(0f, 0f, -1f));

// Screen point -> world ray
var ray = arView.Ray(new CGPoint(160, 120));   // Swift.SwiftOptional<(Vector3 origin, Vector3 direction)>

// Screen point -> world point on a plane / viewport
var unprojected = arView.Unproject(new CGPoint(160, 120), viewport: new CGRect(0, 0, 320, 240));

// Collision hit-test
IReadOnlyList<RealityFoundation.CollisionCastHit> hits = arView.HitTest(new CGPoint(160, 120));
```

## Entity gestures

Entity gesture recognizers are usable from C#. Call
`ARView.InstallGestures` with an `ARView.EntityGestures` mask and any
`RealityFoundation.IHasCollision` entity, such as a `ModelEntity`. It
returns an `IReadOnlyList<IEntityGestureRecognizer>` of the installed
recognizers.
Swift marks `installGestures(_:for:)` as deprecated, so the C# call compiles
with an obsolete warning (`CS0618`).

```csharp
using var model = new ModelEntity();
// model must be attached to the scene before gestures fire meaningfully,
// but the install call and .Entity accessor work without a live scene.
var recognizers = arView.InstallGestures(ARView.EntityGestures.Translation, model);

foreach (IEntityGestureRecognizer r in recognizers)
{
    // .Entity reads the Swift-stored existential back as an IHasCollision proxy.
    var entity = r.Entity;
}
```

Reading `Entity` through `IEntityGestureRecognizer` works in the package's tests,
but in this release the interface member is marked obsolete with `SB0003`, so the
compiler warns on that read. The concrete recognizer types below don't carry
that warning.

The concrete recognizer types (`EntityTranslationGestureRecognizer`,
`EntityScaleGestureRecognizer`, `EntityRotationGestureRecognizer`) can also be
constructed and used directly. `EntityTranslationGestureRecognizer.Entity` supports
both get and set, and a full forward/backward identity round-trip (set entity A, read
back entity A; set entity B, read back entity B; set null, read back null) is verified
in the test suite.

## Render, debug & environment options

`ARView.DebugOptionsInfo` and `ARView.RenderOptionsInfo` are option-set value types
with static members you combine:

- `DebugOptionsInfo`: `None`, `ShowPhysics`, `ShowStatistics`, `ShowWorldOrigin`,
  `ShowAnchorOrigins`, `ShowAnchorGeometry`, `ShowFeaturePoints`,
  `ShowSceneUnderstanding`.
- `RenderOptionsInfo`: `DisableCameraGrain`, `DisableGroundingShadows`,
  `DisableMotionBlur`, `DisableDepthOfField`, `DisableHDR`,
  `DisablePersonOcclusion`, `DisableAREnvironmentLighting`, `DisableFaceMesh`.

`ARView.EnvironmentInfo` exposes the scene's `Background`, `SceneUnderstanding`
(`SceneUnderstandingInfo`), `Reverb` (`ReverbKind`), and image-based lighting via
the `Lighting` property (type `ImageBasedLight`) — all readable:

```csharp
using var env = arView.Environment;
using var su = env.SceneUnderstanding;   // ARView.EnvironmentInfo.SceneUnderstandingInfo
using var bg = env.Background;
```

Other RealityKit-specific types in this package: `MultipeerConnectivityService`
(a `RealityFoundation.ISynchronizationService` for shared AR sessions),
`ARKitAnchorComponent`, and `MaterialColorParameter`.

## Known limitations

The RealityKit *view* surface (`ARView` construction, scene/environment/option
reads, hit-testing entry points) works. The gap you'll hit comes from
the **RealityFoundation** types reached through `ARView`, and it applies here too:

**Writing `Entity.ObservableValue.Transform` traps without a live Scene.** Reads
are fine. Writes on a detached entity raise `EXC_BREAKPOINT`.

See the
[RealityFoundation Known limitations](https://github.com/justinwojo/swift-dotnet-packages/wiki/RealityFoundation#known-limitations)
for the full explanation.

## Memory & threading

Generated types implement `ISwiftObject` / `IDisposable`. For short-lived locals
the finalizer cleans up, but `using var` is the recommended pattern for
deterministic cleanup — `Dispose` is safe on every generated type and
double-Dispose is a no-op.

```csharp
using var arView = new ARView(new Swift.CGRect(0, 0, 320, 240));
using var env = arView.Environment;
```

- `ARView` is a `UIView` — create and drive it on the main thread.
- The option/environment views (`DebugOptionsInfo`, `EnvironmentInfo`, etc.) wrap
  Swift structs; dispose them deterministically.
- Note the `using CGRect = Swift.CGRect;` alias in the examples: `ARView`'s
  constructor takes the Swift-marshalled `Swift.CGRect`, which would otherwise
  collide with UIKit's implicitly-imported `CoreGraphics.CGRect`.

## Reference links

- [Apple — RealityKit](https://developer.apple.com/documentation/realitykit)
- [Apple — ARView](https://developer.apple.com/documentation/realitykit/arview)
- RealityFoundation for .NET guide (sibling `SwiftBindings.Apple.RealityFoundation` package) — entities, scenes, transforms, meshes, materials
