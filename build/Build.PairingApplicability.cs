using Nuke.Common.IO;
using SwiftBindings.Build.Models;

/// <summary>
/// Per-package pairing applicability (see <see cref="PairingApplicability"/>): the harness side of
/// <c>&lt;SwiftBindingsMinimumXcode&gt;</c>. One reader, used by RegressionValidate, the pack and
/// merge targets and the CI matrix, so they cannot disagree about where a package exists.
/// </summary>
partial class Build
{
    /// <summary>A library's package csprojs: every <c>SwiftBindings.*.csproj</c> outside <c>tests/</c>, <c>bin/</c> and <c>obj/</c>.</summary>
    static IEnumerable<string> PackageCsprojsIn(AbsolutePath libDir) =>
        Directory.EnumerateFiles(libDir, "SwiftBindings.*.csproj", SearchOption.AllDirectories)
            .Where(p => !p.Contains("/tests/", StringComparison.Ordinal) && !p.Contains("/obj/", StringComparison.Ordinal)
                        && !p.Contains("/bin/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);

    /// <summary>The minimum Xcode a library's package csprojs declare (null: every pairing).</summary>
    Version? LibraryMinimumXcode(string library) =>
        PairingApplicability.MinimumXcode(PackageCsprojsIn(LibraryDir(library)).Select(p => (p, File.ReadAllText(p))));

    /// <summary>Why <paramref name="library"/> does not exist on <paramref name="pairing"/>, or null when it does.</summary>
    string? NotApplicableReason(string library, ToolchainPairing pairing) =>
        PairingApplicability.NotApplicableReason(library, LibraryMinimumXcode(library), pairing);

    /// <summary>Every pairing record, in <see cref="ToolchainPairing.All"/> order.</summary>
    static IReadOnlyList<ToolchainPairing> AllPairingRecords() =>
        ToolchainPairing.All.Select(p => ToolchainPairing.Load(RootDirectory / "toolchains", p)).ToList();

    /// <summary>The pairings <paramref name="library"/> is built, packed and merged on, oldest first.</summary>
    IReadOnlyList<ToolchainPairing> ApplicablePairings(string library) =>
        PairingApplicability.Applicable(library, LibraryMinimumXcode(library), AllPairingRecords());

    /// <summary>
    /// The pairing a merge of <paramref name="library"/> runs on: the oldest one it exists on. The
    /// merge restores the package csproj, which an inapplicable pairing refuses (SWIFTPKG001).
    /// </summary>
    ToolchainPairing MergePairing(string library) =>
        ApplicablePairings(library).FirstOrDefault()
        ?? throw new InvalidOperationException(
            $"{library} exists on no supported pairing: {NotApplicableReason(library, AllPairingRecords()[^1])}");
}
