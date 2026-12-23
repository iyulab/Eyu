using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Eyu.Core.Inference;
using Eyu.Core.Judgment;
using Eyu.Core.Linkage;
using Eyu.Core.Records;
using Eyu.Core.Tests.Quality;
using Xunit;

namespace Eyu.Core.Tests.Live.Llm;

/// <summary>
/// The other half of <c>DeepMatcherLinkageMeasurement</c>: what the pre-filter and the model reach together on
/// the labeled test pairs of an entity-matching benchmark, read as the field reads it — pair-level F1.
/// Each test pair is one call of two records, scored with parameters fitted once on every candidate pair's
/// comparison vector (labels ignored), and counts as a match when the answer has an entity both records denote.
/// The pair is asked with the pre-filter's evidence and, in a second arm, with none: the first gives the pipeline
/// (the pre-filter's own answer where it is sure, the model's in the gray zone), the second the model alone.
/// <para>
/// <c>EYU_DEEPMATCHER_ROOT</c> and <c>EYU_DEEPMATCHER_DATASETS</c> as in the pre-filter measurement;
/// <c>EYU_DEEPMATCHER_OUT</c> names the output directory and is required. It receives ids, answers and labels only, never a
/// record. <c>EYU_DEEPMATCHER_TAKE</c> reads the first pairs of each test split only, and the report says so;
/// <c>EYU_DEEPMATCHER_SKIP</c> leaves that many out first, to finish a run that was cut.
/// <c>EYU_LLM_CONCURRENCY</c> (default 8) is how many calls run at once.
/// </para>
/// </summary>
public class DeepMatcherModelMeasurement(ITestOutputHelper output)
{
    private static readonly string[] Datasets = ["Textual/Abt-Buy", "Structured/Walmart-Amazon", "Structured/Amazon-Google"];

    private static readonly LinkageOptions Fitted = LinkageOptions.Default with { Comparison = FieldComparison.TokenJaccard(0.5) };

    // Every pair goes to the model, whatever its ratio — the pre-filter's own answer is applied when scoring, from the same ratio.
    private static readonly LinkageOptions AskAlways = Fitted with { MatchThreshold = double.MaxValue, NonMatchThreshold = double.MinValue };

    [Fact]
    public async Task Measure_the_pre_filter_and_the_model_together()
    {
        var root = Environment.GetEnvironmentVariable("EYU_DEEPMATCHER_ROOT");
        var outDirectory = Environment.GetEnvironmentVariable("EYU_DEEPMATCHER_OUT");
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(outDirectory))
        {
            Assert.Skip("EYU_DEEPMATCHER_ROOT and EYU_DEEPMATCHER_OUT are both needed.");
        }

        var cancellation = TestContext.Current.CancellationToken;
        var selected = Environment.GetEnvironmentVariable("EYU_DEEPMATCHER_DATASETS") is { Length: > 0 } names
            ? names.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            : Datasets;
        var take = int.TryParse(Environment.GetEnvironmentVariable("EYU_DEEPMATCHER_TAKE"), out var t) && t > 0 ? t : int.MaxValue;
        var skip = int.TryParse(Environment.GetEnvironmentVariable("EYU_DEEPMATCHER_SKIP"), out var k) && k > 0 ? k : 0;
        var concurrency = int.TryParse(Environment.GetEnvironmentVariable("EYU_LLM_CONCURRENCY"), out var c) && c > 0 ? c : 8;
        var manifest = File.ReadLines(Path.Combine(root, "SHA256SUMS"))
            .Where(line => line.Length > 66)
            .ToDictionary(line => line[66..].Trim().Replace('\\', '/'), line => line[..64], StringComparer.Ordinal);
        Directory.CreateDirectory(outDirectory);

        var (httpClient, modelClient) = EyuLlmLiveClient.Create();
        using var _ = httpClient;
        var client = new RetryingModelClient(modelClient, retries: 3, delay: TimeSpan.FromSeconds(10), onRetry: _ => { });
        var report = new StringBuilder()
            .AppendLine("# Entity matching — pre-filter and model together (pair-level, test split)")
            .AppendLine()
            .AppendLine(CultureInfo.InvariantCulture, $"Model `{Environment.GetEnvironmentVariable("EYU_LLM_MODEL")}`, extra body `{Environment.GetEnvironmentVariable("EYU_LLM_EXTRA_BODY")}`. Pre-filter: token Jaccard ≥ 0.50, fitted without labels on every candidate pair. Prompt fingerprints {SinglePassOntologyProposer.PromptFingerprint} · linkage hints {SinglePassOntologyProposer.LinkageHintsPromptFingerprint}.")
            .AppendLine("A call that failed after its retries counts as no match.")
            .AppendLine()
            .AppendLine("| dataset | test pairs (matches) | gray share | pre-filter alone P / R / F1 | pre-filter + model P / R / F1 | model on every pair, with the evidence | model alone, no evidence | gray right F1 | failed calls | time |")
            .AppendLine("|---|---|---|---|---|---|---|---|---|---|");

        foreach (var dataset in selected)
        {
            var directory = $"exp/{dataset}/exp_data";
            var left = Table(await ReadVerifiedAsync(manifest, root, $"{directory}/tableA.csv", cancellation), "A");
            var right = Table(await ReadVerifiedAsync(manifest, root, $"{directory}/tableB.csv", cancellation), "B");
            var pairs = new List<(bool Test, RawRecord A, RawRecord B, bool Match)>();
            foreach (var split in (string[])["train", "valid", "test"])
            {
                pairs.AddRange(Rfc4180.ReadRecords(await ReadVerifiedAsync(manifest, root, $"{directory}/{split}.csv", cancellation))
                    .Select(row => (split == "test", left[row["ltable_id"]], right[row["rtable_id"]], row["label"] == "1")));
            }

            var parameters = FellegiSunterEstimator.Estimate(
                [.. pairs.Select(p => FieldComparator.Compare(p.A, p.B, Fitted))], Fitted.MaxIterations, Fitted.ConvergenceTolerance);
            var withEvidence = new SinglePassOntologyProposer(client, AskAlways, parameters);
            var without = new SinglePassOntologyProposer(client, AskAlways, FieldLinkageParameters.FromNonMatchAgreement(new Dictionary<string, IReadOnlyList<double>>(), 0.9, 0.5));

            var test = pairs.Where(p => p.Test).Skip(skip).Take(take).ToList();
            var results = new (ScoredPair Scored, bool? Evidence, bool? Alone)[test.Count];
            var failures = new ConcurrentBag<string>();
            var clock = Stopwatch.StartNew();
            await Parallel.ForEachAsync(Enumerable.Range(0, test.Count), new ParallelOptions { MaxDegreeOfParallelism = concurrency, CancellationToken = cancellation }, async (i, token) =>
            {
                var (_, a, b, match) = test[i];
                var ratio = FellegiSunterEstimator.ComputeLogLikelihoodRatio(FieldComparator.Compare(a, b, Fitted), parameters);
                var scored = new ScoredPair(LinkageClassifier.Classify(ratio, Fitted.MatchThreshold, Fitted.NonMatchThreshold), ratio, match);
                results[i] = (scored, await AskAsync(withEvidence, a, b, failures, token), await AskAsync(without, a, b, failures, token));
            });
            clock.Stop();

            var file = Path.Combine(outDirectory, dataset.Replace('/', '-'));
            await File.WriteAllLinesAsync(file + ".csv", results
                .Select((r, i) => string.Create(CultureInfo.InvariantCulture, $"{test[i].A.Id},{test[i].B.Id},{r.Scored.Classification},{r.Scored.LogLikelihoodRatio:0.###},{r.Evidence},{r.Alone},{r.Scored.IsMatch}"))
                .Prepend("a,b,pre_filter,ratio,model_with_evidence,model_alone,label"), cancellation);
            await File.WriteAllLinesAsync(file + ".failures.txt", failures, cancellation);

            var scoredPairs = results.Select(r => r.Scored).ToList();
            var together = CandidatePairScoring.Adjudicated(scoredPairs, i => results[i].Evidence ?? false);
            var everyPair = CandidatePairScoring.Answered(scoredPairs, i => results[i].Evidence ?? false);
            var alone = CandidatePairScoring.Answered(scoredPairs, i => results[i].Alone ?? false);
            report.AppendLine(CultureInfo.InvariantCulture,
                $"| {dataset}{(take < int.MaxValue || skip > 0 ? $" ({test.Count} from {skip + 1})" : "")} | {test.Count} ({test.Count(p => p.Match)}) | {CandidatePairScoring.GrayShare(scoredPairs):0.00} | {Read(CandidatePairScoring.PreFilterAlone(scoredPairs))} | {Read(together)} | {Read(everyPair)} | {Read(alone)} | {CandidatePairScoring.GrayAdjudicatedCorrectly(scoredPairs).F1:0.000} | {failures.Count} | {clock.Elapsed.TotalMinutes:0.0} min |");
            await File.WriteAllTextAsync(Path.Combine(outDirectory, "report.md"), report.ToString(), cancellation);
        }

        output.WriteLine(report.ToString());
    }

    private static string Read(PairCounts counts) =>
        string.Create(CultureInfo.InvariantCulture, $"{counts.Precision:0.000} / {counts.Recall:0.000} / **{counts.F1:0.000}**");

    /// <summary>Whether the answer has one entity both records denote; null when the call failed.</summary>
    private static async Task<bool?> AskAsync(SinglePassOntologyProposer proposer, RawRecord a, RawRecord b, ConcurrentBag<string> failures, CancellationToken cancellation)
    {
        try
        {
            var proposal = await proposer.ProposeAsync([], [a, b], cancellation);
            return proposal.Entities.Any(e => e.DenotedBy.Contains(a.Id) && e.DenotedBy.Contains(b.Id));
        }
        catch (Exception ex) when (!cancellation.IsCancellationRequested)
        {
            failures.Add($"{a.Id} {b.Id}: {ex.GetType().Name}");
            return null;
        }
    }

    private static Dictionary<string, RawRecord> Table(string text, string side) =>
        Rfc4180.ReadRecords(text).ToDictionary(
            row => row["id"],
            row => new RawRecord($"{side}:{row["id"]}", row.Where(f => f.Key != "id").ToDictionary(f => f.Key, f => (string?)f.Value, StringComparer.Ordinal)),
            StringComparer.Ordinal);

    private static async Task<string> ReadVerifiedAsync(Dictionary<string, string> manifest, string root, string relative, CancellationToken cancellation)
    {
        Assert.True(manifest.TryGetValue(relative, out var expected), $"{relative} is not in SHA256SUMS.");
        var bytes = await File.ReadAllBytesAsync(Path.Combine(root, relative), cancellation);
        Assert.True(string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), expected, StringComparison.OrdinalIgnoreCase), $"{relative} does not match SHA256SUMS — the data changed.");
        return Encoding.UTF8.GetString(bytes);
    }
}
