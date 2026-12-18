using GilReview = Gil.Review;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Eyu.Core.Linkage;
using Eyu.Core.Records;
using Xunit;

namespace Eyu.Core.Tests.Benchmark;

/// <summary>
/// Entity-resolution accuracy on labeled public benchmarks: Febrl's synthetic person records
/// (<see cref="Datasets"/> — an easy set of pairs and a harder set of clusters up to six records),
/// linked by <see cref="LinkagePipeline"/> and scored against each dataset's own cluster labels. Two things are measured, and they answer different questions:
/// <list type="bullet">
/// <item>the <b>census</b> — B-cubed precision, recall and F1 of the whole predicted clustering
/// against the full truth, which is what the linkage achieves on this corpus under this
/// configuration;</item>
/// <item>the <b>clerical review protocol</b> of <c>docs/clerical-review.md</c>, run with the
/// benchmark labels as the reviewer — a pilot draw, per-record scoring, the stratified estimate
/// and its intervals, repeated over many seeds so the report can say how often the 95% interval
/// actually contains the census value. On a corpus without labels that protocol is the only way
/// to a number; here it can be checked against the number it estimates.</item>
/// </list>
/// Beside them, the pre-filter's unlabeled error-rate estimate (<see cref="LinkageErrorRateEstimate"/>)
/// is set against the pair-level rates the labels give, and re-fitted at neighbouring thresholds —
/// the comparison and sensitivity lines of the protocol's report.
/// <para>
/// The dataset is not in this repository. Febrl's data files are licensed under the ANU Open
/// Source License 1.3 (a file-level copyleft), so rather than carry a third-party-licensed file,
/// the measurement downloads it from a fixed commit of a public mirror and refuses it unless its
/// SHA-256 matches. Excluded from the default build (<c>-p:IncludeEyuBenchmarks=true</c>): it needs
/// the network and it measures rather than gates. <c>EYU_BENCHMARK_REPORT</c> names a file for the
/// markdown report; <c>EYU_BENCHMARK_CACHE</c> a directory for the downloaded data (default: the
/// system temp directory).
/// </para>
/// </summary>
public class FebrlLinkageMeasurement(ITestOutputHelper output)
{
    /// <summary>
    /// <c>recordlinkage</c> (BSD-3) ships the Febrl datasets unchanged; this is the last commit that
    /// touched them. The files themselves remain under ANUOS 1.3 — Copyright 2002-2007
    /// Australian National University and others.
    /// </summary>
    private const string MirrorCommit = "8e4a5b1c1e5445a16fa24ad1894ac96e2016798a";

    /// <summary>
    /// One benchmark: which Febrl file, its pinned hash, and which of its entities to keep.
    /// <c>dataset1</c> is taken whole; <c>dataset3</c> (5,000 records, up to five duplicates per
    /// original, up to four modifications in a field and six in a record) is cut to every entity
    /// whose number is a multiple of five — whole clusters only, so the truth stays complete, and
    /// small enough for an all-pairs comparison.
    /// </summary>
    internal sealed record Dataset(string File, string Sha256, int EntityModulus, string Description);

    internal static readonly Dataset[] Datasets =
    [
        new("dataset1.csv", "637acf9db993a77cc49d479c7c53b739a748615f272a050ff973e8038b1b9cb6", 1,
            "every entity exactly two records (one original, one duplicate with one modified field) — the easy case"),
        new("dataset3.csv", "0e667330458ae88dd3d6b9cab39af4e7629a2fef98a810d0ea5f15e48220bdbf", 5,
            "entities numbered by a multiple of five; zero to five duplicates per original, up to four modifications in a field and six in a record"),
    ];

    private const string Reviewer = "benchmark-labels";

    private static readonly FieldComparison JaroWinklerLevels = FieldComparison.JaroWinkler(1.0, 0.92, 0.88);

    /// <summary>The protocol's pilot size (section 2: "30–50 reviewed records per stratum").</summary>
    private const int PilotPerStratum = ClericalReviewSampler.PilotRecordsPerStratum;

    /// <summary>Repetitions of the pilot over distinct seeds, for the interval-coverage line.</summary>
    private const int CoverageDraws = 100;

    [Fact]
    public async Task Measure_linkage_accuracy_on_febrl_benchmarks()
    {
        var report = new StringBuilder();
        report.AppendLine("# Entity-resolution accuracy — Febrl (labeled public benchmark)");
        report.AppendLine();
        report.AppendLine("Reviewer: the benchmark's own labels, applied as a blind reviewer would (every candidate of a sampled record judged Same or Different; never *cannot tell*). No human adjudication — a labeled benchmark is the ground truth.");
        report.AppendLine("Blocking: none (all pairs compared). Fields compared: every column except `rec_id` unless a configuration drops some; a blank value is never counted as disagreement.");
        report.AppendLine();

        // With a date of birth and an identity number on every record, an all-pairs comparison over
        // ten fields separates Febrl's duplicates almost perfectly — a ceiling that says the pipeline
        // is correct, not how it degrades, and that leaves the review protocol nothing to estimate.
        // Dropping the two identifiers is the common real case (names and addresses only) and the one
        // where errors appear.
        string[] identifiers = ["date_of_birth", "soc_sec_id"];
        var configurations = new (string Name, LinkageOptions Options, string[] Dropped)[]
        {
            ("exact (default)", LinkageOptions.Default, []),
            ("Jaro-Winkler ≥ 0.90", LinkageOptions.Default with { Comparison = FieldComparison.JaroWinkler() }, []),
            ("exact, without date of birth and identity number", LinkageOptions.Default, identifiers),
            ("Jaro-Winkler ≥ 0.90, without date of birth and identity number", LinkageOptions.Default with { Comparison = FieldComparison.JaroWinkler() }, identifiers),

            // Levels: equal, ≥ 0.92, ≥ 0.88, below — the top of a common name comparison, each level fitted.
            ("Jaro-Winkler levels 1.0 / 0.92 / 0.88", LinkageOptions.Default with { Comparison = JaroWinklerLevels }, []),
            ("Jaro-Winkler levels 1.0 / 0.92 / 0.88, without date of birth and identity number", LinkageOptions.Default with { Comparison = JaroWinklerLevels }, identifiers),
        };

        foreach (var dataset in Datasets)
        {
            var (records, truth) = Parse(await LoadDatasetAsync(dataset), dataset.EntityModulus);
            report.AppendLine(CultureInfo.InvariantCulture, $"# `{dataset.File}` (Febrl, ANUOS 1.3), SHA-256 `{dataset.Sha256[..12]}…`");
            report.AppendLine();
            report.AppendLine(CultureInfo.InvariantCulture, $"{records.Count} synthetic person records, {truth.Count} true entities ({string.Join(" · ", truth.GroupBy(t => t.RecordIds.Count).OrderBy(g => g.Key).Select(g => $"{g.Count()}×size {g.Key}"))}) — {dataset.Description}.");
            report.AppendLine();

            foreach (var (name, options, dropped) in configurations)
            {
                var compared = dropped.Length == 0
                    ? records
                    : records.Select(r => new RawRecord(r.Id, r.Fields.Where(f => !dropped.Contains(f.Key)).ToDictionary(f => f.Key, f => f.Value))).ToList();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var analysis = LinkagePipeline.Analyze(compared, options);
                var analysisTime = clock.Elapsed;
                AppendConfiguration(report, $"{dataset.File} — {name}", options, analysis, compared, truth, analysisTime);
            }
        }

        output.WriteLine(report.ToString());
        var reportPath = Environment.GetEnvironmentVariable("EYU_BENCHMARK_REPORT");
        if (!string.IsNullOrWhiteSpace(reportPath))
        {
            await File.WriteAllTextAsync(reportPath, report.ToString(), TestContext.Current.CancellationToken);
        }
    }

    /// <summary>
    /// The same thresholds read on two scales, over the same fitted pairs: the raw log-likelihood
    /// ratio <see cref="LinkageClassifier"/> uses today, and the posterior log-odds (ratio plus the
    /// logit of the fitted match prior) that <see cref="LinkageConfidenceAdjuster"/> reports. Per
    /// scale: the errors the pre-filter makes outside the gray zone — which no adjudication can
    /// undo — the gray-zone workload handed to the model, and the census the linkage would reach
    /// if every gray-zone pair were adjudicated correctly.
    /// </summary>
    [Fact]
    public async Task Compare_threshold_scales_on_febrl_benchmarks()
    {
        var report = new StringBuilder();
        report.AppendLine("# Threshold scale — raw log-likelihood ratio vs. posterior log-odds (Febrl)");
        report.AppendLine();
        report.AppendLine("| configuration | prior logit | scale | false match | false non-match | gray pairs (true match / non-match) | census F1 before adjudication | census F1, gray adjudicated correctly |");
        report.AppendLine("|---|---|---|---|---|---|---|---|");

        string[] identifiers = ["date_of_birth", "soc_sec_id"];
        var configurations = new (string Name, LinkageOptions Options, string[] Dropped)[]
        {
            ("exact", LinkageOptions.Default, []),
            ("JW", LinkageOptions.Default with { Comparison = FieldComparison.JaroWinkler() }, []),
            ("exact, no ids", LinkageOptions.Default, identifiers),
            ("JW, no ids", LinkageOptions.Default with { Comparison = FieldComparison.JaroWinkler() }, identifiers),
        };

        foreach (var dataset in Datasets)
        {
            var (records, truth) = Parse(await LoadDatasetAsync(dataset), dataset.EntityModulus);
            var clusterOf = ClusterIndex(truth);
            var ids = records.Select(r => r.Id).ToList();
            foreach (var (name, options, dropped) in configurations)
            {
                var compared = dropped.Length == 0
                    ? records
                    : records.Select(r => new RawRecord(r.Id, r.Fields.Where(f => !dropped.Contains(f.Key)).ToDictionary(f => f.Key, f => f.Value))).ToList();
                var analysis = LinkagePipeline.Analyze(compared, options);
                var priorLogit = Math.Log(analysis.Parameters!.MatchPrior / (1.0 - analysis.Parameters.MatchPrior));

                foreach (var (scale, shift) in new[] { ("raw LLR", 0.0), ("posterior", priorLogit) })
                {
                    var pairs = analysis.PairLinkages
                        .Select(p => p with { Classification = LinkageClassifier.Classify(p.LogLikelihoodRatio + shift, options.MatchThreshold, options.NonMatchThreshold) })
                        .ToList();
                    var clustering = EntityClusterer.Cluster(ids, pairs);
                    long falseMatch = 0, falseNonMatch = 0, grayMatch = 0, grayNonMatch = 0;
                    foreach (var pair in pairs)
                    {
                        var same = clusterOf[pair.RecordIdA] == clusterOf[pair.RecordIdB];
                        switch (pair.Classification)
                        {
                            case LinkageClassification.Match when !same: falseMatch++; break;
                            case LinkageClassification.NonMatch when same: falseNonMatch++; break;
                            case LinkageClassification.GrayZone when same: grayMatch++; break;
                            case LinkageClassification.GrayZone: grayNonMatch++; break;
                        }
                    }

                    var before = ClusteringMetrics.BCubed(clustering.Clusters, truth);
                    var adjudicated = EntityClusterer.Cluster(ids, pairs
                        .Select(p => p.Classification == LinkageClassification.GrayZone
                            ? p with { Classification = clusterOf[p.RecordIdA] == clusterOf[p.RecordIdB] ? LinkageClassification.Match : LinkageClassification.NonMatch }
                            : p)
                        .ToList());
                    var after = ClusteringMetrics.BCubed(adjudicated.Clusters, truth);
                    report.AppendLine(CultureInfo.InvariantCulture,
                        $"| {dataset.File} — {name} | {priorLogit:0.00} | {scale} | {falseMatch} | {falseNonMatch} | {grayMatch + grayNonMatch} ({grayMatch} / {grayNonMatch}) | {before.F1:0.0000} (P {before.Precision:0.0000} R {before.Recall:0.0000}) | {after.F1:0.0000} (P {after.Precision:0.0000} R {after.Recall:0.0000}) |");
                }
            }
        }

        output.WriteLine(report.ToString());
        var reportPath = Environment.GetEnvironmentVariable("EYU_BENCHMARK_REPORT");
        if (!string.IsNullOrWhiteSpace(reportPath))
        {
            await File.WriteAllTextAsync(reportPath, report.ToString(), TestContext.Current.CancellationToken);
        }
    }

    /// <summary>
    /// One new record at a time against a known population — the «is this someone we already know» use,
    /// scored with parameters measured once on the population (<see cref="LinkagePipeline.EstimateNonMatchAgreement"/>,
    /// <see cref="FieldLinkageParameters.FromNonMatchAgreement"/>, m = 0.92). From <c>dataset3</c>'s originals,
    /// <c>N</c> drawn at random are the known people; up to 300 duplicates of theirs are the same people coming
    /// back and 300 originals left out are strangers. Rows vary the fields (all of them, or only the names and
    /// where the person lives), the surnames (Febrl's own, or redrawn per person from the published shares of
    /// Korean surnames — 2015 census: Kim 21.5%, Lee 14.7%, Park 8.4%, Choi 4.7%, Jung 4.3%, the next five
    /// splitting the rest of the top ten's 63.9%, the remaining 36.1% spread over a hundred), and whether
    /// value frequencies are used (<see cref="FieldLinkageParameters.ValueFrequencies"/> on the name and town
    /// fields). Exact comparison, no blocking.
    /// </summary>
    [Fact]
    public async Task Measure_scoring_new_records_against_a_known_population()
    {
        var dataset = Datasets.Single(d => d.File == "dataset3.csv");
        var (all, _) = Parse(await LoadDatasetAsync(dataset), entityModulus: 1);
        var originals = all.Where(r => r.Id.EndsWith("-org", StringComparison.Ordinal)).OrderBy(r => r.Id, StringComparer.Ordinal).ToList();
        var returning = all.Where(r => !r.Id.EndsWith("-org", StringComparison.Ordinal)).OrderBy(r => r.Id, StringComparer.Ordinal).ToList();
        var random = new Random(20261023);
        var drawn = originals.OrderBy(_ => random.Next()).ToList();
        string[] thin = ["given_name", "surname", "suburb", "state"];

        var report = new StringBuilder();
        report.AppendLine("# One new record against a known population (Febrl dataset3)");
        report.AppendLine();
        report.AppendLine("| fields | surnames | value frequencies | N known | returning: Match / Gray / not listed | wrong Gray per returning record: mean · p95 · max | wrong Match (total) | strangers with a Match (of which every Match shares the full name) | stranger Gray: mean · p95 · max |");
        report.AppendLine("|---|---|---|---|---|---|---|---|---|");
        foreach (var fields in new[] { "all", "names and town" })
            foreach (var korean in new[] { false, true })
                foreach (var frequencies in new[] { false, true })
                    foreach (var n in new[] { 500, 1500 })
                    {
                        RawRecord Shape(RawRecord r) => new(r.Id, r.Fields
                            .Where(f => fields == "all" || thin.Contains(f.Key))
                            .ToDictionary(f => f.Key, f => f.Key == "surname" && korean ? KoreanSurname(Entity(r.Id)) : f.Value, StringComparer.Ordinal));

                        var known = drawn.Take(n).Select(Shape).ToList();
                        var knownIds = known.Select(r => Entity(r.Id)).ToHashSet(StringComparer.Ordinal);
                        var parameters = FieldLinkageParameters.FromNonMatchAgreement(LinkagePipeline.EstimateNonMatchAgreement(known), 0.92, 0.001);
                        if (frequencies)
                        {
                            parameters = parameters with { ValueFrequencies = LinkagePipeline.MeasureValueFrequencies(known, ["given_name", "surname", "suburb"]) };
                        }

                        var entities = known.Select(r => new KnownEntity(Entity(r.Id), r.Id, "Person", [r])).ToList();
                        IReadOnlyList<KnownEntityCandidate> Score(RawRecord r) => LinkagePipeline.Analyze([r], entities, parameters).KnownCandidates;

                        int match = 0, gray = 0, unlisted = 0, wrongMatch = 0;
                        var wrongGray = new List<int>();
                        foreach (var record in returning.Where(r => knownIds.Contains(Entity(r.Id))).Take(300).Select(Shape))
                        {
                            var candidates = Score(record);
                            var truth = candidates.FirstOrDefault(c => c.KnownEntityKey == Entity(record.Id));
                            if (truth is null) unlisted++;
                            else if (truth.Classification == LinkageClassification.Match) match++;
                            else gray++;
                            wrongGray.Add(candidates.Count(c => c.KnownEntityKey != Entity(record.Id) && c.Classification == LinkageClassification.GrayZone));
                            wrongMatch += candidates.Count(c => c.KnownEntityKey != Entity(record.Id) && c.Classification == LinkageClassification.Match);
                        }

                        var strangerGray = new List<int>();
                        int strangersMatched = 0, sameFullName = 0;
                        var byKey = known.ToDictionary(r => Entity(r.Id), StringComparer.Ordinal);
                        var strangers = drawn.Skip(n).Take(300).Select(Shape).Select(r => r with { Id = r.Id + "-new" }).ToList();
                        foreach (var stranger in strangers)
                        {
                            var candidates = Score(stranger);
                            strangerGray.Add(candidates.Count(c => c.Classification == LinkageClassification.GrayZone));
                            var matched = candidates.Where(c => c.Classification == LinkageClassification.Match).ToList();
                            if (matched.Count == 0) continue;
                            strangersMatched++;
                            if (matched.All(c => SameName(byKey[c.KnownEntityKey], stranger, "given_name") && SameName(byKey[c.KnownEntityKey], stranger, "surname"))) sameFullName++;
                        }

                        static string Spread(List<int> xs)
                        {
                            var sorted = xs.Order().ToList();
                            return string.Create(CultureInfo.InvariantCulture, $"{xs.Average():0.0} · {sorted[(int)(0.95 * (sorted.Count - 1))]} · {sorted[^1]}");
                        }

                        report.AppendLine(CultureInfo.InvariantCulture,
                            $"| {fields} | {(korean ? "Korean shares" : "Febrl")} | {(frequencies ? "yes" : "no")} | {n} | {match} / {gray} / {unlisted} of {wrongGray.Count} | {Spread(wrongGray)} | {wrongMatch} | {strangersMatched} of {strangers.Count} ({sameFullName} same full name) | {Spread(strangerGray)} |");
                    }

        output.WriteLine(report.ToString());
        var reportPath = Environment.GetEnvironmentVariable("EYU_BENCHMARK_REPORT");
        if (!string.IsNullOrWhiteSpace(reportPath))
        {
            await File.WriteAllTextAsync(reportPath, report.ToString(), TestContext.Current.CancellationToken);
        }
    }

    /// <summary>
    /// The review protocol on a population of concentrated surnames, where some candidates cannot be told apart from
    /// the record itself. Only the names and where the person lives are compared and shown (given name, surname,
    /// suburb, state), with Febrl's surnames or the published shares of Korean surnames (<see cref="KoreanSurname"/>).
    /// The reviewer is the benchmark labels, with one limit taken from the records rather than assumed: a candidate
    /// that shows the same value as the sampled record in every one of those fields cannot be settled from what the
    /// reviewer is shown, so it is answered <see cref="ReviewOutcome.CannotTell"/> whatever the labels say. No error
    /// rate is invented for the reviewer. Per configuration, over 100 pilots: how many sampled records are excluded,
    /// how often the interval of the scored records contains the census, and how often the band the exclusions leave
    /// (the normal interval of the worst-case strata to that of the best-case strata) does.
    /// </summary>
    [Fact]
    public async Task Review_a_population_with_indistinguishable_candidates_on_febrl_benchmarks()
    {
        string[] shown = ["given_name", "surname", "suburb", "state"];
        var report = new StringBuilder();
        report.AppendLine("# Clerical review where candidates can be indistinguishable — Febrl, names and town only");
        report.AppendLine();
        report.AppendLine(CultureInfo.InvariantCulture, $"Reviewer: the labels, except that a candidate equal to the sampled record in every shown field is answered *cannot tell*. Exact comparison, no blocking, {CoverageDraws} pilots of {PilotPerStratum} per stratum. *scored interval* = the normal 95% interval of the records that were not excluded; *band* = from the low end of the worst-case strata's normal interval to the high end of the best-case strata's.");
        report.AppendLine();
        report.AppendLine("| set | surnames | records with an indistinguishable other record | records linked (true) · unlabeled-estimate caveats | census precision · recall | excluded per pilot: mean · max (of reviewed) | precision: scored interval covers · band covers · mean band width | recall: scored interval covers · band covers · mean band width |");
        report.AppendLine("|---|---|---|---|---|---|---|---|");

        foreach (var dataset in Datasets)
        {
            var (all, truth) = Parse(await LoadDatasetAsync(dataset), dataset.EntityModulus);
            var trulyLinked = truth.Where(c => c.RecordIds.Count >= 2).Sum(c => c.RecordIds.Count);
            var clusterOf = ClusterIndex(truth);
            foreach (var korean in new[] { false, true })
            {
                var records = all.Select(r => new RawRecord(r.Id, r.Fields
                        .Where(f => shown.Contains(f.Key))
                        .ToDictionary(f => f.Key, f => f.Key == "surname" && korean ? KoreanSurname(Entity(r.Id)) : f.Value, StringComparer.Ordinal)))
                    .ToList();
                var byId = records.ToDictionary(r => r.Id, StringComparer.Ordinal);
                var looks = records.GroupBy(r => string.Join('\u001f', shown.Select(f => r.Fields.GetValueOrDefault(f)?.Trim().ToUpperInvariant() ?? string.Empty)), StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
                string Look(RawRecord r) => string.Join('\u001f', shown.Select(f => r.Fields.GetValueOrDefault(f)?.Trim().ToUpperInvariant() ?? string.Empty));
                var indistinguishable = records.Count(r => looks[Look(r)] > 1);

                var analysis = LinkagePipeline.Analyze(records, LinkageOptions.Default);
                var census = ClusteringMetrics.BCubed(analysis.Clustering.Clusters, truth);
                var ids = records.Select(r => r.Id).ToList();

                var excluded = new List<int>();
                int reviewed = 0, precisionScored = 0, precisionBand = 0, recallScored = 0, recallBand = 0, noEstimate = 0;
                double precisionWidth = 0, recallWidth = 0;
                for (var seed = 1; seed <= CoverageDraws; seed++)
                {
                    var sample = ClericalReviewSampler.DrawPilot(analysis, PilotPerStratum, seed);
                    var verdicts = sample.Strata
                        .SelectMany(s => s.SelectedRecordIds)
                        .SelectMany(record => ids.Where(candidate => candidate != record)
                            .Select(candidate => new ReviewVerdict(
                                record,
                                candidate,
                                Look(byId[record]) == Look(byId[candidate]) ? ReviewOutcome.CannotTell
                                    : clusterOf[record] == clusterOf[candidate] ? ReviewOutcome.Same : ReviewOutcome.Different,
                                Reviewer)))
                        .ToList();
                    var scoring = ClericalReviewScoring.Score(analysis, sample, verdicts, Reviewer);
                    excluded.Add(scoring.Exclusions.Sum(e => e.Excluded));
                    reviewed = scoring.Exclusions.Sum(e => e.Reviewed);
                    if (scoring.Precision.Any(s => s.ReviewedScores.Count == 0))
                    {
                        noEstimate++;
                    }
                    else
                    {
                        precisionScored += Covers(ClericalReviewEstimator.Estimate(scoring.Precision, seed).Normal, census.Precision);
                        recallScored += Covers(ClericalReviewEstimator.Estimate(scoring.Recall, seed).Normal, census.Recall);
                    }

                    var (pLow, pHigh) = (ClericalReviewEstimator.Estimate(scoring.PrecisionBounds.Lower, seed).Normal.Low, ClericalReviewEstimator.Estimate(scoring.PrecisionBounds.Upper, seed).Normal.High);
                    var (rLow, rHigh) = (ClericalReviewEstimator.Estimate(scoring.RecallBounds.Lower, seed).Normal.Low, ClericalReviewEstimator.Estimate(scoring.RecallBounds.Upper, seed).Normal.High);
                    precisionBand += Covers(new ScoreInterval(pLow, pHigh), census.Precision);
                    recallBand += Covers(new ScoreInterval(rLow, rHigh), census.Recall);
                    precisionWidth += pHigh - pLow;
                    recallWidth += rHigh - rLow;
                }

                var scoredNote = noEstimate == 0 ? string.Empty : $" ({noEstimate} pilots left a stratum with nothing scored)";
                report.AppendLine(CultureInfo.InvariantCulture,
                    $"| {dataset.File} | {(korean ? "Korean shares" : "Febrl")} | {indistinguishable} of {records.Count} | {analysis.Clustering.Clusters.Where(c => c.RecordIds.Count >= 2).Sum(c => c.RecordIds.Count)} ({trulyLinked}) · {analysis.ErrorRates?.Caveats.ToString() ?? "none"} | {census.Precision:0.0000} · {census.Recall:0.0000} | {excluded.Average():0.0} · {excluded.Max()} (of {reviewed}) | {precisionScored}/{CoverageDraws - noEstimate}{scoredNote} · {precisionBand}/{CoverageDraws} · {precisionWidth / CoverageDraws:0.000} | {recallScored}/{CoverageDraws - noEstimate} · {recallBand}/{CoverageDraws} · {recallWidth / CoverageDraws:0.000} |");
            }
        }

        output.WriteLine(report.ToString());
        var reportPath = Environment.GetEnvironmentVariable("EYU_BENCHMARK_REPORT");
        if (!string.IsNullOrWhiteSpace(reportPath))
        {
            await File.WriteAllTextAsync(reportPath, report.ToString(), TestContext.Current.CancellationToken);
        }
    }

    /// <summary>
    /// The round after a pilot, with and without a floor under the allocation. <see cref="ClericalReviewSampler.AllocateNeyman"/>
    /// gives every stratum at least one record; <c>Gil.Review</c> 0.2.0 can give it more
    /// (<c>minimumPerStratum</c>). The pilot is simulated as the protocol draws it and the benchmark labels answer for the
    /// reviewer; the second round is allocated by Neyman at a given floor and drawn from what the pilot left; the
    /// estimate is the stratum mean of pilot and second round together. Over many seeds, the error of each stratum's
    /// mean against the census value of that stratum — worst stratum and overall — says what the floor buys.
    /// The pilot sizes include ones smaller than the protocol's 30 per stratum: with 30, no stratum is ever left with
    /// fewer than 30 reviewed records whatever the allocation, so the floor can only matter when the pilot is small.
    /// </summary>
    [Fact]
    public async Task Compare_allocation_floors_after_a_pilot_on_febrl_benchmarks()
    {
        string[] identifiers = ["date_of_birth", "soc_sec_id"];
        var configurations = new (string Name, LinkageOptions Options)[]
        {
            ("exact", LinkageOptions.Default),
            ("Jaro-Winkler levels 1.0 / 0.92 / 0.88", LinkageOptions.Default with { Comparison = JaroWinklerLevels }),
        };
        int[] pilots = [30, 10, 5];
        double[] budgets = [0.05, 0.10];
        int[] floors = [1, 5, 10];
        const int draws = 300;

        var report = new StringBuilder();
        report.AppendLine("# Allocation floor after a pilot — Febrl (labeled public benchmark)");
        report.AppendLine();
        report.AppendLine(CultureInfo.InvariantCulture, $"Records are compared without date of birth and identity number (where errors appear). Per cell: {draws} seeds; the pilot is drawn by `DrawPilot`, the second round by Neyman allocation at the floor (floor 1 = `ClericalReviewSampler.AllocateNeyman`; 5 and 10 = `Gil.Review` `minimumPerStratum`) from the records the pilot left, the stratum estimate is the mean of both together. Error = estimate − the stratum's census mean; RMSE over seeds. *worst stratum* = the largest per-stratum RMSE; *overall* = RMSE of the population-weighted estimate.");
        report.AppendLine();

        foreach (var dataset in Datasets)
        {
            var (records, truth) = Parse(await LoadDatasetAsync(dataset), dataset.EntityModulus);
            var compared = records.Select(r => new RawRecord(r.Id, r.Fields.Where(f => !identifiers.Contains(f.Key)).ToDictionary(f => f.Key, f => f.Value))).ToList();
            foreach (var (name, options) in configurations)
            {
                var analysis = LinkagePipeline.Analyze(compared, options);
                var perRecord = ClusteringMetrics.BCubedPerRecord(analysis.Clustering.Clusters, truth);
                var strata = ClericalReviewSampler.StratifyRecords(analysis);
                var groups = Enum.GetValues<ReviewStratumKind>()
                    .Select(kind => (Kind: kind, Ids: strata.Where(p => p.Value == kind).Select(p => p.Key).Order(StringComparer.Ordinal).ToList()))
                    .Where(g => g.Ids.Count > 0)
                    .ToList();
                report.AppendLine(CultureInfo.InvariantCulture, $"## {dataset.File} — {name}");
                report.AppendLine();
                report.AppendLine(CultureInfo.InvariantCulture, $"N = {records.Count}; strata: {string.Join(" · ", groups.Select(g => $"{g.Kind} {g.Ids.Count}"))}; census per stratum — precision {string.Join(" / ", groups.Select(g => g.Ids.Average(id => perRecord[id].Precision).ToString("0.000", CultureInfo.InvariantCulture)))}, recall {string.Join(" / ", groups.Select(g => g.Ids.Average(id => perRecord[id].Recall).ToString("0.000", CultureInfo.InvariantCulture)))}.");
                report.AppendLine();
                report.AppendLine("| score | pilot/stratum | round-2 budget | floor | worst-stratum RMSE | overall RMSE | seeds a stratum got < 5 round-2 records |");
                report.AppendLine("|---|---|---|---|---|---|---|");
                foreach (var score in new[] { "precision", "recall" })
                {
                    double Of(string id) => score == "precision" ? perRecord[id].Precision : perRecord[id].Recall;
                    var census = groups.Select(g => g.Ids.Average(Of)).ToArray();
                    var weights = groups.Select(g => (double)g.Ids.Count / records.Count).ToArray();
                    var overallCensus = weights.Zip(census, (w, c) => w * c).Sum();
                    foreach (var pilot in pilots)
                    {
                        foreach (var fraction in budgets)
                        {
                            var budget = Math.Max(groups.Count * 2, (int)Math.Round(records.Count * fraction));
                            foreach (var floor in floors)
                            {
                                var squared = new double[groups.Count];
                                var overallSquared = 0.0;
                                var thin = 0;
                                for (var seed = 1; seed <= draws; seed++)
                                {
                                    var sample = ClericalReviewSampler.DrawPilot(analysis, pilot, seed);
                                    var spreads = new List<StratumSpread>();
                                    var pilotIds = new List<HashSet<string>>();
                                    for (var h = 0; h < groups.Count; h++)
                                    {
                                        var picked = sample.Strata.Single(s => s.Name == groups[h].Kind.ToString()).SelectedRecordIds;
                                        pilotIds.Add([.. picked]);
                                        var scores = picked.Select(Of).ToArray();
                                        var mean = scores.Average();
                                        var sd = scores.Length > 1 ? Math.Sqrt(scores.Sum(x => (x - mean) * (x - mean)) / (scores.Length - 1)) : 0.0;
                                        spreads.Add(new StratumSpread(groups[h].Ids.Count, sd));
                                    }

                                    var allocation = floor == 1
                                        ? ClericalReviewSampler.AllocateNeyman(spreads, budget)
                                        : [.. GilReview.ReviewSampler.AllocateNeyman([.. spreads.Select(sp => new GilReview.StratumSpread(sp.PopulationSize, sp.StandardDeviation))], budget, floor).Select(c => checked((int)c))];
                                    var estimate = 0.0;
                                    for (var h = 0; h < groups.Count; h++)
                                    {
                                        var rest = groups[h].Ids.Where(id => !pilotIds[h].Contains(id)).ToList();
                                        var rng = new Random((seed * 7919) + h);
                                        var round2 = rest.OrderBy(_ => rng.Next()).Take(allocation[h]).ToList();
                                        thin += round2.Count < 5 ? 1 : 0;
                                        var mean = pilotIds[h].Concat(round2).Average(Of);
                                        squared[h] += (mean - census[h]) * (mean - census[h]);
                                        estimate += weights[h] * mean;
                                    }

                                    overallSquared += (estimate - overallCensus) * (estimate - overallCensus);
                                }

                                var worst = squared.Max(x => Math.Sqrt(x / draws));
                                report.AppendLine(CultureInfo.InvariantCulture, $"| {score} | {pilot} | {budget} | {floor} | {worst:0.0000} | {Math.Sqrt(overallSquared / draws):0.0000} | {thin}/{draws * groups.Count} |");
                            }
                        }
                    }
                }

                report.AppendLine();
            }
        }

        output.WriteLine(report.ToString());
        var reportPath = Environment.GetEnvironmentVariable("EYU_BENCHMARK_REPORT");
        if (!string.IsNullOrWhiteSpace(reportPath))
        {
            await File.WriteAllTextAsync(reportPath, report.ToString(), TestContext.Current.CancellationToken);
        }
    }

    private static string Entity(string recordId) => recordId[..recordId.IndexOf('-', 4)];

    private static bool SameName(RawRecord a, RawRecord b, string field) =>
        string.Equals(a.Fields.GetValueOrDefault(field)?.Trim(), b.Fields.GetValueOrDefault(field)?.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>A surname for the person, drawn from the published shares of Korean surnames — the same draw every run.</summary>
    private static string KoreanSurname(string entity)
    {
        (string Name, double Share)[] shares =
        [
            ("kim", 21.5), ("lee", 14.7), ("park", 8.4), ("choi", 4.7), ("jung", 4.3),
            ("kang", 2.3), ("jo", 2.1), ("yoon", 2.1), ("jang", 2.0), ("lim", 1.8),
            .. Enumerable.Range(0, 100).Select(i => ($"other{i:00}", 0.361)),
        ];
        // A digest, not a rolling hash of the id: ids that differ in their last digits («rec-12», «rec-13») have rolling hashes a few
        // steps apart, which landed four people in five on one surname instead of the shares above.
        var point = BitConverter.ToUInt32(SHA256.HashData(Encoding.UTF8.GetBytes(entity))) / (uint.MaxValue + 1.0) * shares.Sum(s => s.Share);
        foreach (var (name, share) in shares)
        {
            if ((point -= share) < 0)
            {
                return name;
            }
        }

        return shares[^1].Name;
    }

    private static void AppendConfiguration(
        StringBuilder report,
        string name,
        LinkageOptions options,
        LinkageAnalysis analysis,
        IReadOnlyList<RawRecord> records,
        IReadOnlyList<RecordCluster> truth,
        TimeSpan analysisTime)
    {
        var predicted = analysis.Clustering.Clusters;
        var census = ClusteringMetrics.BCubed(predicted, truth);
        var linked = predicted.Where(c => c.RecordIds.Count >= 2).Sum(c => c.RecordIds.Count);
        var trulyLinked = truth.Where(c => c.RecordIds.Count >= 2).Sum(c => c.RecordIds.Count);
        var strata = ClericalReviewSampler.StratifyRecords(analysis);

        report.AppendLine(CultureInfo.InvariantCulture, $"## {name}");
        report.AppendLine();
        report.AppendLine(CultureInfo.InvariantCulture, $"Thresholds: match ≥ {options.MatchThreshold}, non-match ≤ {options.NonMatchThreshold} (log-likelihood ratio); EM max {options.MaxIterations} iterations, tolerance {options.ConvergenceTolerance}.");
        if (analysis.Parameters is { } parameters)
        {
            // Each field's level distributions, disagreement first: a two-level field reads m=1−m/m.
            static string Levels(IReadOnlyList<double> levels) => string.Join("/", levels.Select(p => p.ToString("0.000", CultureInfo.InvariantCulture)));
            var fields = parameters.MLevelProbabilities.Keys.Order(StringComparer.Ordinal)
                .Select(f => $"{f} m={Levels(parameters.MLevelProbabilities[f])} u={Levels(parameters.ULevelProbabilities[f])}");
            report.AppendLine(CultureInfo.InvariantCulture, $"Fitted: status {parameters.Status}, match prior {parameters.MatchPrior:0.00000}; {string.Join(" · ", fields)}.");
        }

        report.AppendLine();
        report.AppendLine("| line | value |");
        report.AppendLine("|---|---|");
        report.AppendLine(CultureInfo.InvariantCulture, $"| Population | N = {records.Count}; {string.Join(" · ", Enum.GetValues<ReviewStratumKind>().Select(k => $"{k} {strata.Values.Count(v => v == k)}"))} |");
        report.AppendLine(CultureInfo.InvariantCulture, $"| **Census B-cubed** (full truth) | precision **{census.Precision:0.0000}** · recall **{census.Recall:0.0000}** · F1 **{census.F1:0.0000}** |");
        report.AppendLine(CultureInfo.InvariantCulture, $"| Linkage rate | {linked}/{records.Count} = {(double)linked / records.Count:0.000} in a cluster of ≥ 2 (truth: {(double)trulyLinked / records.Count:0.000}); predicted clusters {predicted.Count} (truth {truth.Count}) · gray-zone pairs {analysis.Clustering.GrayZonePairs.Count} |");

        var clock = System.Diagnostics.Stopwatch.StartNew();
        AppendReviewLines(report, analysis, truth, census);
        var reviewTime = clock.Elapsed;
        clock.Restart();
        AppendPairLines(report, options, analysis, records, truth);
        var pairTime = clock.Elapsed;

        // Where a run's time goes, so that a slow run says what to make faster. Not comparable
        // across machines; everything above this line is deterministic, this line is not.
        report.AppendLine(CultureInfo.InvariantCulture, $"| Run cost | linkage {analysisTime.TotalSeconds:0}s · review simulation ({CoverageDraws} pilots) {reviewTime.TotalSeconds:0}s · comparison and sensitivity (4 re-fits) {pairTime.TotalSeconds:0}s |");
        report.AppendLine();
    }

    /// <summary>One pilot as the report's Sample/Scores lines, then the same pilot over many seeds for coverage.</summary>
    private static void AppendReviewLines(StringBuilder report, LinkageAnalysis analysis, IReadOnlyList<RecordCluster> truth, ClusteringScore census)
    {
        var clusterOf = ClusterIndex(truth);

        var first = RunPilot(analysis, clusterOf, seed: 1);
        report.AppendLine(CultureInfo.InvariantCulture, $"| Sample | pilot, {PilotPerStratum} per stratum, simple random without replacement, seed 1: {string.Join(" · ", first.Sample.Strata.Select(s => $"{s.Name} {s.SelectedRecordIds.Count}/{s.PopulationSize}"))} (caveats: {first.Sample.Caveats}) |");
        report.AppendLine(CultureInfo.InvariantCulture, $"| Scores (pilot estimate, seed 1) | precision {Describe(first.Precision)} · recall {Describe(first.Recall)} |");
        report.AppendLine(CultureInfo.InvariantCulture, $"| Exclusions | {first.Excluded} (the labels never answer *cannot tell*) |");

        int precisionCovered = 0, recallCovered = 0, precisionBootCovered = 0, recallBootCovered = 0, reliable = 0;
        double precisionError = 0, recallError = 0;
        for (var seed = 1; seed <= CoverageDraws; seed++)
        {
            var pilot = seed == 1 ? first : RunPilot(analysis, clusterOf, seed);
            precisionCovered += Covers(pilot.Precision.Normal, census.Precision);
            recallCovered += Covers(pilot.Recall.Normal, census.Recall);
            precisionBootCovered += Covers(pilot.Precision.Bootstrap, census.Precision);
            recallBootCovered += Covers(pilot.Recall.Bootstrap, census.Recall);
            reliable += pilot.Precision.IsReliable && pilot.Recall.IsReliable ? 1 : 0;
            precisionError += Math.Abs(pilot.Precision.Estimate - census.Precision);
            recallError += Math.Abs(pilot.Recall.Estimate - census.Recall);
        }

        report.AppendLine(CultureInfo.InvariantCulture, $"| Interval coverage ({CoverageDraws} pilots, seeds 1–{CoverageDraws}) | census inside the 95% interval — precision: normal {precisionCovered}/{CoverageDraws}, bootstrap {precisionBootCovered}/{CoverageDraws} · recall: normal {recallCovered}/{CoverageDraws}, bootstrap {recallBootCovered}/{CoverageDraws}; mean absolute error precision {precisionError / CoverageDraws:0.0000}, recall {recallError / CoverageDraws:0.0000}; estimates without caveats {reliable}/{CoverageDraws} |");
    }

    private static (ReviewSample Sample, ClericalReviewEstimate Precision, ClericalReviewEstimate Recall, int Excluded) RunPilot(
        LinkageAnalysis analysis, IReadOnlyDictionary<string, int> clusterOf, int seed)
    {
        var sample = ClericalReviewSampler.DrawPilot(analysis, PilotPerStratum, seed);
        var ids = clusterOf.Keys.ToList();
        var verdicts = sample.Strata
            .SelectMany(s => s.SelectedRecordIds)
            .SelectMany(record => ids.Where(candidate => candidate != record)
                .Select(candidate => new ReviewVerdict(
                    record,
                    candidate,
                    clusterOf[record] == clusterOf[candidate] ? ReviewOutcome.Same : ReviewOutcome.Different,
                    Reviewer)))
            .ToList();

        var scoring = ClericalReviewScoring.Score(analysis, sample, verdicts, Reviewer);
        return (
            sample,
            ClericalReviewEstimator.Estimate(scoring.Precision, seed),
            ClericalReviewEstimator.Estimate(scoring.Recall, seed),
            scoring.Exclusions.Sum(e => e.Excluded));
    }

    /// <summary>The comparison line (unlabeled estimate vs. labeled pair rates), sensitivity, and the pairwise side-by-side.</summary>
    private static void AppendPairLines(
        StringBuilder report,
        LinkageOptions options,
        LinkageAnalysis analysis,
        IReadOnlyList<RawRecord> records,
        IReadOnlyList<RecordCluster> truth)
    {
        var clusterOf = ClusterIndex(truth);
        long trueMatches = 0, trueNonMatches = 0, falseMatch = 0, falseNonMatch = 0, grayMatch = 0, grayNonMatch = 0;
        foreach (var pair in analysis.PairLinkages)
        {
            var same = clusterOf[pair.RecordIdA] == clusterOf[pair.RecordIdB];
            if (same)
            {
                trueMatches++;
                if (pair.Classification == LinkageClassification.NonMatch) falseNonMatch++;
                if (pair.Classification == LinkageClassification.GrayZone) grayMatch++;
            }
            else
            {
                trueNonMatches++;
                if (pair.Classification == LinkageClassification.Match) falseMatch++;
                if (pair.Classification == LinkageClassification.GrayZone) grayNonMatch++;
            }
        }

        var estimate = analysis.ErrorRates;
        report.AppendLine(CultureInfo.InvariantCulture, $"| Comparison (pairs, {analysis.PairLinkages.Count}) | unlabeled estimate: false-match {Rate(estimate?.FalseMatchRate)} · false-non-match {Rate(estimate?.FalseNonMatchRate)} · gray-zone {Rate(estimate?.GrayZoneShare)} (caveats: {estimate?.Caveats.ToString() ?? "none computed"}) — labeled: false-match {Rate((double)falseMatch / trueNonMatches)} ({falseMatch}/{trueNonMatches}) · false-non-match {Rate((double)falseNonMatch / trueMatches)} ({falseNonMatch}/{trueMatches}) · gray-zone true matches {grayMatch}, true non-matches {grayNonMatch} |");

        var sensitivity = new[] { -2.0, -1.0, 1.0, 2.0 }
            .Select(shift =>
            {
                var shifted = options with { MatchThreshold = options.MatchThreshold + shift, NonMatchThreshold = options.NonMatchThreshold - shift };
                var rates = LinkagePipeline.Analyze(records, shifted).ErrorRates;
                return string.Create(CultureInfo.InvariantCulture, $"match ≥ {shifted.MatchThreshold:0.#} / non-match ≤ {shifted.NonMatchThreshold:0.#}: FM {Rate(rates?.FalseMatchRate)} FNM {Rate(rates?.FalseNonMatchRate)} gray {Rate(rates?.GrayZoneShare)}");
            });
        report.AppendLine(CultureInfo.InvariantCulture, $"| Threshold sensitivity (unlabeled estimate re-fitted) | {string.Join(" · ", sensitivity)} |");

        long predictedPairs = 0, correctPairs = 0;
        foreach (var cluster in analysis.Clustering.Clusters)
        {
            var ids = cluster.RecordIds;
            for (var i = 0; i < ids.Count; i++)
            {
                for (var j = i + 1; j < ids.Count; j++)
                {
                    predictedPairs++;
                    if (clusterOf[ids[i]] == clusterOf[ids[j]]) correctPairs++;
                }
            }
        }

        var pairPrecision = predictedPairs == 0 ? double.NaN : (double)correctPairs / predictedPairs;
        var pairRecall = (double)correctPairs / trueMatches;
        report.AppendLine(CultureInfo.InvariantCulture, $"| Other metrics (census, not the protocol's unit) | pairwise precision {pairPrecision:0.0000} ({correctPairs}/{predictedPairs}) · pairwise recall {pairRecall:0.0000} ({correctPairs}/{trueMatches}) |");
        report.AppendLine("| Out of scope | blocking loss — no blocking step, all pairs compared |");
    }

    private static string Describe(ClericalReviewEstimate estimate) => string.Create(
        CultureInfo.InvariantCulture,
        $"{estimate.Estimate:0.0000} (SE {estimate.StandardError:0.0000}; normal [{estimate.Normal.Low:0.0000}, {estimate.Normal.High:0.0000}] · bootstrap [{estimate.Bootstrap.Low:0.0000}, {estimate.Bootstrap.High:0.0000}]; n {estimate.SampleSize}; caveats {estimate.Caveats})");

    /// <summary>
    /// Inside the interval, give or take rounding: a stratified mean of scores that are all 1.0 sums
    /// its weights to 0.9999999999999999, and a zero-width interval there would otherwise "miss" a
    /// census of exactly 1.
    /// </summary>
    private static int Covers(ScoreInterval interval, double value) =>
        interval.Low - 1e-12 <= value && value <= interval.High + 1e-12 ? 1 : 0;

    private static string Rate(double? value) => value is { } v ? v.ToString("0.00000", CultureInfo.InvariantCulture) : "n/a";

    private static Dictionary<string, int> ClusterIndex(IReadOnlyList<RecordCluster> truth)
    {
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < truth.Count; i++)
        {
            foreach (var id in truth[i].RecordIds) index[id] = i;
        }

        return index;
    }

    /// <summary>
    /// <c>rec-12-org</c> and <c>rec-12-dup-0</c> are one entity: the label is the record id up to
    /// its suffix. Values carry a leading space after each comma in the source file; a blank value
    /// is a missing one, which <see cref="FieldComparator"/> does not count as disagreement.
    /// </summary>
    internal static (IReadOnlyList<RawRecord> Records, IReadOnlyList<RecordCluster> Truth) Parse(string csv, int entityModulus)
    {
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var header = lines[0].Split(',').Select(h => h.Trim()).ToArray();
        var records = new List<RawRecord>();
        var entities = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var line in lines.Skip(1))
        {
            var values = line.Split(',').Select(v => v.Trim()).ToArray();
            Assert.Equal(header.Length, values.Length);
            var id = values[0];
            var entity = id[..id.IndexOf('-', 4)];
            if (int.Parse(entity[4..], CultureInfo.InvariantCulture) % entityModulus != 0)
            {
                continue;
            }

            var fields = new Dictionary<string, string?>(StringComparer.Ordinal);
            for (var i = 1; i < header.Length; i++)
            {
                fields[header[i]] = values[i].Length == 0 ? null : values[i];
            }

            records.Add(new RawRecord(id, fields));
            if (!entities.TryGetValue(entity, out var members))
            {
                entities[entity] = members = [];
            }

            members.Add(id);
        }

        return (records, entities.Values.Select(m => new RecordCluster(m)).ToList());
    }

    internal static async Task<string> LoadDatasetAsync(Dataset dataset)
    {
        var cacheDirectory = Environment.GetEnvironmentVariable("EYU_BENCHMARK_CACHE") is { Length: > 0 } configured
            ? configured
            : Path.Combine(Path.GetTempPath(), "eyu-benchmarks");
        Directory.CreateDirectory(cacheDirectory);
        var cached = Path.Combine(cacheDirectory, "febrl-" + dataset.File);

        byte[] bytes;
        if (File.Exists(cached))
        {
            bytes = await File.ReadAllBytesAsync(cached, TestContext.Current.CancellationToken);
        }
        else
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            var url = $"https://raw.githubusercontent.com/J535D165/recordlinkage/{MirrorCommit}/recordlinkage/datasets/febrl/{dataset.File}";
            bytes = await http.GetByteArrayAsync(new Uri(url), TestContext.Current.CancellationToken);
        }

        var actual = Convert.ToHexStringLower(SHA256.HashData(bytes));
        Assert.True(actual == dataset.Sha256, $"febrl {dataset.File} hash {actual} does not match the pinned {dataset.Sha256} — refusing to measure on different data.");
        if (!File.Exists(cached))
        {
            await File.WriteAllBytesAsync(cached, bytes, TestContext.Current.CancellationToken);
        }

        return Encoding.UTF8.GetString(bytes);
    }
}
