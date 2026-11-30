using System.Text.RegularExpressions;
using Nuke.Common;
using Nuke.Common.IO;
using Serilog;
using SwiftBindings.Build.Models;

partial class Build
{
    /// <summary>
    /// Self-test for per-package pairing applicability (<c>SwiftBindingsMinimumXcode</c>): the
    /// reader, the reasons, the repo's real declarations, the MSBuild side agreeing with the pairing
    /// records, and every consumer of the answer — the RegressionValidate matrix and artifact
    /// verdict, the all-pairings judge, and the merge's contribution contract. In-process; no
    /// toolchain, simulator or package needed.
    /// </summary>
    Target TestPairingApplicability => _ => _
        .Description("Self-test for per-package pairing applicability (SwiftBindingsMinimumXcode)")
        .Executes(() =>
        {
            var failures = new List<string>();
            void Check(string name, bool ok, string? detail = null)
            {
                if (ok) Log.Information("[ok]   {Name}", name);
                else { Log.Error("[FAIL] {Name}{Detail}", name, detail is null ? "" : ": " + detail); failures.Add(name); }
            }
            static bool Throws(Action a) { try { a(); return false; } catch (InvalidOperationException) { return true; } }

            // ── 1. Reading the declaration ────────────────────────────────────
            Check("a csproj without the property applies everywhere",
                PairingApplicability.ReadMinimumXcode("<Project><PropertyGroup /></Project>", "t") is null);
            Check("27.0 is read",
                PairingApplicability.ReadMinimumXcode("<SwiftBindingsMinimumXcode> 27.0 </SwiftBindingsMinimumXcode>", "t") == new Version(27, 0));
            Check("a conditional declaration is refused (the harness does not evaluate MSBuild)",
                Throws(() => PairingApplicability.ReadMinimumXcode(
                    "<SwiftBindingsMinimumXcode Condition=\"'$(X)' == ''\">27.0</SwiftBindingsMinimumXcode>", "t")));
            Check("a bare major is refused (27 and 27.0 must not be two spellings)",
                Throws(() => PairingApplicability.ReadMinimumXcode("<SwiftBindingsMinimumXcode>27</SwiftBindingsMinimumXcode>", "t")));
            Check("a non-version is refused",
                Throws(() => PairingApplicability.ReadMinimumXcode("<SwiftBindingsMinimumXcode>latest</SwiftBindingsMinimumXcode>", "t")));
            Check("two different declarations are refused",
                Throws(() => PairingApplicability.ReadMinimumXcode(
                    "<SwiftBindingsMinimumXcode>27.0</SwiftBindingsMinimumXcode><SwiftBindingsMinimumXcode>26.0</SwiftBindingsMinimumXcode>", "t")));
            Check("a library's floor is the strictest of its package csprojs",
                PairingApplicability.MinimumXcode(new[]
                {
                    ("a", "<SwiftBindingsMinimumXcode>26.0</SwiftBindingsMinimumXcode>"),
                    ("b", "<Project />"),
                    ("c", "<SwiftBindingsMinimumXcode>27.0</SwiftBindingsMinimumXcode>"),
                }) == new Version(27, 0));

            // ── 2. Reasons against the real pairing records ───────────────────
            var records = AllPairingRecords();
            var byName = records.ToDictionary(p => p.Name);
            var reason = PairingApplicability.NotApplicableReason("Pkg", new Version(27, 0), byName["net10-xcode26"]);
            Check("a 27.0 floor is not applicable on net10-xcode26, and the reason names both versions",
                reason is not null && reason.Contains("Xcode 27.0") && reason.Contains("Xcode 26.3") && reason.Contains("net10-xcode26"),
                reason);
            Check("a 27.0 floor applies on both Xcode 27.2 pairings",
                PairingApplicability.NotApplicableReason("Pkg", new Version(27, 0), byName["net10-xcode27"]) is null
                && PairingApplicability.NotApplicableReason("Pkg", new Version(27, 0), byName["net11-xcode27"]) is null);
            Check("a floor equal to the pairing's Xcode applies",
                PairingApplicability.NotApplicableReason("Pkg", new Version(27, 2), byName["net10-xcode27"]) is null);
            Check("no floor applies on every pairing",
                records.All(p => PairingApplicability.NotApplicableReason("Pkg", null, p) is null));
            Check("Applicable keeps the pairing order",
                string.Join(",", PairingApplicability.Applicable("Pkg", new Version(27, 0), records).Select(p => p.Name))
                    == "net10-xcode27,net11-xcode27");

            // ── 3. The repo's real declarations ───────────────────────────────
            Check("MusicUnderstanding exists on the two Xcode 27.2 pairings only",
                string.Join(",", ApplicablePairings("MusicUnderstanding").Select(p => p.Name)) == "net10-xcode27,net11-xcode27",
                string.Join(",", ApplicablePairings("MusicUnderstanding").Select(p => p.Name)));
            Check("MusicUnderstanding merges on net10-xcode27, whose CI runner carries Xcode 27",
                MergePairing("MusicUnderstanding").Name == "net10-xcode27" && MergePairing("MusicUnderstanding").CiRunner == "xcode-27",
                $"{MergePairing("MusicUnderstanding").Name} on {MergePairing("MusicUnderstanding").CiRunner}");
            var everywhere = DiscoverAllEntries().Select(e => e.Library)
                .Where(l => l != "MusicUnderstanding")
                .Where(l => ApplicablePairings(l).Count != ToolchainPairing.All.Count)
                .ToList();
            Check("every other package exists on every pairing", everywhere.Count == 0, string.Join(", ", everywhere));
            Check("an unrestricted package merges on the default pairing",
                MergePairing("WorkoutKit").Name == ToolchainPairing.Default);

            // ── 4. The MSBuild side agrees with the pairing records ───────────
            var props = File.ReadAllText(RootDirectory / "Directory.Build.props");
            foreach (var p in records)
            {
                var value = Regex.Matches(props,
                        @"<SwiftBindingsXcodeVersion Condition=""'\$\(SwiftBindingsPairing\)' (?<op>==|!=) '(?<name>[^']+)'"">(?<v>[^<]+)</SwiftBindingsXcodeVersion>")
                    .Where(m => (m.Groups["op"].Value == "==") == (m.Groups["name"].Value == p.Name))
                    .Select(m => m.Groups["v"].Value)
                    .ToList();
                Check($"Directory.Build.props gives {p.Name} Xcode {p.XcodeVersion}",
                    value.Count == 1 && value[0] == p.XcodeVersion, string.Join(";", value));
            }
            var targets = File.ReadAllText(RootDirectory / "Directory.Build.targets");
            Check("Directory.Build.targets refuses a package below its floor with SWIFTPKG001",
                targets.Contains("Name=\"_SwiftBindingsBelowMinimumXcode\"", StringComparison.Ordinal)
                && targets.Contains("Code=\"SWIFTPKG001\"", StringComparison.Ordinal)
                && targets.Contains("VersionLessThan('$(SwiftBindingsXcodeVersion)', '$(SwiftBindingsMinimumXcode)')", StringComparison.Ordinal));

            // ── 5. RegressionValidate: matrix and artifact verdict ────────────
            var saved = _notApplicable;
            try
            {
                _notApplicable = new Dictionary<string, string> { ["Pkg"] = "Pkg needs Xcode 27.0 or later (test)" };
                var matrix = RenderMatrix(new[] { "Other", "Pkg" }, new[] { CellPlatform.IosSim },
                    new[] { new CellOutcome(new Cell("Other", CellPlatform.IosSim), CellResult.Pass, null, TimeSpan.FromSeconds(1)) },
                    TimeSpan.FromSeconds(1));
                var pkgRow = matrix.Split('\n').FirstOrDefault(l => l.StartsWith("Pkg ", StringComparison.Ordinal)) ?? "";
                Check("the matrix shows an N/A row for a package absent from the pairing",
                    pkgRow.Contains(NotApplicableLabel, StringComparison.Ordinal), pkgRow);
                Check("the matrix names the reason under 'Not applicable on'",
                    matrix.Contains("Not applicable on ", StringComparison.Ordinal)
                    && matrix.Contains("Pkg: Pkg needs Xcode 27.0 or later (test)", StringComparison.Ordinal), matrix);
                Check("an N/A package is not a failure",
                    !matrix.Contains("Failures:", StringComparison.Ordinal), matrix);
            }
            finally
            {
                _notApplicable = saved;
            }

            // ── 6. The all-pairings judge ─────────────────────────────────────
            var all = ToolchainPairing.All.ToList();
            string[] n10 = { "mono" }, n11 = { "coreclr-interpreter", "coreclr-r2r" };
            var naThenGreen = JudgePairingsForTest(all, new[]
            {
                ("net10-xcode26", NotApplicableVerdict, false, Array.Empty<string>(), Array.Empty<string>()),
                ("net10-xcode27", "PASS", true, n10, n10),
                ("net11-xcode27", "PASS", true, n11, n11),
            });
            Check("a pairing with only N/A packages neither fails nor makes the run incomplete",
                naThenGreen.Verdict == "PASS" && naThenGreen.Complete,
                $"{naThenGreen.Verdict} complete={naThenGreen.Complete} {string.Join("; ", naThenGreen.Reasons)}");
            var naThenRed = JudgePairingsForTest(all, new[]
            {
                ("net10-xcode26", NotApplicableVerdict, false, Array.Empty<string>(), Array.Empty<string>()),
                ("net10-xcode27", "FAIL", true, n10, Array.Empty<string>()),
                ("net11-xcode27", "PASS", true, n11, n11),
            });
            Check("an N/A pairing does not mask a failing one", naThenRed.Verdict == "FAIL", naThenRed.Verdict);
            var allNa = JudgePairingsForTest(all, all.Select(p =>
                (p, NotApplicableVerdict, false, Array.Empty<string>(), Array.Empty<string>())).ToArray());
            Check("all pairings N/A is NOT-APPLICABLE, never PASS", allNa.Verdict == NotApplicableVerdict, allNa.Verdict);

            // ── 7. The merge's contribution contract ──────────────────────────
            var ids = new HashSet<string>(StringComparer.Ordinal) { "SwiftBindings.Apple.Pkg" };
            var applicable = new[] { "net10-xcode27", "net11-xcode27" };
            HashSet<string> Packed(params string[] from) =>
                new(from.Length == 0 ? Array.Empty<string>() : ids, StringComparer.Ordinal);
            string? Why(string p) => p == "net10-xcode26" ? "Pkg needs Xcode 27.0 or later" : null;
            Check("merge: the two applicable copies and nothing from net10-xcode26 is accepted",
                !Throws(() => CheckMergeContributions("Pkg", ids, applicable,
                    p => p == "net10-xcode26" ? Packed() : Packed("x"), Why)));
            Check("merge: a copy from a pairing the package does not exist on is refused",
                Throws(() => CheckMergeContributions("Pkg", ids, applicable, _ => Packed("x"), Why)));
            Check("merge: a missing applicable copy is refused",
                Throws(() => CheckMergeContributions("Pkg", ids, applicable,
                    p => p == "net11-xcode27" ? Packed("x") : Packed(), Why)));
            Check("merge: an unrestricted package still needs all three copies",
                Throws(() => CheckMergeContributions("Pkg", ids, ToolchainPairing.All,
                    p => p == "net10-xcode26" ? Packed() : Packed("x"), _ => null))
                && !Throws(() => CheckMergeContributions("Pkg", ids, ToolchainPairing.All, _ => Packed("x"), _ => null)));
            Check("merge: a package on no pairing is refused",
                Throws(() => CheckMergeContributions("Pkg", ids, Array.Empty<string>(), _ => Packed(), Why)));
            var copies = PairingApplicability.Applicable("Pkg", new Version(27, 0), records)
                .SelectMany(p => new[] { "ios", "tvos" }.Select(p.CopyTfm)).ToList();
            Check("merge: a 27.0 iOS+tvOS package expects exactly the four 27.2 copies",
                string.Join(";", copies) == "net10.0-ios27.2;net10.0-tvos27.2;net11.0-ios27.2;net11.0-tvos27.2",
                string.Join(";", copies));

            // PublishRelease's merged-package check owes only the pairings the package exists on.
            var scratch = (AbsolutePath)Directory.CreateTempSubdirectory("pairing-applicability-").FullName;
            try
            {
                AbsolutePath FakeNupkg(string id, params string[] tfms)
                {
                    var path = scratch / $"{id}.{tfms.Length}.nupkg";
                    using var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create);
                    using (var w = new StreamWriter(zip.CreateEntry($"{id}.nuspec").Open()))
                        w.Write($"<?xml version=\"1.0\"?><package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\"><metadata><id>{id}</id></metadata></package>");
                    foreach (var tfm in tfms)
                        using (var w = new StreamWriter(zip.CreateEntry($"lib/{tfm}/{id}.dll").Open()))
                            w.Write("x");
                    return path;
                }
                const string mu = "SwiftBindings.Apple.MusicUnderstanding";
                var muMissing = PairingsWithoutCopy(FakeNupkg(mu, "net10.0-ios27.2", "net10.0-tvos27.2", "net11.0-ios27.2", "net11.0-tvos27.2"));
                Check("publish: a merged MusicUnderstanding package with the four 27.2 copies is complete",
                    muMissing.Count == 0, string.Join(", ", muMissing));
                Check("publish: one pairing's MusicUnderstanding contribution is still refused",
                    PairingsWithoutCopy(FakeNupkg(mu, "net10.0-ios27.2")).SequenceEqual(new[] { "net11-xcode27" }));
                Check("publish: an unrestricted package still owes the net10-xcode26 copy",
                    PairingsWithoutCopy(FakeNupkg("SwiftBindings.Apple.Translation", "net10.0-ios27.2", "net11.0-ios27.2"))
                        .SequenceEqual(new[] { "net10-xcode26" }));
            }
            finally { Directory.Delete(scratch, recursive: true); }

            if (failures.Count > 0)
                throw new InvalidOperationException(
                    $"TestPairingApplicability: {failures.Count} assertion(s) failed:\n  " + string.Join("\n  ", failures));
            Log.Information("TestPairingApplicability: all assertions passed");
        });
}
