using Nuke.Common;
using Serilog;
using SwiftBindings.Build.Models;

partial class Build
{
    /// <summary>
    /// Self-test for the rules of <see cref="MauiConsume"/>: package selection, the edits to the MAUI
    /// template, the checks chosen per assembly, and both verdicts — including that the broken runtime's
    /// own SWIFTBIND136 line fails the gate. In-process; no maui workload, package or simulator needed.
    /// </summary>
    Target TestMauiConsume => _ => _
        .Description("Self-test for the MAUI consumer gate's package selection, template edits and verdicts")
        .Executes(() =>
        {
            var failures = new List<string>();
            void Check(string name, bool ok, string? detail = null)
            {
                if (ok) Log.Information("[ok]   {Name}", name);
                else { Log.Error("[FAIL] {Name}{Detail}", name, detail is null ? "" : ": " + detail); failures.Add(name); }
            }
            static string? Thrown(Action a) { try { a(); return null; } catch (InvalidOperationException e) { return e.Message; } }

            // ── 1. Packages ───────────────────────────────────────────────────
            var ios = new[] { "ios" };
            var both = new[] { "ios", "maccatalyst" };
            var repo = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["SwiftBindings.Stripe"] = ios, ["SwiftBindings.Stripe.Core"] = ios, ["SwiftBindings.Apple.TipKit"] = both,
            };
            var none = new Dictionary<string, string>();
            var feed = new[] { "SwiftBindings.Stripe.26.0.1.nupkg", "SwiftBindings.Stripe.Core.26.0.1.1.nupkg", "SwiftBindings.Runtime.11.1.3.nupkg" };
            var staged = MauiConsumer.SelectPackages(repo, feed, none);
            Check("the default is every staged package of this repository, and nothing else",
                string.Join(",", staged.Select(p => $"{p.Id}={p.Version}:{p.FromFeed}"))
                    == "SwiftBindings.Stripe=26.0.1:True,SwiftBindings.Stripe.Core=26.0.1.1:True",
                string.Join(",", staged));
            Check("two staged versions of one package are refused",
                Thrown(() => MauiConsumer.SelectPackages(repo, feed.Append("SwiftBindings.Stripe.25.0.0.nupkg").ToList(), none))
                    ?.Contains("25.0.0, 26.0.1", StringComparison.Ordinal) == true);
            Check("a feed without our packages is refused",
                Thrown(() => MauiConsumer.SelectPackages(repo, Array.Empty<string>(), none)) is not null);
            var requested = MauiConsumer.SelectPackages(repo, feed, new Dictionary<string, string>
            {
                ["SwiftBindings.Stripe"] = "26.0.1", ["SwiftBindings.Apple.TipKit"] = "27.2.1",
            });
            Check("a requested version comes from the feed when it is there and from nuget.org when it is not",
                requested.Count == 2 && requested.Single(p => p.Id == "SwiftBindings.Stripe").FromFeed
                                     && !requested.Single(p => p.Id == "SwiftBindings.Apple.TipKit").FromFeed);
            Check("a requested package this repository does not ship is refused",
                Thrown(() => MauiConsumer.SelectPackages(repo, feed, new Dictionary<string, string> { ["SwiftBindings.Strip"] = "1.0" }))
                    ?.Contains("SwiftBindings.Strip", StringComparison.Ordinal) == true);

            var config = MauiConsumer.NuGetConfig("/feed", requested);
            Check("only the staged packages map to the feed",
                config.Contains("""<package pattern="SwiftBindings.Stripe" />""", StringComparison.Ordinal)
                && !config.Contains("TipKit", StringComparison.Ordinal) && config.Contains("""<package pattern="*" />""", StringComparison.Ordinal));
            Check("a run on published packages only reads no feed",
                !MauiConsumer.NuGetConfig("/feed", requested.Where(p => !p.FromFeed).ToList()).Contains("/feed", StringComparison.Ordinal));

            // ── 2. Template edits ─────────────────────────────────────────────
            const string template = """
                <Project Sdk="Microsoft.NET.Sdk">
                	<PropertyGroup>
                		<TargetFrameworks>net10.0-android</TargetFrameworks>
                		<TargetFrameworks Condition="!$([MSBuild]::IsOSPlatform('linux'))">$(TargetFrameworks);net10.0-ios;net10.0-maccatalyst</TargetFrameworks>
                		<UseMaui>true</UseMaui>
                	</PropertyGroup>
                </Project>
                """;
            var packages = new[]
            {
                new MauiPackage("SwiftBindings.Nuke", "13.2.0.4", true, ios), new MauiPackage("SwiftBindings.Apple.TipKit", "27.2.2", true, both),
            };
            var project = MauiConsumer.EditProject(template, "net10.0", p => $"net10.0-{p}27.2", packages, "10.0.110");
            Check("the pairing's TFMs replace the template's Apple ones",
                project.Contains(";net10.0-ios27.2;net10.0-maccatalyst27.2<", StringComparison.Ordinal)
                && project.Contains(">net10.0-android<", StringComparison.Ordinal), project);
            var catalystItems = project[project.IndexOf("== 'maccatalyst'", StringComparison.Ordinal)..];
            Check("a package is referenced only on the platforms it ships for",
                project.Split("SwiftBindings.Apple.TipKit").Length == 3 && project.Split("SwiftBindings.Nuke").Length == 2
                && !catalystItems.Contains("SwiftBindings.Nuke", StringComparison.Ordinal), project);
            Check("an explicit MAUI version is written once",
                project.Split("<MauiVersion>10.0.110</MauiVersion>").Length == 2
                && !MauiConsumer.EditProject(template, "net10.0", p => $"net10.0-{p}", packages, null).Contains("MauiVersion", StringComparison.Ordinal));
            Check("a template for another framework is refused",
                Thrown(() => MauiConsumer.EditProject(template, "net11.0", p => p, packages, null)) is not null);
            Check("the probe is attached to the template's window",
                MauiConsumer.EditApp("return new Window(new AppShell());") == "return MauiConsumeProbe.Attach(new Window(new AppShell()));");
            Check("a template that creates its window another way is refused", Thrown(() => MauiConsumer.EditApp("MainPage = new AppShell();")) is not null);

            // ── 3. Checks ─────────────────────────────────────────────────────
            var source = MauiConsumer.ChecksSource(new (string, IReadOnlyList<MauiConsumer.AssemblyCheck>)[]
            {
                ("SwiftBindings.Nuke", new[] { new MauiConsumer.AssemblyCheck("SwiftBindings.Nuke", MauiConsumer.CheckKind.SwiftMetadata, "Nuke.AssetType") }),
                ("SwiftBindings.X", new[]
                {
                    new MauiConsumer.AssemblyCheck("X", MauiConsumer.CheckKind.ObjCClass, "X.Y"),
                    new MauiConsumer.AssemblyCheck("X.Empty", MauiConsumer.CheckKind.Assembly, null),
                }),
            });
            Check("each package gets its strongest check, and every assembly of it one",
                source.Contains("SwiftType<global::Nuke.AssetType>()", StringComparison.Ordinal)
                && source.Contains("ObjC(typeof(global::X.Y))", StringComparison.Ordinal) && source.Contains("Loaded(\"X.Empty\")", StringComparison.Ordinal), source);
            Check("an app of ObjC-only packages does not mention Swift.Runtime, which it does not have",
                !MauiConsumer.ChecksSource(new (string, IReadOnlyList<MauiConsumer.AssemblyCheck>)[]
                {
                    ("SwiftBindings.Apple.Matter", new[] { new MauiConsumer.AssemblyCheck("M", MauiConsumer.CheckKind.ObjCClass, "Matter.AttestationInfo") }),
                }).Contains("Swift.Runtime", StringComparison.Ordinal));
            using (var self = File.OpenRead(typeof(Build).Assembly.Location))
            {
                var chosen = MauiConsumer.ChooseCheck(self, "_build", "ios");
                Check("an assembly without Swift or Objective-C types is still loaded by a type",
                    chosen is { Kind: MauiConsumer.CheckKind.ManagedType, Type: not null }, chosen.ToString());
            }

            static string Assets(string nuke, string runtime) => $$$"""
                {"targets":{"net10.0-android36.0":{"Microsoft.Maui.Core/10.0.110":{}},
                "net10.0-ios26.2":{"SwiftBindings.Runtime/{{{runtime}}}":{},
                  "SwiftBindings.Nuke/13.2.0.4":{"dependencies":{"SwiftBindings.Runtime":"{{{nuke}}}"},"compile":{"lib/net10.0-ios26.0/SwiftBindings.Nuke.dll":{} } } },
                "net10.0-ios26.2/iossimulator-arm64":{"SwiftBindings.Nuke/13.2.0.4":{} } } }
                """;
            var nuke = new[] { packages[0] };
            Check("a package on the runtime it asks for passes",
                MauiConsumer.RuntimeProblems(MauiConsumer.Resolved(Assets("[11.1.3, 11.2.0)", "11.1.3"), "net10.0", "ios"), nuke).Count == 0);
            Check("a package that would bring an older runtime to its own app fails: this run did not test it there",
                MauiConsumer.RuntimeProblems(MauiConsumer.Resolved(Assets("[11.1.0, 11.2.0)", "11.1.3"), "net10.0", "ios"), nuke)
                    .Single().Contains("bring 11.1.0", StringComparison.Ordinal));

            // ── 4. Build verdict ──────────────────────────────────────────────
            const string copy = "  SwiftBindings copy: SwiftBindings.Nuke 13.2.0.4 -> net10.0-ios26.0 (built on .NET 10.0.107 + Xcode 26.3); lib=…";
            // The line Runtime 11.1.0 printed for a MAUI app that referenced SwiftBindings.Nuke 13.2.0.3.
            const string broken = "/c/swiftbindings.runtime/11.1.0/buildTransitive/SwiftBindings.Runtime.targets(330,5): error SWIFTBIND136: " +
                "Microsoft.Maui.Core 10.0.110: this build (net10.0-ios) resolved Microsoft.Maui.dll from '/c/microsoft.maui.core/', but NuGet chose none " +
                "of the package's buildTransitive/ copies […/MauiConsume.csproj]";
            Check("a clean build that announced every copy passes",
                MauiConsumer.BuildProblems(0, new[] { copy, "Build succeeded." }, nuke, "net10.0-ios26.0").Count == 0);
            var red = MauiConsumer.BuildProblems(1, new[] { broken, broken }, nuke, "net10.0-ios26.0");
            Check("the broken runtime's SWIFTBIND136 fails the build, quoted once",
                red.Count == 2 && red[1].Contains("SWIFTBIND136: Microsoft.Maui.Core", StringComparison.Ordinal), string.Join(" / ", red));
            Check("SWIFTBIND136 fails even as a warning in a build that succeeded",
                MauiConsumer.BuildProblems(0, new[] { copy, "warning SWIFTBIND136: x" }, nuke, "net10.0-ios26.0").Count == 1);
            Check("a build that announced no copy fails: the package check did not run",
                MauiConsumer.BuildProblems(0, new[] { "Build succeeded." }, nuke, "net10.0-ios26.0").Count == 1);
            Check("another pairing's copy fails",
                MauiConsumer.BuildProblems(0, new[] { copy }, nuke, "net10.0-ios27.2").Single().Contains("13.2.0.4 net10.0-ios26.0", StringComparison.Ordinal));
            Check("a failure without an error code still fails",
                MauiConsumer.BuildProblems(134, new[] { "Killed" }, Array.Empty<MauiPackage>(), "").Count == 1);

            // ── 5. Launch verdict ─────────────────────────────────────────────
            const string ok = "2026-12-10 17:00:00.000 MauiConsume[1:2] MAUI-CONSUME OK SwiftBindings.Nuke Nuke.AssetType has Swift metadata, 16 bytes";
            const string twice = "objc[1]: Class A is implemented in both /a and /b. This may cause spurious casting failures";
            TestRunResult Ran(TestRunStatus status, params string[] lines) => new(status, null, string.Join("\n", lines), Array.Empty<string>());
            Check("a launch that answered for every package passes",
                MauiConsumer.LaunchProblems(Ran(TestRunStatus.Success, ok, "TEST SUCCESS"), nuke).Count == 0);
            Check("a launch that never reached the marker fails",
                MauiConsumer.LaunchProblems(Ran(TestRunStatus.Timeout, ok), nuke).Count == 1
                && MauiConsumer.LaunchProblems(Ran(TestRunStatus.Crashed), nuke).Count == 1);
            Check("success without a package's answer fails", MauiConsumer.LaunchProblems(Ran(TestRunStatus.Success, "TEST SUCCESS"), nuke).Count == 1);
            Check("a class found in two images fails a launch that succeeded",
                MauiConsumer.LaunchProblems(Ran(TestRunStatus.Success, twice, ok, "TEST SUCCESS"), nuke).Count == 1);

            // ── 6. Cells ──────────────────────────────────────────────────────
            Check("every platform of the template is a cell by default",
                string.Join(",", SelectMauiCells(null).Select(c => c.Name)) == "ios-sim,ios-device,maccatalyst,android");
            Check("a misspelt cell is refused", Thrown(() => SelectMauiCells("ios-sim,catalyst"))?.Contains("catalyst", StringComparison.Ordinal) == true);

            if (failures.Count > 0)
                throw new Exception($"{failures.Count} MAUI consumer gate check(s) failed");
            Log.Information("All MAUI consumer gate checks passed.");
        });
}
