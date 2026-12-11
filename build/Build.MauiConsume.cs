using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Nuke.Common;
using Nuke.Common.IO;
using Serilog;
using SwiftBindings.Build.Helpers;
using SwiftBindings.Build.Models;

partial class Build
{
    // ═══════════════════════════════════════════════════════════════════════
    //  MAUI consumer gate.
    //
    //  Every other lane's consumer is a test app of this repository, which references only
    //  this repository's packages. SwiftBindings.Runtime's build targets run over every
    //  package an app references, so those lanes cannot see a failure another package
    //  triggers: Runtime 11.0.0 to 11.1.2 took Microsoft.Maui.Core for a malformed binding
    //  package and failed every MAUI app with SWIFTBIND136, with every lane here green.
    //
    //  This gate is the app that was missing: the installed maui workload's own
    //  `dotnet new maui` template, referencing every package under test at once on the
    //  platforms it ships for, built for each platform the template targets and launched
    //  where the app references bindings.
    //
    //  The app lives outside the repository, so it inherits no Directory.Build.* and no
    //  NuGet.config, and restores into a package cache of its own.
    // ═══════════════════════════════════════════════════════════════════════

    [Parameter("MauiConsume: packages the app references, \"Id=Version;Id2=Version2\" — from --consume-feed when it holds " +
               "that version, else from nuget.org (default: every package of this repository staged in --consume-feed)")]
    readonly string? MauiPackages;

    [Parameter("MauiConsume: comma-separated cells — ios-sim, ios-device, maccatalyst, android (default: all)")]
    readonly string? MauiCells;

    [Parameter("MauiConsume: Microsoft.Maui.Controls version (default: the installed maui workload's)")]
    readonly string? MauiVersion;

    sealed record MauiCell(string Name, string Platform, string Configuration, IReadOnlyList<string> Arguments, bool Launches);

    static readonly IReadOnlyList<MauiCell> AllMauiCells = new MauiCell[]
    {
        new("ios-sim", "ios", "Debug", new[] { "-r", "iossimulator-arm64" }, Launches: true),
        // Unsigned and never installed: this cell is the full-AOT compile and device link.
        new("ios-device", "ios", "Release", new[] { "-r", "ios-arm64", "-p:EnableCodeSigning=false" }, Launches: false),
        new("maccatalyst", "maccatalyst", "Debug", new[] { "-r", "maccatalyst-arm64" }, Launches: true),
        new("android", "android", "Debug", Array.Empty<string>(), Launches: false),
    };

    /// <summary>A MAUI app takes longer to reach its first page than a test app, and checks every package in one run.</summary>
    const int MauiRunBudgetSeconds = 120;
    static readonly TimeSpan MauiDotnetBound = TimeSpan.FromMinutes(60);

    /// <summary>Outside the repository, and one per checkout and pairing so two never share it.</summary>
    AbsolutePath MauiConsumeScratch => (AbsolutePath)Path.Combine(Path.GetTempPath(),
        $"swiftbindings-maui-consume-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(RootDirectory)))[..8].ToLowerInvariant()}-{ActivePairing.Name}");

    Target MauiConsume => _ => _
        .Description("Build a `dotnet new maui` app that references every staged package at once, launch it, and fail on any " +
                     "SWIFTBIND136 or failed launch ([--consume-feed dir | --maui-packages \"Id=V;…\"] " +
                     "[--maui-cells ios-sim,ios-device,maccatalyst,android] [--maui-version V] [--device-udid UDID] [--timeout N])")
        .Executes(RunMauiConsume);

    void RunMauiConsume()
    {
        AssertPairingEnvironment();
        var cells = SelectMauiCells(MauiCells);
        var androidSdk = cells.Any(c => c.Platform == "android") ? RequireAndroidSdk() : null;
        var feed = string.IsNullOrEmpty(ConsumeFeed) ? LocalPackagesDir : (AbsolutePath)Path.GetFullPath(ConsumeFeed);
        var packages = SelectMauiPackages(feed);
        using var exclusive = LockMauiScratch();

        var runId = ComposeRunId(DateTime.UtcNow, TryGitShortSha());
        var evidence = RootDirectory / "artifacts" / "maui-consume" / runId;
        evidence.CreateDirectory();
        Log.Information("=== maui-consume: {Count} package(s), cells {Cells}, pairing {Pairing}; evidence {Dir} ===",
            packages.Count, string.Join(", ", cells.Select(c => c.Name)), ActivePairing.Name, evidence);
        foreach (var p in packages)
            Log.Information("  {Id} {Version} ({Source}; {Platforms})", p.Id, p.Version,
                p.FromFeed ? "staged feed" : "nuget.org", string.Join(", ", p.Platforms));

        var app = CreateMauiApp(feed, packages, evidence);
        var results = cells.Select(cell => RunMauiCell(cell, app, packages, androidSdk, evidence)).ToList();

        File.WriteAllText(evidence / "result.json", JsonSerializer.Serialize(new
        {
            pairing = ActivePairing.Name,
            mauiVersion = app.MauiVersion,
            feed = (string)feed,
            packages = packages.Select(p => new { p.Id, p.Version, source = p.FromFeed ? "feed" : "nuget.org", p.Platforms }),
            cells = results.Select(r => new { r.Cell, r.Verdict, r.Detail, r.Seconds, r.Problems }),
            verdict = results.All(r => r.Problems.Count == 0) ? "PASS" : "FAIL",
        }, new JsonSerializerOptions { WriteIndented = true }));

        Log.Information("=== maui-consume: Microsoft.Maui.Controls {Maui}, {Count} package(s) ===", app.MauiVersion, packages.Count);
        foreach (var r in results)
            Log.Information("  {Cell,-12} {Verdict} {Detail} ({Seconds:F0}s)", r.Cell, r.Verdict, r.Detail, r.Seconds);
        var failed = results.Where(r => r.Problems.Count > 0).ToList();
        if (failed.Count > 0)
            throw new InvalidOperationException(
                $"maui-consume: {failed.Count} of {results.Count} cell(s) failed; logs in {evidence}, app kept in {app.Directory}.\n" +
                string.Join("\n", failed.SelectMany(r => r.Problems.Select(p => $"  {r.Cell}: {p}"))));
    }

    /// <summary>A second run on this scratch would replace the app and the package cache the first is building.</summary>
    FileStream LockMauiScratch()
    {
        MauiConsumeScratch.CreateDirectory();
        try
        {
            return new FileStream(MauiConsumeScratch / ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException e)
        {
            throw new InvalidOperationException(
                $"maui-consume: another run is using {MauiConsumeScratch}; wait for it.", e);
        }
    }

    static IReadOnlyList<MauiCell> SelectMauiCells(string? requested)
    {
        if (string.IsNullOrWhiteSpace(requested)) return AllMauiCells;
        var names = requested.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var unknown = names.Where(n => AllMauiCells.All(c => c.Name != n)).ToList();
        if (unknown.Count > 0 || names.Length == 0)
            throw new InvalidOperationException(
                $"--maui-cells: unknown cell(s) '{string.Join(", ", unknown)}'; use {string.Join(", ", AllMauiCells.Select(c => c.Name))}.");
        return AllMauiCells.Where(c => names.Contains(c.Name)).ToList();
    }

    /// <summary>
    /// The packages under test, less those that do not exist on this pairing. A package dropped for that
    /// reason is named, and one requested explicitly is an error rather than a silent gap.
    /// </summary>
    IReadOnlyList<MauiPackage> SelectMauiPackages(AbsolutePath feed)
    {
        var requested = ParseConsumeVersionMap(MauiPackages)
            .ToDictionary(p => p.Key, p => NormalizePackageVersion(p.Value), StringComparer.OrdinalIgnoreCase);
        var feedFiles = Directory.Exists(feed)
            ? Directory.EnumerateFiles(feed, "*.nupkg").Select(f => Path.GetFileName(f)!).ToList()
            : new List<string>();
        var repoPackages = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        var libraries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (library, _, csproj) in DiscoverPackageCsprojs())
        {
            var id = Path.GetFileNameWithoutExtension((string)csproj);
            repoPackages[id] = DeclaredPlatforms(csproj).Intersect(new[] { "ios", "maccatalyst" }).ToList();
            libraries[id] = library;
        }

        var selected = new List<MauiPackage>();
        foreach (var p in MauiConsumer.SelectPackages(repoPackages, feedFiles, requested))
        {
            if (NotApplicableReason(libraries[p.Id], ActivePairing) is not { } reason)
                selected.Add(p);
            else if (requested.Count > 0)
                throw new InvalidOperationException($"--maui-packages: {reason}");
            else
                Log.Warning("maui-consume: not referencing {Id} {Version}: {Reason}", p.Id, p.Version, reason);
        }
        if (selected.Count == 0)
            throw new InvalidOperationException($"maui-consume: no package under test exists on pairing {ActivePairing.Name}.");
        return selected;
    }

    // ── The app ─────────────────────────────────────────────────────────────

    sealed record MauiApp(AbsolutePath Directory, string AssetsJson, string MauiVersion);

    MauiApp CreateMauiApp(AbsolutePath feed, IReadOnlyList<MauiPackage> packages, AbsolutePath evidence)
    {
        var root = MauiConsumeScratch;
        var dir = root / MauiConsumer.AppName;
        var packagesDir = root / "nuget-cache";
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        root.CreateDirectory();
        // The cache keeps MAUI and .NET between runs. Our packages are dropped whole: NuGet keys an extract
        // on id and version, so a re-pack of the same version would be shadowed by the last run's bytes.
        if (Directory.Exists(packagesDir))
            foreach (var stale in Directory.EnumerateDirectories(packagesDir, "swiftbindings.*"))
                Directory.Delete(stale, recursive: true);
        RequireNoInheritedBuildFiles(root);

        // The repository's SDK pin does not reach an app outside it, and the cell must build with the
        // toolchain it reports.
        File.Copy(RootDirectory / "global.json", root / "global.json", overwrite: true);
        File.WriteAllText(root / "NuGet.config", MauiConsumer.NuGetConfig(feed, packages));

        var created = RunMauiDotnet(root, evidence / "template.log", "new", "maui", "-n", MauiConsumer.AppName, "-o", dir,
            "-f", ActivePairing.TargetFramework, "--applicationId", MauiConsumer.BundleId, "--no-restore");
        var csproj = dir / $"{MauiConsumer.AppName}.csproj";
        if (created.ExitCode != 0 || !File.Exists(csproj))
            throw new InvalidOperationException(
                $"maui-consume: `dotnet new maui` failed (exit {created.ExitCode}). The template comes with the maui workload of " +
                $"the pairing's .NET SDK; install it with `dotnet workload install maui`.\n{string.Join("\n", created.Output)}");

        File.WriteAllText(csproj, MauiConsumer.EditProject(File.ReadAllText(csproj), ActivePairing.TargetFramework,
            ActivePairing.Tfm, packages, MauiVersion));
        var appSource = dir / "App.xaml.cs";
        File.WriteAllText(appSource, MauiConsumer.EditApp(File.ReadAllText(appSource)));
        File.WriteAllText(dir / "MauiConsumeProbe.cs", MauiConsumer.ProbeSource);
        File.Copy(csproj, evidence / Path.GetFileName(csproj), overwrite: true);
        File.Copy(root / "NuGet.config", evidence / "NuGet.config", overwrite: true);

        var restored = RunMauiDotnet(dir, evidence / "restore.log", "restore", "-nologo");
        var assetsPath = dir / "obj" / "project.assets.json";
        if (restored.ExitCode != 0 || !File.Exists(assetsPath))
            throw new InvalidOperationException(
                $"maui-consume: a MAUI app cannot restore these packages together (exit {restored.ExitCode}):\n" +
                string.Join("\n", restored.Output.Where(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)).Distinct()));
        var assets = File.ReadAllText(assetsPath);
        AssertStagedPackagesCameFromTheFeed(feed, packagesDir,
            packages.Where(p => p.FromFeed).Select(p => (p.Id, p.Version)).ToList(), "maui-consume", l => Log.Information("{Line}", l));

        string? mauiVersion = null;
        foreach (var (platform, folder) in new[] { ("ios", "iOS"), ("maccatalyst", "MacCatalyst") })
        {
            var resolved = MauiConsumer.Resolved(assets, ActivePairing.TargetFramework, platform);
            mauiVersion ??= resolved.TryGetValue("Microsoft.Maui.Controls", out var maui) ? maui.Version : null;
            var checks = new List<(string, IReadOnlyList<MauiConsumer.AssemblyCheck>)>();
            foreach (var p in packages.Where(p => p.Platforms.Contains(platform)))
            {
                var assemblies = new List<MauiConsumer.AssemblyCheck>();
                foreach (var relative in resolved[p.Id].Assemblies)
                {
                    using var stream = File.OpenRead(packagesDir / p.Id.ToLowerInvariant() / p.Version.ToLowerInvariant() / relative);
                    assemblies.Add(MauiConsumer.ChooseCheck(stream, Path.GetFileNameWithoutExtension(relative), platform));
                }
                checks.Add((p.Id, assemblies));
            }
            var source = dir / "Platforms" / folder / "MauiConsumePackages.cs";
            File.WriteAllText(source, MauiConsumer.ChecksSource(checks));
            File.Copy(source, evidence / $"MauiConsumePackages.{platform}.cs", overwrite: true);
        }
        return new MauiApp(dir, assets,
            mauiVersion ?? throw new InvalidOperationException("maui-consume: the app restored no Microsoft.Maui.Controls."));
    }

    // ── Cells ───────────────────────────────────────────────────────────────

    sealed record MauiCellResult(string Cell, string Verdict, string Detail, double Seconds, IReadOnlyList<string> Problems);

    MauiCellResult RunMauiCell(MauiCell cell, MauiApp app, IReadOnlyList<MauiPackage> packages, string? androidSdk, AbsolutePath evidence)
    {
        var clock = Stopwatch.StartNew();
        var label = $"maui-consume/{cell.Name}";
        MauiCellResult Result(string verdict, string detail, IReadOnlyList<string> problems)
        {
            foreach (var problem in problems) Log.Error("  {Label}: {Problem}", label, problem);
            return new MauiCellResult(cell.Name, verdict, detail, clock.Elapsed.TotalSeconds, problems);
        }

        var isApple = cell.Platform != "android";
        var expected = packages.Where(p => p.Platforms.Contains(cell.Platform)).ToList();
        var tfm = isApple ? ActivePairing.Tfm(cell.Platform) : $"{ActivePairing.TargetFramework}-{cell.Platform}";
        var resolved = MauiConsumer.Resolved(app.AssetsJson, ActivePairing.TargetFramework, cell.Platform);
        if (!isApple && resolved.Keys.Where(id => id.StartsWith("SwiftBindings.", StringComparison.OrdinalIgnoreCase)).ToList() is { Count: > 0 } leaked)
            return Result("FAIL", "restored a binding", new[] { $"the {cell.Platform} app resolved {string.Join(", ", leaked)}." });

        Log.Information("=== {Label}: building {Tfm} {Configuration} with {Count} package(s) ===", label, tfm, cell.Configuration, expected.Count);
        var arguments = new List<string> { "build", "-f", tfm, "-c", cell.Configuration, "-nologo" };
        arguments.AddRange(cell.Arguments);
        if (androidSdk is not null && !isApple) arguments.Add($"-p:AndroidSdkDirectory={androidSdk}");
        var build = RunMauiDotnet(app.Directory, evidence / $"{cell.Name}.build.log", arguments.ToArray());
        var copyTfm = isApple ? ActivePairing.CopyTfm(cell.Platform) : "";
        var problems = MauiConsumer.BuildProblems(build.ExitCode, build.Output, expected, copyTfm)
            .Concat(MauiConsumer.RuntimeProblems(resolved, expected)).ToList();
        if (problems.Count > 0)
            return Result("FAIL", "build failed", problems);
        if (!cell.Launches)
            return Result("PASS", $"built with {expected.Count} package(s)", problems);

        var appPath = app.Directory / "bin" / cell.Configuration / tfm / cell.Arguments[1] / $"{MauiConsumer.AppName}.app";
        if (!Directory.Exists(appPath))
            return Result("FAIL", "no app bundle", new[] { $"the build succeeded and produced no {appPath}." });

        Log.Information("=== {Label}: launching ===", label);
        var budget = Math.Max(Timeout, MauiRunBudgetSeconds);
        TestRunResult launch;
        try
        {
            launch = cell.Platform == "ios"
                ? ValidateSimAt(appPath, MauiConsumer.AppName, MauiConsumer.BundleId, budget, DeviceUdid)
                : MacCatalystLaunchRunner.RunLaunchServicesAsync(appPath, appPath / "Contents" / "MacOS" / MauiConsumer.AppName,
                        index: 0, Guid.NewGuid().ToString("N"), TimeSpan.FromSeconds(budget), TimeSpan.FromSeconds(LaunchBudgetSeconds),
                        evidence, requireTipKitCorrelation: false, l => Log.Information("{Line}", l))
                    .GetAwaiter().GetResult().Result;
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException or IOException)
        {
            return Result("FAIL", "not launched", new[] { $"the app could not be installed or launched: {e.Message}" });
        }
        File.WriteAllText(evidence / $"{cell.Name}.console.log", launch.Output);
        problems.AddRange(MauiConsumer.LaunchProblems(launch, expected));
        return problems.Count > 0
            ? Result("FAIL", "launch failed", problems)
            : Result("PASS", $"built, launched, {expected.Count} package(s) answered", problems);
    }

    // ── Host ────────────────────────────────────────────────────────────────

    static string RequireAndroidSdk()
    {
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("ANDROID_HOME"),
            Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Android", "sdk"),
        };
        return candidates.FirstOrDefault(c => !string.IsNullOrEmpty(c) && Directory.Exists(Path.Combine(c, "platforms")))
            ?? throw new InvalidOperationException(
                "maui-consume: the android cell needs an Android SDK, and there is none in ANDROID_HOME, ANDROID_SDK_ROOT or " +
                "~/Library/Android/sdk. Install one from any MAUI project with `dotnet build -t:InstallAndroidDependencies " +
                "-f net10.0-android -p:AndroidSdkDirectory=<dir> -p:AcceptAndroidSDKLicenses=true` and set ANDROID_HOME, " +
                "or leave android out of --maui-cells.");
    }

    /// <summary>An app under any of these files would build with settings no consumer has.</summary>
    static void RequireNoInheritedBuildFiles(AbsolutePath scratch)
    {
        for (var dir = new DirectoryInfo(scratch); dir is not null; dir = dir.Parent)
            foreach (var name in new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", "Directory.Build.rsp" })
                if (File.Exists(Path.Combine(dir.FullName, name)))
                    throw new InvalidOperationException(
                        $"maui-consume: the app would inherit {Path.Combine(dir.FullName, name)}; point TMPDIR outside that tree.");
    }

    /// <summary>
    /// Run dotnet in the app's directory as its user would, with a private package cache and without the
    /// pairing variable, which MSBuild would read as a property no consumer sets.
    /// </summary>
    (int ExitCode, IReadOnlyList<string> Output) RunMauiDotnet(AbsolutePath workingDirectory, AbsolutePath logPath, params string[] arguments)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments) psi.ArgumentList.Add(argument);
        psi.Environment.Remove(ToolchainPairing.EnvironmentVariable);
        psi.Environment["NUGET_PACKAGES"] = MauiConsumeScratch / "nuget-cache";
        psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        // No idle build node outlives the run holding files of the scratch tree.
        psi.Environment["MSBUILDDISABLENODEREUSE"] = "1";

        Log.Information("> dotnet {Arguments}  (in {Dir}; log {Log})", string.Join(' ', arguments), workingDirectory, logPath);
        var lines = new List<string>();
        using var log = new StreamWriter(logPath) { AutoFlush = true };
        log.WriteLine($"> dotnet {string.Join(' ', arguments)}");
        void Collect(string? line)
        {
            if (line is null) return;
            lock (lines) { lines.Add(line); log.WriteLine(line); }
        }
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start dotnet");
        process.OutputDataReceived += (_, e) => Collect(e.Data);
        process.ErrorDataReceived += (_, e) => Collect(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        if (!process.WaitForExit((int)MauiDotnetBound.TotalMilliseconds))
        {
            try { process.Kill(entireProcessTree: true); } catch { /* best effort */ }
            throw new InvalidOperationException(
                $"maui-consume: dotnet {string.Join(' ', arguments)} did not finish within {MauiDotnetBound.TotalMinutes:0} minutes; log {logPath}.");
        }
        // Drains both pipes: the overload with a bound returns before the last lines are delivered.
        process.WaitForExit();
        return (process.ExitCode, lines);
    }
}
