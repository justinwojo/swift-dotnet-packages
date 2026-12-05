# CryptoKit for .NET — Usage Guide

`SwiftBindings.Apple.CryptoKit` exposes Apple's [CryptoKit](https://developer.apple.com/documentation/cryptokit) framework — hashing, message authentication, authenticated encryption, key agreement, and digital signatures — to C# through .NET's native Swift interop. These are direct Swift calls, not Objective-C proxy wrappers. CryptoKit's API leans heavily on Swift generics (`<D: DataProtocol>` everywhere), and that has a direct effect on which overloads are usable from C#: the generator emits concrete `byte[]` / `Foundation.Data` specializations of the most common generic methods, and those are the ones you call. This guide maps the working surface and is explicit about the corners that are not reachable from C#.

## Contents

- [Requirements & install](#requirements--install)
- [Naming conventions](#naming-conventions)
- [Quick start: authenticated encryption](#quick-start-authenticated-encryption)
- [Symmetric keys](#symmetric-keys)
- [Authenticated encryption (AES-GCM, ChaChaPoly)](#authenticated-encryption-aes-gcm-chachapoly)
- [Hashing](#hashing)
- [Message authentication (HMAC)](#message-authentication-hmac)
- [Key agreement](#key-agreement)
- [Key derivation (HKDF)](#key-derivation-hkdf)
- [Digital signatures](#digital-signatures)
- [Errors](#errors)
- [Known limitations](#known-limitations)
- [Memory & threading](#memory--threading)
- [Reference links](#reference-links)

## Requirements & install

- .NET 10 with Xcode 26 or 27, or .NET 11 with Xcode 27.2. Install the .NET workload released for your Xcode version (see [Choosing .NET and Xcode](https://github.com/justinwojo/swift-dotnet-bindings/wiki/Choosing-a-Toolchain)).
- **Target framework:** Use versionless `net10.0-ios` or `net11.0-ios` (or the matching `-macos`, `-maccatalyst`, or `-tvos` TFM). The package includes a build for each supported .NET and Xcode pairing, and NuGet restores the one matching your toolchain. Pinning an older platform version (for example, `net10.0-ios18.0`) fails restore with `NU1202`. The target framework sets the .NET platform version you compile against, not your app's deployment minimum.
- **Deployment minimum is separate** — set your app's real minimum OS with `<SupportedOSPlatformVersion>` (independent of the TFM above). Individual APIs that need a newer OS at runtime are gated by generated `[SupportedOSPlatform]` attributes; the C# compiler flags a call that isn't valid for your target.
- macOS host for development

```
dotnet add package SwiftBindings.Apple.CryptoKit
```

```csharp
using CryptoKit;
```

CryptoKit's caseless-enum namespaces (`AES`, `ChaChaPoly`, `Insecure`, `HPKE`, `P256`, `P384`, `P521`, `Curve25519`) project as static classes in the `CryptoKit` namespace, so `using CryptoKit;` is enough to write `AES.GCM`, `Insecure.SHA1` or `P256.Signing`.

## Naming conventions

| Swift | C# | Rule |
|---|---|---|
| `func seal<Plaintext: DataProtocol>(...)` | `Seal(byte[] message, …)` / `Seal(Data message, …)` | generic methods have **concrete `byte[]` and `Foundation.Data` overloads** alongside the open-generic `Seal<TPlaintext>(...)` form |
| `func finalize() -> Digest` | `FinalizeSwift()` | `finalize` is a reserved word in the runtime, so it is suffixed |
| `enum CryptoKitError { case incorrectKeySize }` | `CryptoKitError` class with `.Tag` (a `CaseTag` enum) + static singletons | Swift enums project to a class with a `CaseTag`; payload-less cases are static properties (`CryptoKitError.IncorrectKeySize`) |
| `init(rawValue:)` / `init(data:)` style | `SymmetricKey.FromData(...)`, `SymmetricKey.FromByteArray(...)` | failable / overloaded initializers become named `From…` static factories |
| `var bitCount: Int` | `BitCount` (`int`) | properties are PascalCase |
| `enum CryptoKitASN1Error: Int` (plain) | C# `enum : int` | plain Swift enums without payloads become ordinary C# enums |

**Prefer the concrete `byte[]` and `Foundation.Data` overloads.** The open-generic overloads (`Seal<TPlaintext>`, `Open<TAuthenticatedData>`, `IsValidSignature<S,D>`, `Signature<D>`) are also available, but the concrete overloads are simpler to call and are what this guide uses.

## Quick start: authenticated encryption

```csharp
using System.Text;
using CryptoKit;

// 1. Generate a fresh 256-bit key
var key = new SymmetricKey(SymmetricKeySize.Bits256);

// 2. Encrypt — Seal returns a SealedBox bundling nonce + ciphertext + tag
byte[] plaintext = Encoding.UTF8.GetBytes("secret message");
AES.GCM.SealedBox box = AES.GCM.Seal(plaintext, key);

// 3. Persist / transmit the combined representation (nonce || ciphertext || tag)
byte[] onTheWire = box.Combined!;

// 4. Decrypt — Open authenticates the tag and throws on tamper / wrong key
byte[] recovered = AES.GCM.Open(box, key);

Console.WriteLine(Encoding.UTF8.GetString(recovered)); // "secret message"
```

This round-trip — including ChaChaPoly and the wrong-key tamper path — is validated end-to-end on both Mono JIT (simulator) and NativeAOT (device).

## Symmetric keys

`SymmetricKey` is the shared-secret key type used by AES-GCM, ChaChaPoly, and HMAC. `SymmetricKeySize` describes a bit length.

```csharp
// Generate a random key of a standard size
var k256 = new SymmetricKey(SymmetricKeySize.Bits256);
var k128 = new SymmetricKey(SymmetricKeySize.Bits128);

int bits = k256.BitCount;   // 256
```

`SymmetricKeySize` static sizes and constructor:

| Member | Type | |
|---|---|---|
| `SymmetricKeySize.Bits128` | `SymmetricKeySize` | 128-bit preset |
| `SymmetricKeySize.Bits192` | `SymmetricKeySize` | 192-bit preset |
| `SymmetricKeySize.Bits256` | `SymmetricKeySize` | 256-bit preset |
| `new SymmetricKeySize(nint bitCount)` | — | custom bit length |
| `.BitCount` | `int` | the size in bits |

Importing key material instead of generating it:

```csharp
byte[] raw = GetKeyBytesFromKeychain();          // your 32 bytes
SymmetricKey key = SymmetricKey.FromByteArray(raw);

// or from Foundation.Data:
SymmetricKey key2 = SymmetricKey.FromData(someData);
```

`SymmetricKey` also offers `FromData`, `FromByteArray`, and a family of `From…` factories over CryptoKit's own byte-carrying types — `FromCryptoKitSHA256Digest`, `FromCryptoKitSHA384Digest`, `FromCryptoKitSHA512Digest`, `FromCryptoKitSharedSecret`, and so on. These are **conversions, not derivations**: they wrap the bytes they are given as key material. Turning key material into an encryption key of a chosen length is HKDF's job — see [Key derivation (HKDF)](#key-derivation-hkdf). `SymmetricKey` exposes `BitCount`, value equality (`==`, `Equals`), and `IDisposable`.

## Authenticated encryption (AES-GCM, ChaChaPoly)

Both `AES.GCM` and `ChaChaPoly` are static classes exposing `Seal` and `Open`. The usable overloads take `byte[]` or `Foundation.Data` for the message and authenticated-data arguments.

### AES-GCM

```csharp
var key = new SymmetricKey(SymmetricKeySize.Bits256);

// Seal: message + key
AES.GCM.SealedBox box = AES.GCM.Seal(plaintext, key);

// Seal with additional authenticated data (AAD) — authenticated but not encrypted
byte[] aad = Encoding.UTF8.GetBytes("header-v1");
AES.GCM.SealedBox box2 = AES.GCM.Seal(plaintext, key, aad);

// Open: returns the recovered plaintext as byte[], throws on failure
byte[] recovered = AES.GCM.Open(box, key);
```

`AES.GCM.SealedBox` exposes:

| Member | Type | |
|---|---|---|
| `Ciphertext` | `byte[]` | the encrypted bytes |
| `Tag` | `byte[]` | the 16-byte (128-bit) authentication tag |
| `Nonce` | `AES.GCM.Nonce` | the nonce used |
| `Combined` | `byte[]?` | `nonce ‖ ciphertext ‖ tag` — store/transmit this |

Available `Seal` overloads (all return `AES.GCM.SealedBox`):

```csharp
SealedBox Seal(byte[] message, SymmetricKey key);
SealedBox Seal(Foundation.Data message, SymmetricKey key);
SealedBox Seal(byte[] message, SymmetricKey key, byte[] authenticatedData);
SealedBox Seal(byte[] message, SymmetricKey key, Foundation.Data authenticatedData);
SealedBox Seal(Foundation.Data message, SymmetricKey key, byte[] authenticatedData);
SealedBox Seal(Foundation.Data message, SymmetricKey key, Foundation.Data authenticatedData);
SealedBox Seal(IEnumerable<byte> message, SymmetricKey key);
```

`Open` overloads:

```csharp
byte[] Open(AES.GCM.SealedBox sealedBox, SymmetricKey key);
byte[] Open(AES.GCM.SealedBox sealedBox, SymmetricKey key, byte[] authenticatedData);
byte[] Open(AES.GCM.SealedBox sealedBox, SymmetricKey key, Foundation.Data authenticatedData);
```

> These `Seal` overloads generate a random nonce. To choose the nonce yourself, call the generic `Seal<TPlaintext>(message, key, nonce)` overload with an `AES.GCM.Nonce` (`new AES.GCM.Nonce()` or `AES.GCM.Nonce.FromByteArray(bytes)`). To rebuild a box for `Open`, pass the stored `Combined` bytes to `AES.GCM.SealedBox.FromByteArray(combined)`, or pass the separate parts to `AES.GCM.SealedBox.FromByteArrayByteArray(nonce, ciphertext, tag)`.

### ChaChaPoly

`ChaChaPoly` follows the same pattern, except that `Open` with authenticated data has only the generic `Open<TAuthenticatedData>` form:

```csharp
var box = ChaChaPoly.Seal(plaintext, key);
byte[] recovered = ChaChaPoly.Open(box, key);
```

`ChaChaPoly.SealedBox` exposes `Ciphertext`, `Tag`, `Nonce` (a `ChaChaPoly.Nonce`), and `Combined` — note `Combined` here is a non-null `byte[]`.

### Tamper detection

`Open` authenticates before returning. Opening with the wrong key (or tampered ciphertext) throws — it does not return garbage:

```csharp
try
{
    byte[] recovered = AES.GCM.Open(box, wrongKey);
}
catch (Exception ex)   // surfaces CryptoKit's authenticationFailure
{
    // do NOT trust any bytes — authentication failed
}
```

## Hashing

CryptoKit's SHA-2, SHA-3, and the insecure legacy hashes are exposed as **incremental** hashers: construct, `Update` one or more times, then `FinalizeSwift()` to get the digest.

> **There is no one-shot `SHA256.Hash(data)` static method.** Swift's `static func hash(data:)` is a generic protocol requirement and is not projected to C#. Use the instance flow below.

```csharp
using System.Text;
using CryptoKit;

byte[] data = Encoding.UTF8.GetBytes("hello");

using var hasher = new SHA256();
hasher.Update(data);                 // Update(ReadOnlySpan<byte>)
SHA256Digest digest = hasher.FinalizeSwift();

string hex = digest.Description;     // hex string, e.g. "SHA256 digest: 2cf24d…"
byte[] bytes = digest.ToArray();     // the 32 digest bytes
```

Available hash functions and their digest types:

| Hasher | Construct | Digest type | Static info |
|---|---|---|---|
| `SHA256` | `new SHA256()` | `SHA256Digest` | `SHA256.ByteCount`, `SHA256.BlockByteCount` |
| `SHA384` | `new SHA384()` | `SHA384Digest` | `SHA384.ByteCount`, … |
| `SHA512` | `new SHA512()` | `SHA512Digest` | `SHA512.ByteCount`, … |
| `SHA3_256` | `new SHA3_256()` | `SHA3_256Digest` | `SHA3_256.ByteCount`, … |
| `SHA3_384` | `new SHA3_384()` | `SHA3_384Digest` | `SHA3_384.ByteCount`, … |
| `SHA3_512` | `new SHA3_512()` | `SHA3_512Digest` | `SHA3_512.ByteCount`, … |
| `Insecure.MD5` | `new Insecure.MD5()` | `Insecure.MD5Digest` | legacy / interop only |
| `Insecure.SHA1` | `new Insecure.SHA1()` | `Insecure.SHA1Digest` | legacy / interop only |

Each hasher exposes:

```csharp
void Update(ReadOnlySpan<byte> bufferPointer);   // call repeatedly to stream
TDigest FinalizeSwift();                          // produce the digest
```

Digest types (`SHA256Digest`, …) implement `IDigest<T>` and value equality (`==`, `Equals`, `GetHashCode`), expose static `ByteCount`, and render as a hex string via `Description` or `ToString()`. `ToArray()` returns the digest bytes. You can also pass a digest to one of `SymmetricKey`'s digest factories, such as `SymmetricKey.FromCryptoKitSHA256Digest(digest)`, to wrap its bytes as key material (see [Symmetric keys](#symmetric-keys)), or to a P-curve signing key's `Signature(digest)` overload (see [Digital signatures](#digital-signatures)).

> `Insecure.MD5` and `Insecure.SHA1` are intentionally namespaced under `Insecure` because they are cryptographically broken. Use them only for non-security interop (e.g. matching a legacy checksum), never for new security work.

## Message authentication (HMAC)

HMAC is exposed as **static helpers per hash function**, on the extension classes `HMACSHA256CsmExtensions`, `HMACSHA384CsmExtensions`, `HMACSHA512CsmExtensions`, and their SHA-3 and `Insecure` counterparts. Both the one-shot path and the incremental builder are reachable through these classes. The `From{Hash}` factories, such as `HMACSHA256CsmExtensions.FromSHA256(key)`, return an `HMAC<H>` to feed with `Update`. You can also construct one directly with `new HMAC<SHA256>(key)`.

```csharp
using CryptoKit;

var key = new SymmetricKey(SymmetricKeySize.Bits256);
byte[] message = Encoding.UTF8.GetBytes("authenticate me");

// Compute a SHA-256 HMAC
HashedAuthenticationCode<SHA256> mac =
    HMACSHA256CsmExtensions.AuthenticationCode(message, key);

// Verify a received code against the message (constant-time inside Swift)
byte[] receivedMac = GetMacBytes();
bool ok = HMACSHA256CsmExtensions.IsValidAuthenticationCode(receivedMac, message, key);
```

Each `HMACSHA{256,384,512}CsmExtensions` class provides:

| Method | Returns | |
|---|---|---|
| `AuthenticationCode(byte[] data, SymmetricKey key)` | `HashedAuthenticationCode<H>` | compute the MAC |
| `AuthenticationCode(Foundation.Data data, SymmetricKey key)` | `HashedAuthenticationCode<H>` | |
| `IsValidAuthenticationCode(byte[] code, byte[] data, SymmetricKey key)` | `bool` | verify raw MAC bytes |
| `IsValidAuthenticationCode(Foundation.Data code, …)` | `bool` | several `code`-type overloads (`byte[]`, `Data`, `SymmetricKey`, the `*Digest` types) |
| `From{Hash}(SymmetricKey key)` | `HMAC<H>` | construct the incremental builder (`FromSHA256`, `FromSHA384`, …) |
| `Update(HMAC<H> self, byte[] data)` | `void` | incremental update (also takes `Foundation.Data`), call repeatedly |
| `FinalizeSwift(HMAC<H> self)` | `HashedAuthenticationCode<H>` | finish and return the MAC |

The incremental flow mirrors Swift's `var h = HMAC<SHA256>(key:); h.update(data:); h.finalize()`:

```csharp
using var hmac = HMACSHA256CsmExtensions.FromSHA256(key);
HMACSHA256CsmExtensions.Update(hmac, message[..10]);
HMACSHA256CsmExtensions.Update(hmac, message[10..]);
HashedAuthenticationCode<SHA256> mac = HMACSHA256CsmExtensions.FinalizeSwift(hmac);
// byte-identical to HMACSHA256CsmExtensions.AuthenticationCode(message, key)
```

`HashedAuthenticationCode<H>` is `IDisposable`, and `ToArray()` returns the MAC bytes. To verify a received MAC, pass its bytes to the matching `IsValidAuthenticationCode(byte[] code, …)` overload rather than comparing bytes yourself.

## Key agreement

Elliptic-curve Diffie-Hellman is available on the `KeyAgreement` nested classes of `Curve25519`, `P256`, `P384`, and `P521`. Generate a private key, exchange public keys, and derive a `SharedSecret`.

```csharp
using CryptoKit;

// Each side generates a key pair
using var alicePrivate = new Curve25519.KeyAgreement.PrivateKey();
using var bobPrivate   = new Curve25519.KeyAgreement.PrivateKey();

Curve25519.KeyAgreement.PublicKey alicePublic = alicePrivate.PublicKey;
Curve25519.KeyAgreement.PublicKey bobPublic   = bobPrivate.PublicKey;

// Exchange the public keys (alicePublic.RawRepresentation is the byte[] to send),
// then each side derives the same shared secret:
SharedSecret secret = alicePrivate.SharedSecretFromKeyAgreement(bobPublic);
```

Key-agreement members (same shape for `Curve25519`, `P256`, `P384`, `P521`):

| Member | Type | |
|---|---|---|
| `new …KeyAgreement.PrivateKey()` | — | generate a fresh private key |
| `.PublicKey` | `…KeyAgreement.PublicKey` | the matching public key |
| `.RawRepresentation` | `byte[]` | serialize the key for transport |
| `.SharedSecretFromKeyAgreement(publicKeyShare)` | `SharedSecret` | derive the ECDH shared secret |

`SharedSecret` is `IDisposable`, supports value equality, and renders via `Description`/`ToString()`.

`SharedSecret`'s own derivation methods — `hkdfDerivedSymmetricKey(using:salt:sharedInfo:outputByteCount:)` and `x963DerivedSymmetricKey(using:sharedInfo:outputByteCount:)` — are **not** projected (they constrain a protocol with associated types), so the agreement output has to be routed through HKDF explicitly:

```csharp
using SharedSecret secret = alicePrivate.SharedSecretFromKeyAgreement(bobPublic);

// 1. wrap the raw agreement output as input key material (a conversion, not a derivation)
using SymmetricKey ikm = SymmetricKey.FromCryptoKitSharedSecret(secret);

// 2. derive an actual encryption key from it
using SymmetricKey sessionKey = HKDFSHA256CsmExtensions.DeriveKey(
    ikm,
    salt: Encoding.UTF8.GetBytes("my-app-salt"),
    info: Encoding.UTF8.GetBytes("session key v1"),
    outputByteCount: 32);
```

`SymmetricKey.FromCryptoKitSharedSecret(secret)` on its own is **not** a substitute for that second step. It hands back the raw ECDH output as key material — no salt, no context string, no chosen output length — and for P-384/P-521 the raw secret is 48/66 bytes, which is not an AES key size at all. Feed it to HKDF before using it to encrypt.

There is no projected X9.63 KDF. `SharedSecret.ToArray()` returns the raw agreement output, so if you need X9.63 to interoperate with an existing protocol, you can run your own implementation over those bytes.

## Key derivation (HKDF)

HKDF is projected the same way HMAC is: the CSM engine monomorphizes `HKDF<H>` into a static extension class per hash function — `HKDFSHA256CsmExtensions`, `HKDFSHA384CsmExtensions`, `HKDFSHA512CsmExtensions`, `HKDFSHA3_256CsmExtensions`, `HKDFSHA3_384CsmExtensions`, `HKDFSHA3_512CsmExtensions`, plus `HKDFCryptoKit_Insecure_SHA1CsmExtensions` and `HKDFCryptoKit_Insecure_MD5CsmExtensions` for legacy interop. `HKDF<H>` itself carries no callable members beyond `Payload`/`Dispose` — use the extension classes.

Each class exposes the same key derivation overloads (RFC 5869 extract-then-expand, requires iOS 14 / macOS 11 / tvOS 14 / watchOS 7):

| Member | |
|---|---|
| `DeriveKey(SymmetricKey inputKeyMaterial, byte[] salt, byte[] info, nint outputByteCount)` | full form |
| `DeriveKey(SymmetricKey inputKeyMaterial, Data salt, Data info, nint outputByteCount)` | `Foundation.Data` form (mixed `byte[]` and `Data` forms exist too) |
| `DeriveKey(SymmetricKey inputKeyMaterial, byte[] info, nint outputByteCount)` | empty salt |
| `DeriveKeyInputKeyMaterialSaltOutputByteCount(SymmetricKey inputKeyMaterial, byte[] salt, nint outputByteCount)` | empty info |
| `DeriveKey(SymmetricKey inputKeyMaterial, nint outputByteCount)` | empty salt and empty info |

```csharp
using var ikm = SymmetricKey.FromByteArray(inputKeyMaterial);
using SymmetricKey key = HKDFSHA256CsmExtensions.DeriveKey(
    ikm,
    Encoding.UTF8.GetBytes("salt"),
    Encoding.UTF8.GetBytes("context string"),
    32);                       // key.BitCount == 256
```

The `expand` and `extract` entry points of `HKDF<H>` are not projected on their own (same associated-type constraint), so a protocol that needs a bare PRK expansion has to be built from HMAC instead.


## Digital signatures

ECDSA signing on the `Signing` nested classes of `P256`, `P384`, and `P521` and Ed25519 signing on `Curve25519.Signing` both have concrete overloads.

For the P-curves, `Signature(...)` takes `byte[]`, `Foundation.Data` or a digest (`SHA256Digest`, `SHA384Digest`, and so on) and returns an `ECDSASignature`. The public key's `IsValidSignature(signature, ...)` takes the same argument types.

```csharp
using var signingKey = new P256.Signing.PrivateKey();
byte[] message = Encoding.UTF8.GetBytes("sign me");

using var signature = signingKey.Signature(message);
byte[] der = signature.DerRepresentation;   // or RawRepresentation
bool ok = signingKey.PublicKey.IsValidSignature(signature, message);

// Rebuild a received signature from its bytes
using var received = Swift.CryptoKit.P256.Signing.ECDSASignature.FromDerRepresentation(der);
```

The signature types are `Swift.CryptoKit.P256.Signing.ECDSASignature` and its P-384 and P-521 counterparts, supplied by the shared `SwiftBindings.Apple` package. `RawRepresentation` and `DerRepresentation` return the signature bytes, and `FromRawRepresentation` and `FromDerRepresentation` rebuild a signature from bytes. This package's tests cover P-curve key generation and serialization but do not yet run a P-curve sign and verify round trip.

Other P-curve signing key members:

| Member | Type | |
|---|---|---|
| `new …Signing.PrivateKey()` | — | generate a signing key |
| `.PublicKey` | `…Signing.PublicKey` | the verification key |
| `.RawRepresentation` | `byte[]` | serialize the private key |
| `pub.RawRepresentation` / `.CompressedRepresentation` / `.X963Representation` / `.DerRepresentation` / `.PemRepresentation` | `byte[]` / `string` | serialize the public key |
| `…Signing.PrivateKey.FromByteArray(byte[])` / `.FromData(Data)` | `…Signing.PrivateKey` | import a private key |

**Curve25519/Ed25519 signing and verification** are both available as concrete `byte[]` / `Foundation.Data` overloads — `Signature(...)` returns `byte[]` (the raw Ed25519 signature) rather than a typed `ECDSASignature`, and those bytes go straight back into `IsValidSignature(byte[] signature, byte[] data)`:

```csharp
using var signingKey = new Curve25519.Signing.PrivateKey();
byte[] message = Encoding.UTF8.GetBytes("sign me");
byte[] sig = signingKey.Signature(message);           // byte[] overload
// or: signingKey.Signature(Foundation.Data data)

Curve25519.Signing.PublicKey pub = signingKey.PublicKey;  // .RawRepresentation is byte[]
bool ok = pub.IsValidSignature(sig, message);             // byte[] overloads
```

## Errors

Throwing CryptoKit calls surface as a Swift error projected through `CryptoKitError`, a class with a `CaseTag` discriminator and payload-less static singletons.

```csharp
public enum CryptoKitError.CaseTag : uint
{
    UnderlyingCoreCryptoError,
    IncorrectKeySize,
    IncorrectParameterSize,
    AuthenticationFailure,
    WrapFailure,
    UnwrapFailure,
    InvalidParameter,
}
```

Compare cases by name, because the numeric values of this C# enum do not match Swift's case order.

Static singletons and helpers:

```csharp
CryptoKitError e = CryptoKitError.AuthenticationFailure;
if (e.Tag == CryptoKitError.CaseTag.AuthenticationFailure) { /* … */ }

// The one case with a payload:
CryptoKitError underlying = CryptoKitError.UnderlyingCoreCryptoError(errCode);
if (underlying.TryGetUnderlyingCoreCryptoError(out int code)) { /* … */ }
```

`CryptoKitError` supports value equality (`==`, `Equals`). A separate plain enum, `CryptoKitASN1Error : int`, covers ASN.1/PEM decoding faults (`InvalidFieldIdentifier = 0` … `InvalidPEMDocument = 7`).

When a call like `AES.GCM.Open` fails authentication, catch the thrown exception (it carries the `authenticationFailure` semantics) and treat all output as untrusted.

## Known limitations

This package provides **concrete `byte[]` and `Foundation.Data` overloads** for CryptoKit's generic methods, covering the common cases. A few Swift APIs are not bound:

- **One-shot `static func hash(data:)`** on the hash functions — not projected. Use the incremental `new SHA256()` → `Update` → `FinalizeSwift()` flow.
- **`SharedSecret.hkdfDerivedSymmetricKey` / `.x963DerivedSymmetricKey`** — not projected (both constrain a protocol with associated types). HKDF itself **is** reachable through `HKDFSHA*CsmExtensions.DeriveKey(...)`: convert the secret with `SymmetricKey.FromCryptoKitSharedSecret(secret)` and pass it as the input key material, with your own salt, info and output length (see [Key derivation (HKDF)](#key-derivation-hkdf)). The raw conversion on its own is key material, not a derived key. X9.63 has no projected equivalent.

KEM decapsulation is available as concrete overloads (`MLKEM768.PrivateKey.Decapsulate(byte[] encapsulated)`, `Decapsulate(Data encapsulated)`, and the matching overloads on `MLKEM1024` and the Secure Enclave KEM key types), and `new MLKEM768.PrivateKey()` creates a key. This package's tests do not yet run a KEM encapsulate-and-decapsulate round trip.

The package's test suite runs the `byte[]` and `Foundation.Data` paths on the iOS simulator and on a physical device: hashing, AES-GCM and ChaChaPoly seal and open, one-shot and incremental HMAC, HKDF derivation (RFC 5869 vectors), ECDH key agreement, Ed25519 and ML-DSA-65 sign and verify, and P-curve key generation and serialization, cross-checked against `System.Security.Cryptography` where an equivalent exists. Gaps in test coverage:

- **P-curve ECDSA sign and verify** and **HPKE** `Sender` / `Recipient` round trips are not exercised by these tests.
- Other bound members have not been runtime-tested by this package yet.

## Memory & threading

Generated CryptoKit types implement `ISwiftObject` / `IDisposable`. For short-lived locals the finalizer cleans up, but `using var` is the recommended pattern for deterministic cleanup — `Dispose` is safe on every generated type and double-Dispose is a no-op.

```csharp
using var hasher = new SHA256();
using var key = new SymmetricKey(SymmetricKeySize.Bits256);
using var signingKey = new P256.Signing.PrivateKey();
```

- **Sensitive material.** `SymmetricKey`, the private-key types, and `SharedSecret` hold secret bytes. Dispose them as soon as you're done so the underlying Swift buffer is released promptly rather than waiting on the finalizer.
- **`Sendable`.** Many CryptoKit value types (e.g. `AES.GCM.SealedBox`, the key types) are marked `[SwiftSendable]` — they may be shared across .NET threads without external synchronization. The operations themselves are stateless static calls.
- **Static singletons are cached.** `SymmetricKeySize.Bits256`, `CryptoKitError.AuthenticationFailure`, etc. return cached instances; don't dispose them.

## Reference links

- [Apple — CryptoKit](https://developer.apple.com/documentation/cryptokit) — upstream documentation and full API semantics
- [Apple — Performing common cryptographic operations](https://developer.apple.com/documentation/cryptokit/performing-common-cryptographic-operations)
