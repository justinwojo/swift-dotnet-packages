using System.Text.RegularExpressions;

namespace SwiftBindings.Build.Models;

/// <summary>
/// Which pairings a package exists on. A package whose framework first ships in a newer Xcode
/// SDK (MusicUnderstanding: the 27 SDKs) cannot be built on a pairing whose Xcode is older, so
/// its package csproj declares the floor once:
/// <code>&lt;SwiftBindingsMinimumXcode&gt;27.0&lt;/SwiftBindingsMinimumXcode&gt;</code>
/// Everything that iterates pairings reads that one property: <c>Directory.Build.targets</c>
/// refuses the build with a named error, RegressionValidate reports the package as not
/// applicable (no cells, its reason, never a failure and never missing coverage), and the pack
/// and merge steps expect exactly the applicable pairings' copies. A package without the
/// property applies to every pairing.
/// </summary>
public static class PairingApplicability
{
    /// <summary>The MSBuild property a package csproj declares its floor with.</summary>
    public const string PropertyName = "SwiftBindingsMinimumXcode";

    static readonly Regex MinimumXcodePattern = new(
        $@"<{PropertyName}(?<cond>[^>]*)>(?<v>[^<]*)</{PropertyName}>",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// The minimum Xcode a csproj declares, or null when it declares none. A conditional or
    /// unparseable declaration is refused: the harness reads the value without evaluating MSBuild,
    /// so a value that depends on evaluation would make the harness and the build disagree.
    /// </summary>
    public static Version? ReadMinimumXcode(string csprojText, string source)
    {
        Version? found = null;
        foreach (Match m in MinimumXcodePattern.Matches(csprojText))
        {
            if (m.Groups["cond"].Value.Trim().Length > 0)
                throw new InvalidOperationException(
                    $"{source}: <{PropertyName}> must be unconditional; the harness reads it without evaluating MSBuild.");
            var raw = m.Groups["v"].Value.Trim();
            if (!TryParseXcode(raw, out var v))
                throw new InvalidOperationException(
                    $"{source}: <{PropertyName}>{raw}</{PropertyName}> is not an Xcode version (major.minor).");
            if (found is not null && found != v)
                throw new InvalidOperationException(
                    $"{source}: <{PropertyName}> is declared twice with different values ({found}, {v}).");
            found = v;
        }
        return found;
    }

    /// <summary>The strictest floor across a library's package csprojs (null when none declares one).</summary>
    public static Version? MinimumXcode(IEnumerable<(string Path, string Text)> csprojs)
    {
        Version? max = null;
        foreach (var (path, text) in csprojs)
            if (ReadMinimumXcode(text, path) is { } v && (max is null || v > max))
                max = v;
        return max;
    }

    /// <summary>
    /// Why <paramref name="package"/> does not exist on <paramref name="pairing"/>, or null when it
    /// does. The reason names the floor and the pairing's Xcode so a reader never has to look
    /// either up.
    /// </summary>
    public static string? NotApplicableReason(string package, Version? minimumXcode, ToolchainPairing pairing)
    {
        if (minimumXcode is null)
            return null;
        if (!TryParseXcode(pairing.XcodeVersion, out var xcode))
            throw new InvalidOperationException(
                $"pairing {pairing.Name}: xcodeVersion '{pairing.XcodeVersion}' is not an Xcode version (major.minor).");
        return xcode >= minimumXcode
            ? null
            : $"{package} needs Xcode {minimumXcode} or later ({PropertyName}); {pairing.Name} builds with Xcode {pairing.XcodeVersion}";
    }

    /// <summary>The pairings, in <see cref="ToolchainPairing.All"/> order, a package exists on.</summary>
    public static IReadOnlyList<ToolchainPairing> Applicable(
        string package, Version? minimumXcode, IEnumerable<ToolchainPairing> pairings) =>
        pairings.Where(p => NotApplicableReason(package, minimumXcode, p) is null).ToList();

    static bool TryParseXcode(string raw, out Version version)
    {
        version = new Version(0, 0);
        // major.minor only, so two spellings of one version (27.0, 27.0.0) never compare unequal.
        if (!Regex.IsMatch(raw, @"^\d+\.\d+$"))
            return false;
        version = Version.Parse(raw);
        return true;
    }
}
