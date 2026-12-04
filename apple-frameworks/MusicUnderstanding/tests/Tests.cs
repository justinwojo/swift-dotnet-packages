// Copyright (c) 2026 Justin Wojciechowski.
// Licensed under the MIT License.

using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using AVFoundation;
using CoreMedia;
using Foundation;
using MusicUnderstanding;
using Swift;
using Swift.Runtime;

namespace SwiftBindings.MusicUnderstanding.Tests;

internal static class Tests
{
    // Every MusicUnderstanding analysis on the iOS 27.2 simulator finishes in a few seconds for the
    // 24s fixture. The per-await budget is a hang backstop, not a pace setter.
    static readonly TimeSpan AnalysisBudget = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Every bounded await in the suite shares this one deadline, so the whole run is bounded by
    /// <see cref="SuiteBudget"/> however many awaits hang. The harness's run budget for this app
    /// (<c>LibraryRunBudgetSeconds["MusicUnderstanding"]</c> in build/Build.RunBudgets.cs) is
    /// sized from it: change one, change the other.
    /// </summary>
    internal static readonly TimeSpan SuiteBudget = TimeSpan.FromSeconds(180);
    static DateTime s_suiteDeadline = DateTime.MaxValue;

    static TimeSpan Bound(TimeSpan budget, string what)
    {
        var left = s_suiteDeadline - DateTime.UtcNow;
        if (left <= TimeSpan.Zero)
            throw new TimeoutException($"{what}: the suite's {SuiteBudget.TotalSeconds:0}s budget is spent");
        return left < budget ? left : budget;
    }

    /// <summary>
    /// Awaits <paramref name="task"/> but gives up after <paramref name="budget"/> (or when the
    /// suite budget runs out, whichever is first). The runner is started from the UIKit main thread
    /// and must never block on a Swift async completion, so every await here is bounded and a hang
    /// surfaces as a FAIL.
    /// </summary>
    internal static async Task<T> WithTimeout<T>(Task<T> task, TimeSpan budget, string what)
    {
        var bound = Bound(budget, what);
        var timeout = Task.Delay(bound);
        var winner = await Task.WhenAny(task, timeout).ConfigureAwait(true);
        if (!ReferenceEquals(winner, task))
            throw new TimeoutException($"{what} did not complete within {bound.TotalSeconds:0.#}s");
        return await task.ConfigureAwait(true);
    }

    internal static async Task WithTimeout(Task task, TimeSpan budget, string what)
    {
        var bound = Bound(budget, what);
        var timeout = Task.Delay(bound);
        var winner = await Task.WhenAny(task, timeout).ConfigureAwait(true);
        if (!ReferenceEquals(winner, task))
            throw new TimeoutException($"{what} did not complete within {bound.TotalSeconds:0.#}s");
        await task.ConfigureAwait(true);
    }

    public static async Task<int> RunAsync()
    {
        // Get off ViewDidLoad's synchronous prologue so the run loop is pumping before the first
        // Swift async continuation is posted back to the main queue.
        await Task.Yield();
        s_suiteDeadline = DateTime.UtcNow + SuiteBudget;

        int passed = 0, failed = 0, skipped = 0;

        void Pass(string name)
        {
            passed++;
            Log($"PASS: {name}");
        }

        void Fail(string name, string error)
        {
            failed++;
            Log($"FAIL: {name} — {error}");
        }

        void Skip(string name, string reason)
        {
            skipped++;
            Log($"SKIP: {name} — {reason}");
        }

        void Check(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }

        void MetadataTest<T>(string name) where T : ISwiftObject
        {
            try
            {
                var md = SwiftObjectHelper<T>.GetTypeMetadata();
                if (md.Handle == IntPtr.Zero)
                    throw new InvalidOperationException("null handle");
                Pass($"{name} metadata");
            }
            catch (Exception ex) { Fail($"{name} metadata", ex.Message); }
        }

        // ------------------------------------------------------------------
        // Value surface: no session, no audio.
        // ------------------------------------------------------------------

        MetadataTest<AnalysisType>("AnalysisType");
        MetadataTest<MusicUnderstandingSession>("MusicUnderstandingSession");
        MetadataTest<MusicUnderstandingSession.SessionResult>("MusicUnderstandingSession.SessionResult");
        MetadataTest<MusicUnderstandingSession.RangedValue<KeyResult.KeySignature>>("MusicUnderstandingSession.RangedValue<KeySignature>");
        MetadataTest<InstrumentActivityResult>("InstrumentActivityResult");
        MetadataTest<InstrumentActivityResult.Instrument>("InstrumentActivityResult.Instrument");
        MetadataTest<KeyResult>("KeyResult");
        MetadataTest<KeyResult.KeySignature>("KeyResult.KeySignature");
        MetadataTest<KeyResult.Mode>("KeyResult.Mode");
        MetadataTest<LoudnessResult>("LoudnessResult");
        MetadataTest<PaceResult>("PaceResult");
        MetadataTest<RhythmResult>("RhythmResult");
        MetadataTest<StructureResult>("StructureResult");

        // AnalysisType is a RawRepresentable struct with static members; the raw values are the
        // ones Swift reports (verified with a Swift probe on the same simulator runtime).
        try
        {
            var expected = new (AnalysisType Value, string Raw)[]
            {
                (AnalysisType.InstrumentActivity, "instrumentActivity"),
                (AnalysisType.Key, "key"),
                (AnalysisType.Loudness, "loudness"),
                (AnalysisType.Pace, "pace"),
                (AnalysisType.Rhythm, "rhythm"),
                (AnalysisType.Structure, "structure"),
            };
            foreach (var (value, raw) in expected)
                Check(value.RawValue == raw, $"expected rawValue '{raw}', got '{value.RawValue}'");
            Pass("AnalysisType raw values");
        }
        catch (Exception ex) { Fail("AnalysisType raw values", ex.Message); }

        try
        {
            Check(AnalysisType.Key == AnalysisType.Key, "Key != Key");
            Check(AnalysisType.Key != AnalysisType.Rhythm, "Key == Rhythm");
            Check(AnalysisType.Key.GetHashCode() == AnalysisType.Key.GetHashCode(), "unstable hash");
            var set = new HashSet<AnalysisType> { AnalysisType.Key, AnalysisType.Key, AnalysisType.Rhythm };
            Check(set.Count == 2, $"HashSet dedup expected 2, got {set.Count}");
            Pass("AnalysisType equality and hashing");
        }
        catch (Exception ex) { Fail("AnalysisType equality and hashing", ex.Message); }

        try
        {
            var json = Encoding.UTF8.GetString(AnalysisType.Pace.EncodeToJson());
            using var doc = JsonDocument.Parse(json);
            Check(doc.RootElement.GetProperty("rawValue").GetString() == "pace", $"unexpected JSON {json}");
            using var back = AnalysisType.DecodeFromJson(Encoding.UTF8.GetBytes(json));
            Check(back == AnalysisType.Pace, $"round trip produced '{back.RawValue}'");
            Pass("AnalysisType JSON round trip");
        }
        catch (Exception ex) { Fail("AnalysisType JSON round trip", ex.Message); }

        try
        {
            Check(InstrumentActivityResult.Instrument.Vocal.RawValue == "vocal", "vocal");
            Check(InstrumentActivityResult.Instrument.Drum.RawValue == "drum", "drum");
            Check(InstrumentActivityResult.Instrument.Bass.RawValue == "bass", "bass");
            Check(InstrumentActivityResult.Instrument.Other.RawValue == "other", "other");
            Check(InstrumentActivityResult.Instrument.Bass != InstrumentActivityResult.Instrument.Drum, "Bass == Drum");
            Pass("InstrumentActivityResult.Instrument raw values");
        }
        catch (Exception ex) { Fail("InstrumentActivityResult.Instrument raw values", ex.Message); }

        try
        {
            Check(KeyResult.Tonic.C.ToRawValue() == "c", $"C -> '{KeyResult.Tonic.C.ToRawValue()}'");
            Check(KeyResult.Tonic.FSharp.ToRawValue() == "fSharp", $"FSharp -> '{KeyResult.Tonic.FSharp.ToRawValue()}'");
            Check(KeyResultTonicExtensions.FromRawValue("bFlat") == KeyResult.Tonic.BFlat, "bFlat did not parse");
            Check(KeyResultTonicExtensions.FromRawValue("h") is null, "unknown tonic parsed");
            foreach (var tonic in Enum.GetValues<KeyResult.Tonic>())
                Check(KeyResultTonicExtensions.FromRawValue(tonic.ToRawValue()) == tonic, $"{tonic} does not round trip");
            Pass("KeyResult.Tonic raw values");
        }
        catch (Exception ex) { Fail("KeyResult.Tonic raw values", ex.Message); }

        try
        {
            Check(KeyResult.Mode.Major.RawValue == "major", $"Major -> '{KeyResult.Mode.Major.RawValue}'");
            Check(KeyResult.Mode.Minor.RawValue == "minor", $"Minor -> '{KeyResult.Mode.Minor.RawValue}'");
            Check(KeyResult.Mode.Major.Tag == KeyResult.Mode.CaseTag.Major, "Major tag");
            Check(KeyResult.Mode.FromRawValue("minor") == KeyResult.Mode.Minor, "minor did not parse");
            Check(KeyResult.Mode.FromRawValue("dorian") is null, "unknown mode parsed");
            Pass("KeyResult.Mode raw values");
        }
        catch (Exception ex) { Fail("KeyResult.Mode raw values", ex.Message); }

        // KeySignature has no public initializer; its Codable conformance is the construction path.
        try
        {
            using var sig = KeyResult.KeySignature.DecodeFromJson(Encoding.UTF8.GetBytes("{\"mode\":\"minor\",\"tonic\":\"fSharp\"}"));
            Check(sig.Tonic == KeyResult.Tonic.FSharp, $"tonic {sig.Tonic}");
            Check(sig.Mode == KeyResult.Mode.Minor, $"mode {sig.Mode.RawValue}");
            using var same = KeyResult.KeySignature.DecodeFromJson(sig.EncodeToJson());
            Check(same == sig, "KeySignature JSON round trip is not equal");
            Pass("KeyResult.KeySignature from JSON");
        }
        catch (Exception ex) { Fail("KeyResult.KeySignature from JSON", ex.Message); }

        try
        {
            // The generator keys each case's value to its Swift case name, not its position, so
            // check the five cases exist and are distinct and non-zero rather than 0..4. The
            // thrown-error tests below check the values the runtime actually maps.
            string[] expected = ["SessionInProgress", "EmptyAnalysisSet", "InvalidAsset", "HasProtectedContent", "InternalError"];
            var names = Enum.GetNames<MusicUnderstandingError>();
            Check(names.Order().SequenceEqual(expected.Order()), $"cases {string.Join(",", names)}");
            var values = names.Select(n => (int)Enum.Parse<MusicUnderstandingError>(n)).ToArray();
            Check(values.Distinct().Count() == values.Length, "two cases share a value");
            Check(!values.Contains(0), "a case has value 0 (positional, not name-keyed)");
            Pass("MusicUnderstandingError cases");
        }
        catch (Exception ex) { Fail("MusicUnderstandingError cases", ex.Message); }

        // ------------------------------------------------------------------
        // End to end over a synthesized, copyright-free fixture written with AVAudioFile.
        // ------------------------------------------------------------------

        string wavPath = Path.Combine(Path.GetTempPath(), "musicunderstanding-fixture.wav");
        try
        {
            AudioFixture.Write(wavPath);
            Check(new FileInfo(wavPath).Length > 2_000_000, "fixture is too small");
            Pass($"Fixture written with AVAudioFile ({AudioFixture.Seconds:0}s, {AudioFixture.Bpm} BPM click, I-IV-V-I in C major)");
        }
        catch (Exception ex)
        {
            Fail("Fixture written with AVAudioFile", Describe(ex));
            return Summarize(passed, failed, skipped);
        }

        using var asset = new AVUrlAsset(NSUrl.FromFilename(wavPath), (AVUrlAssetOptions?)null);

        // init(asset: any AVAsset & Sendable) takes the AVAsset itself.
        async Task<MusicUnderstandingSession> NewSessionAsync() =>
            await WithTimeout(MusicUnderstandingSession.CreateAsync(asset), AnalysisBudget, "CreateAsync(AVUrlAsset)");

        static IReadOnlySet<AnalysisType> Types(params AnalysisType[] types) => new HashSet<AnalysisType>(types);
        static double Seconds(CMTime time) => time.Seconds;
        static bool Increasing(IReadOnlyList<double> values)
        {
            for (int i = 1; i < values.Count; i++)
                if (!(values[i] > values[i - 1]))
                    return false;
            return true;
        }

        MusicUnderstandingSession? rhythmSession = null;
        try
        {
            rhythmSession = await NewSessionAsync();
            Pass("MusicUnderstandingSession.CreateAsync(AVUrlAsset)");
        }
        catch (Exception ex) { Fail("MusicUnderstandingSession.CreateAsync(AVUrlAsset)", Describe(ex)); }

        if (rhythmSession is null)
        {
            Skip("End-to-end analysis", "no session could be created");
            return Summarize(passed, failed, skipped);
        }

        // A non-audio asset is a typed Swift error.
        try
        {
            using var composition = new AVMutableComposition();
            using var bad = await WithTimeout(MusicUnderstandingSession.CreateAsync(composition), AnalysisBudget, "CreateAsync(empty composition)");
            using var r = await WithTimeout(bad.AnalyzeAsync(Types(AnalysisType.Rhythm)), AnalysisBudget, "analyze(empty composition)");
            Fail("Empty composition throws InvalidAsset", "did not throw");
        }
        catch (SwiftException<MusicUnderstandingError> ex) when (ex.Error == MusicUnderstandingError.InvalidAsset)
        {
            Pass("Empty composition throws SwiftException<MusicUnderstandingError>.InvalidAsset");
        }
        catch (Exception ex) { Fail("Empty composition throws InvalidAsset", Describe(ex)); }

        // Rhythm only: tempo, beats and bars, all typed.
        try
        {
            using var result = await WithTimeout(rhythmSession.AnalyzeAsync(Types(AnalysisType.Rhythm)), AnalysisBudget, "analyze(rhythm)");
            using var rhythm = result.Rhythm;
            Check(rhythm is not null, "Rhythm is null");
            var bpm = rhythm!.BeatsPerMinute;
            Check(bpm is not null, "BeatsPerMinute is null");
            Check(Math.Abs(bpm!.Value - AudioFixture.Bpm) <= 2f, $"BeatsPerMinute {bpm} is not ~{AudioFixture.Bpm}");
            Check(result.Key is null && result.Loudness is null && result.Pace is null
                  && result.Structure is null && result.InstrumentActivity is null,
                  "an analysis that was not requested returned a result");

            var beats = rhythm.Beats.Select(Seconds).ToList();
            var bars = rhythm.Bars.Select(Seconds).ToList();
            // 24s at 120 BPM in 4/4: ~48 beats 0.5s apart, ~12 bars 2s apart.
            Check(beats.Count is >= 40 and <= 56, $"{beats.Count} beats");
            Check(bars.Count is >= 10 and <= 15, $"{bars.Count} bars");
            Check(Increasing(beats), "beats are not increasing");
            Check(Increasing(bars), "bars are not increasing");
            Check(beats[0] >= 0 && beats[^1] <= AudioFixture.Seconds + 0.5, $"beats span {beats[0]:0.##}..{beats[^1]:0.##}s");
            var beatGap = (beats[^1] - beats[0]) / (beats.Count - 1);
            var barGap = (bars[^1] - bars[0]) / (bars.Count - 1);
            Check(Math.Abs(beatGap - 60.0 / AudioFixture.Bpm) < 0.03, $"mean beat spacing {beatGap:0.###}s");
            Check(Math.Abs(barGap - 4 * 60.0 / AudioFixture.Bpm) < 0.12, $"mean bar spacing {barGap:0.###}s");
            Pass($"AnalyzeAsync(rhythm): {bpm:0.##} BPM, {beats.Count} beats ({beatGap:0.###}s apart), {bars.Count} bars ({barGap:0.###}s apart)");
        }
        catch (Exception ex) { Fail("AnalyzeAsync(rhythm)", Describe(ex)); }

        // Sessions are single-use: a second analyze on the same session throws sessionInProgress.
        try
        {
            using var again = await WithTimeout(rhythmSession.AnalyzeAsync(Types(AnalysisType.Key)), AnalysisBudget, "second analyze");
            Fail("Second AnalyzeAsync throws SessionInProgress", "did not throw");
        }
        catch (SwiftException<MusicUnderstandingError> ex) when (ex.Error == MusicUnderstandingError.SessionInProgress)
        {
            Pass("Second AnalyzeAsync throws SwiftException<MusicUnderstandingError>.SessionInProgress");
        }
        catch (Exception ex) { Fail("Second AnalyzeAsync throws SessionInProgress", Describe(ex)); }
        rhythmSession.Dispose();

        // Key only: typed ranges and signatures.
        try
        {
            using var session = await NewSessionAsync();
            using var result = await WithTimeout(session.AnalyzeAsync(new SwiftSet<AnalysisType>(new[] { AnalysisType.Key })), AnalysisBudget, "analyze(key)");
            using var key = result.Key;
            Check(key is not null, "Key is null");
            using var ranges = key!.Ranges;
            Check(ranges.Count >= 1, "no key ranges");
            var described = new List<string>();
            double previousEnd = -1;
            for (int i = 0; i < ranges.Count; i++)
            {
                using var ranged = ranges[i];
                using var sig = ranged.Value;
                var range = ranged.Range;
                Check(range.Start.Seconds >= previousEnd - 0.01, $"key range {i} starts before the previous one ends");
                Check(range.Duration.Seconds > 0, $"key range {i} is empty");
                previousEnd = range.Start.Seconds + range.Duration.Seconds;
                described.Add($"{sig.Tonic} {sig.Mode.RawValue} {range.Start.Seconds:0.#}-{previousEnd:0.#}s");
            }
            using (var first = ranges[0])
            using (var sig = first.Value)
            {
                Check(sig.Tonic == KeyResult.Tonic.C, $"tonic {sig.Tonic}, expected C");
                Check(sig.Mode == KeyResult.Mode.Major, $"mode {sig.Mode.RawValue}, expected major");
            }
            Pass($"AnalyzeAsync(key): {string.Join("; ", described)}");

            using var a = ranges[0];
            using var b = ranges[0];
            Check(a == b && a.Equals(b) && a.GetHashCode() == b.GetHashCode(), "a key range is not equal to itself");
            Pass("RangedValue<KeySignature> equality");
        }
        catch (Exception ex) { Fail("AnalyzeAsync(key)", Describe(ex)); }

        // All six analyses at once, every field read through the typed surface.
        try
        {
            using var session = await NewSessionAsync();
            using var result = await WithTimeout(session.AnalyzeAsync(Types(
                AnalysisType.InstrumentActivity, AnalysisType.Key, AnalysisType.Loudness,
                AnalysisType.Pace, AnalysisType.Rhythm, AnalysisType.Structure)), AnalysisBudget, "analyze(all)");

            using var rhythm = result.Rhythm;
            using var key = result.Key;
            using var loudness = result.Loudness;
            using var pace = result.Pace;
            using var structure = result.Structure;
            using var instruments = result.InstrumentActivity;
            Check(rhythm is not null && key is not null && loudness is not null && pace is not null
                  && structure is not null && instruments is not null, "a requested analysis returned null");

            Check(Math.Abs((rhythm!.BeatsPerMinute ?? 0f) - AudioFixture.Bpm) <= 2f, $"BPM {rhythm.BeatsPerMinute}");
            Pass($"all six: rhythm {rhythm.BeatsPerMinute:0.##} BPM, {rhythm.Beats.Count} beats, {rhythm.Bars.Count} bars");

            using (var integrated = loudness!.Integrated)
            using (var peak = loudness.Peak)
            using (var momentary = loudness.Momentary)
            using (var shortTerm = loudness.ShortTerm)
            {
                // The fixture peaks near -4.6 dBFS with an integrated loudness near -18.5 LUFS.
                Check(integrated.Value is > -30f and < -10f, $"integrated loudness {integrated.Value}");
                Check(peak.Value > integrated.Value && peak.Value <= 0.5f, $"peak {peak.Value} vs integrated {integrated.Value}");
                Check(momentary.Count > 100, $"{momentary.Count} momentary values");
                Check(shortTerm.Count > 10, $"{shortTerm.Count} short-term values");
                var momentaryTimes = new List<double>();
                for (int i = 0; i < momentary.Count; i++) { using var v = momentary[i]; momentaryTimes.Add(v.Time.Seconds); }
                Check(Increasing(momentaryTimes), "momentary loudness times are not increasing");
                Pass($"all six: loudness integrated {integrated.Value:0.#} LUFS, peak {peak.Value:0.#}, {momentary.Count} momentary, {shortTerm.Count} short-term");
            }

            using (var paceRanges = pace!.Ranges)
            {
                Check(paceRanges.Count >= 1, "no pace ranges");
                using var first = paceRanges[0];
                Check(first.Value > 0, $"pace value {first.Value} is not positive");
                Check(first.Range.Duration.Seconds > 0, "empty pace range");
                Pass($"all six: pace {paceRanges.Count} range(s), first {first.Value:0.###} over {first.Range.Duration.Seconds:0.#}s");
            }

            var sections = structure!.Sections;
            var phrases = structure.Phrases;
            var segments = structure.Segments;
            Check(sections.Count >= 1, "no sections");
            Check(phrases.Count >= 1, "no phrases");
            Check(Increasing(sections.Select(r => r.Start.Seconds).ToList()), "sections are not in order");
            Check(Increasing(phrases.Select(r => r.Start.Seconds).ToList()), "phrases are not in order");
            Check(sections.All(r => r.Duration.Seconds > 0) && phrases.All(r => r.Duration.Seconds > 0), "an empty structure range");
            Pass($"all six: structure {sections.Count} section(s), {phrases.Count} phrase(s), {segments.Count} segment(s)");

            using (var activity = instruments!.Activity)
            {
                var activityRanges = instruments.Ranges;
                var names = activity.Keys.Select(k => k.RawValue).OrderBy(n => n, StringComparer.Ordinal).ToList();
                Check(activity.ContainsKey(InstrumentActivityResult.Instrument.Bass), $"no bass activity (keys: {string.Join(",", names)})");
                Check(activity.ContainsKey(InstrumentActivityResult.Instrument.Drum), $"no drum activity (keys: {string.Join(",", names)})");
                using var bassCurve = activity[InstrumentActivityResult.Instrument.Bass];
                Check(bassCurve.Count > 0, "empty bass activity curve");
                var bassTimes = new List<double>();
                for (int i = 0; i < bassCurve.Count; i++) { using var v = bassCurve[i]; bassTimes.Add(v.Time.Seconds); }
                Check(Increasing(bassTimes), "bass activity times are not increasing");
                Pass($"all six: instrument activity for {string.Join(",", names)}; {bassCurve.Count} bass values; ranges for {string.Join(",", activityRanges.Keys.Select(k => k.RawValue).OrderBy(n => n, StringComparer.Ordinal))}");
            }

            // The whole result still crosses through Codable, and decodes back into a typed result.
            using var copy = MusicUnderstandingSession.SessionResult.DecodeFromJson(result.EncodeToJson());
            using var copyRhythm = copy.Rhythm;
            Check(copyRhythm?.BeatsPerMinute == rhythm.BeatsPerMinute, "SessionResult JSON round trip lost the tempo");
            Pass("all six: SessionResult JSON round trip");
        }
        catch (Exception ex) { Fail("AnalyzeAsync(all six)", Describe(ex)); }

        // loudnessResults streams LoudnessResult values while an analysis runs.
        try
        {
            using var session = await NewSessionAsync();
            var streamed = new List<float>();
            using var stop = new CancellationTokenSource();
            var reader = Task.Run(async () =>
            {
                try
                {
                    await foreach (var value in session.LoudnessResults.WithCancellation(stop.Token))
                    {
                        using (value)
                        using (var integrated = value.Integrated)
                            lock (streamed) streamed.Add(integrated.Value);
                    }
                }
                catch (OperationCanceledException) { }
            });
            using (var result = await WithTimeout(session.AnalyzeAsync(Types(AnalysisType.Loudness)), AnalysisBudget, "analyze(loudness) while streaming"))
            {
                Check(result.Loudness is not null, "Loudness is null");
            }
            var finished = await Task.WhenAny(reader, Task.Delay(TimeSpan.FromSeconds(5)));
            if (finished != reader) stop.Cancel();
            await WithTimeout(reader, TimeSpan.FromSeconds(10), "LoudnessResults reader");
            int count; lock (streamed) count = streamed.Count;
            Check(count >= 1, "LoudnessResults yielded nothing during the analysis");
            Pass($"LoudnessResults: {count} value(s) streamed ({(finished == reader ? "sequence finished" : "cancelled after the analysis")})");
        }
        catch (Exception ex) { Fail("LoudnessResults", Describe(ex)); }

        // analyze() with the framework's default set.
        try
        {
            using var session = await NewSessionAsync();
            using var result = await WithTimeout(session.AnalyzeAsync(), AnalysisBudget, "analyze()");
            int present = (result.Rhythm is not null ? 1 : 0) + (result.Key is not null ? 1 : 0)
                + (result.Loudness is not null ? 1 : 0) + (result.Pace is not null ? 1 : 0)
                + (result.Structure is not null ? 1 : 0) + (result.InstrumentActivity is not null ? 1 : 0);
            Check(present >= 1, "the default analysis returned no results");
            Pass($"AnalyzeAsync() (default set): {present} result(s)");
        }
        catch (Exception ex) { Fail("AnalyzeAsync()", Describe(ex)); }

        // An empty analysis set is a typed Swift error.
        try
        {
            using var session = await NewSessionAsync();
            using var r = await WithTimeout(session.AnalyzeAsync(Types()), AnalysisBudget, "analyze([])");
            Fail("AnalyzeAsync(empty) throws EmptyAnalysisSet", "did not throw");
        }
        catch (SwiftException<MusicUnderstandingError> ex) when (ex.Error == MusicUnderstandingError.EmptyAnalysisSet)
        {
            Pass("AnalyzeAsync(empty) throws SwiftException<MusicUnderstandingError>.EmptyAnalysisSet");
        }
        catch (Exception ex) { Fail("AnalyzeAsync(empty) throws EmptyAnalysisSet", Describe(ex)); }

        // cancel() on an idle session completes.
        try
        {
            using var session = await NewSessionAsync();
            await WithTimeout(session.CancelAsync(), AnalysisBudget, "cancel()");
            Pass("CancelAsync() on an idle session");
        }
        catch (Exception ex) { Fail("CancelAsync()", Describe(ex)); }

        // A .NET CancellationToken that is already cancelled never reaches Swift: the call
        // returns a Canceled task carrying the caller's token.
        try
        {
            using var session = await NewSessionAsync();
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            var task = session.AnalyzeAsync(Types(AnalysisType.Structure), canceled.Token);
            Check(task.IsCanceled, $"AnalyzeAsync with a cancelled token returned a task in state {task.Status}");
            try
            {
                using var r = await WithTimeout(task, AnalysisBudget, "pre-cancelled analyze");
                Fail("AnalyzeAsync with a cancelled token", "produced a result");
            }
            catch (OperationCanceledException oce)
            {
                Check(oce.CancellationToken == canceled.Token, "the Canceled task does not carry the caller's token");
                Pass("AnalyzeAsync with a cancelled token is Canceled without calling Swift");
            }
        }
        catch (Exception ex) { Fail("AnalyzeAsync with a cancelled token", Describe(ex)); }

        // Cancelling the token while the analysis runs only asks the Swift task to cancel; the
        // Task settles with what analyze(for:) actually did. MusicUnderstanding does not answer
        // with CancellationError on the iOS 27.2 simulator: depending on when the request lands,
        // the analysis runs to completion, returns early with only part of what was requested,
        // or throws its own internal invalidAnalyzerState(.finished) error. So the Task may
        // complete (with no analysis that was not requested), fault with the Swift error
        // (SwiftException), or be Canceled with the caller's token if Swift throws
        // CancellationError. A hang or a managed failure in the binding is not Swift's outcome
        // and fails.
        try
        {
            using var session = await NewSessionAsync();
            using var cts = new CancellationTokenSource();
            var task = session.AnalyzeAsync(Types(AnalysisType.Structure, AnalysisType.InstrumentActivity), cts.Token);
            cts.Cancel();
            try
            {
                using var r = await WithTimeout(task, AnalysisBudget, "cancelled analyze");
                using var structure = r.Structure;
                using var instruments = r.InstrumentActivity;
                Check(r.Key is null && r.Loudness is null && r.Pace is null && r.Rhythm is null,
                    "an analysis that finished after the cancel request returned a result that was not requested");
                var completeness = structure is not null && instruments is not null
                    ? "ran to completion"
                    : $"returned early: structure {(structure is null ? "absent" : "present")}, instrument activity {(instruments is null ? "absent" : "present")}";
                Pass($"AnalyzeAsync cancelled in flight settles with Swift's outcome (analysis {completeness})");
            }
            catch (OperationCanceledException oce)
            {
                Check(oce.CancellationToken == cts.Token, "the Canceled task does not carry the caller's token");
                Pass("AnalyzeAsync cancelled in flight settles with Swift's outcome (CancellationError)");
            }
            catch (SwiftException ex)
            {
                Pass($"AnalyzeAsync cancelled in flight settles with Swift's outcome (Swift error: {ex.Message})");
            }
        }
        catch (Exception ex) { Fail("AnalyzeAsync cancelled in flight", Describe(ex)); }

        GC.KeepAlive(asset);
        try { File.Delete(wavPath); } catch { }
        return Summarize(passed, failed, skipped);
    }

    static string Describe(Exception ex)
    {
        var sb = new StringBuilder();
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (sb.Length > 0) sb.Append(" ---> ");
            sb.Append(e.GetType().FullName).Append(": ").Append(e.Message);
        }
        var root = ex;
        while (root.InnerException is not null) root = root.InnerException;
        sb.Append(" @ ").Append(string.Join(" | ", (root.StackTrace ?? "").Split('\n').Take(6).Select(l => l.Trim())));
        return sb.ToString();
    }

    static int Summarize(int passed, int failed, int skipped)
    {
        Log($"Results: {passed} passed, {failed} failed, {skipped} skipped");
        if (failed == 0)
            Log("TEST SUCCESS", prefixed: false);
        else
            Log($"TEST FAILED: {failed} failures", prefixed: false);
        return failed;
    }

    internal static void Log(string msg, bool prefixed = true) =>
        Console.WriteLine(prefixed ? $"[MUSICUNDERSTANDING-TEST] {msg}" : msg);
}

/// <summary>
/// Writes the test clip with AVAudioFile: 24 seconds of a 120 BPM click (a synthetic kick on every
/// beat, accented on the downbeat) over a sine-tone I-IV-V-I progression in C major with a bass
/// line. No recorded or copyrighted audio.
/// </summary>
internal static class AudioFixture
{
    internal const double SampleRate = 44100;
    internal const double Seconds = 24;
    internal const float Bpm = 120;

    internal static void Write(string path)
    {
        File.Delete(path);
        uint frames = (uint)(Seconds * SampleRate);
        using var format = new AVAudioFormat(AVAudioCommonFormat.PCMFloat32, SampleRate, 1, false);
        using var buffer = new AVAudioPcmBuffer(format, frames) { FrameLength = frames };
        Render(buffer.FloatChannelData, (int)frames);

        // The file stores 16-bit PCM WAVE; AVAudioFile converts from the float processing format.
        var settings = new AudioSettings
        {
            Format = AudioToolbox.AudioFormatType.LinearPCM,
            SampleRate = SampleRate,
            NumberChannels = 1,
            LinearPcmBitDepth = 16,
            LinearPcmFloat = false,
            LinearPcmBigEndian = false,
            LinearPcmNonInterleaved = false,
        };
        using var file = new AVAudioFile(NSUrl.FromFilename(path), settings, AVAudioCommonFormat.PCMFloat32, false, out var createError);
        if (createError is not null)
            throw new InvalidOperationException($"AVAudioFile could not create {path}: {createError.LocalizedDescription}");
        if (!file.WriteFromBuffer(buffer, out var writeError))
            throw new InvalidOperationException($"AVAudioFile could not write {path}: {writeError?.LocalizedDescription}");
    }

    static unsafe void Render(IntPtr channels, int n)
    {
        float* samples = ((float**)channels)[0];
        double beat = 60.0 / Bpm;
        double[][] chords =
        {
            new[] { 261.63, 329.63, 392.00 },   // C
            new[] { 349.23, 440.00, 523.25 },   // F
            new[] { 392.00, 493.88, 587.33 },   // G
            new[] { 261.63, 329.63, 392.00 },   // C
        };
        double[] bass = { 65.41, 87.31, 98.00, 65.41 };
        for (int i = 0; i < n; i++)
        {
            double t = i / SampleRate;
            int beatIndex = (int)(t / beat);
            int bar = beatIndex / 4 % 4;
            double s = 0;
            foreach (var f in chords[bar]) s += 0.12 * Math.Sin(2 * Math.PI * f * t);
            s += 0.25 * Math.Sin(2 * Math.PI * bass[bar] * t);
            double tb = t - beatIndex * beat;
            double accent = beatIndex % 4 == 0 ? 0.75 : 0.6;
            s += accent * Math.Exp(-tb * 30) * Math.Sin(2 * Math.PI * (50 + 100 * Math.Exp(-tb * 40)) * tb);
            samples[i] = (float)Math.Clamp(s * 0.6, -1.0, 1.0);
        }
    }
}
