using Eyu.Core.Linkage;
using Xunit;

namespace Eyu.Core.Tests.Linkage;

public class FellegiSunterEstimatorTests
{
    [Fact]
    public void An_iteration_count_below_one_is_refused_rather_than_reported_as_not_converged()
    {
        var vectors = Enumerable.Range(0, FellegiSunterEstimator.MinimumPairsForEmEstimation)
            .Select(_ => (IReadOnlyDictionary<string, FieldAgreementLevel>)new Dictionary<string, FieldAgreementLevel> { ["name"] = FieldAgreementLevel.Agree })
            .ToList();

        Assert.Throws<ArgumentOutOfRangeException>(() => FellegiSunterEstimator.Estimate(vectors, maxIterations: 0));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(1.0)]
    public void A_match_prior_on_the_boundary_cannot_be_represented(double prior)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FieldLinkageParameters(
            BinaryLevels.None, BinaryLevels.None, prior, EstimationStatus.HeuristicDefault));
    }

    /// <summary>
    /// The E step multiplied one probability per field, so a pair compared on a few hundred fields underflowed both its match and its
    /// non-match likelihood to zero — and a pair that agrees on most of them, a plain match, was scored as a certain non-match, however
    /// many such pairs there were. The step is a ratio of the two, so it is taken in log space, where the width of the record does not matter.
    /// </summary>
    [Fact]
    public void Pairs_compared_on_hundreds_of_fields_are_fitted_by_their_evidence_not_by_underflow()
    {
        const int fields = 800;
        const int pairs = 100;

        // Half the pairs are what duplicates look like (they agree on the first 450 fields and differ on the rest, in a different
        // place each, so no field is constant); the other half are what two different records look like (agreeing on only a few).
        // A pair of the first kind has both likelihoods below the smallest double under the starting parameters.
        var vectors = new List<IReadOnlyDictionary<string, FieldAgreementLevel>>(pairs);
        for (var p = 0; p < pairs; p++)
        {
            var duplicate = p % 2 == 0;
            vectors.Add(Enumerable.Range(0, fields).ToDictionary(
                i => $"f{i}",
                i => (duplicate ? (i + p) % fields < 450 : (i + p) % fields < 60) ? FieldAgreementLevel.Agree : FieldAgreementLevel.Disagree));
        }

        var parameters = FellegiSunterEstimator.Estimate(vectors);

        // Half the pairs are duplicates, and the fit has to say so: with the underflow the duplicates scored zero, and the prior fell to the floor.
        Assert.InRange(parameters.MatchPrior, 0.3, 0.7);
    }

    /// <summary>
    /// A population where two pairs in three share a surname and one pair in a thousand is a duplicate. From the classic start alone EM took «pairs that share the surname
    /// and the state» for its match component: the names that tell people apart were fitted as saying nothing (m = u), the match
    /// prior was the share of such pairs, and no pair could reach the match threshold. That fit explains the pairs worse than the one
    /// with the duplicates in it, which a start from the agreement the pairs themselves show reaches.
    /// </summary>
    [Fact]
    public void A_value_most_of_the_population_shares_is_not_taken_for_the_match_component()
    {
        (string Field, double Match, double NonMatch)[] fields =
            [("given_name", 0.88, 0.004), ("surname", 0.99, 0.67), ("suburb", 0.81, 0.001), ("state", 0.975, 0.23)];
        var vectors = new List<IReadOnlyDictionary<string, FieldAgreementLevel>>();
        for (var pattern = 0; pattern < 1 << fields.Length; pattern++)
        {
            bool Agrees(int f) => (pattern & (1 << f)) != 0;
            double Share(Func<(string Field, double Match, double NonMatch), double> rate) =>
                fields.Select((field, f) => Agrees(f) ? rate(field) : 1 - rate(field)).Aggregate(1.0, (a, b) => a * b);
            var vector = Vector([.. fields.Select((field, f) => (field.Field, Agrees(f) ? FieldAgreementLevel.Agree : FieldAgreementLevel.Disagree))]);
            var count = (int)Math.Round(300 * Share(f => f.Match)) + (int)Math.Round(300_000 * Share(f => f.NonMatch));
            vectors.AddRange(Enumerable.Repeat(vector, count));
        }

        var fitted = FellegiSunterEstimator.Estimate(vectors);

        Assert.InRange(fitted.MatchPrior, 0.0005, 0.002);
        Assert.All(fields, field => Assert.True(
            fitted.MLevelProbabilities[field.Field][^1] > 0.7,
            $"m of {field.Field} is {fitted.MLevelProbabilities[field.Field][^1]:F3}"));
        Assert.InRange(fitted.ULevelProbabilities["surname"][^1], 0.6, 0.72);
        Assert.True(FellegiSunterEstimator.ComputeLogLikelihoodRatio(
            Vector([.. fields.Select(f => (f.Field, FieldAgreementLevel.Agree))]), fitted) > LinkageOptions.Default.MatchThreshold);
    }

    private static IReadOnlyDictionary<string, FieldAgreementLevel> Vector(params (string Field, FieldAgreementLevel Level)[] entries) =>
        entries.ToDictionary(e => e.Field, e => e.Level);

    /// <summary>
    /// A batch whose every pair has the same agreement vector — all copies of one record, or no two records alike — says nothing about
    /// which of its pairs are matches: both mixture components fit it equally, EM settles on m = u, and every pair scores exactly zero. That
    /// is not an estimate, so it is answered as one that could not be made: the heuristic default, as for too few pairs.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Pairs_that_all_look_the_same_cannot_be_fitted_and_get_the_heuristic_default(bool agree)
    {
        var level = agree ? FieldAgreementLevel.Agree : FieldAgreementLevel.Disagree;
        var vectors = Enumerable.Range(0, 2 * FellegiSunterEstimator.MinimumPairsForEmEstimation)
            .Select(_ => Vector(("name", level), ("phone", level)))
            .ToList();

        var parameters = FellegiSunterEstimator.Estimate(vectors);

        Assert.Equal(EstimationStatus.HeuristicDefault, parameters.Status);
        Assert.Equal(FellegiSunterEstimator.HeuristicDefaultMatchPrior, parameters.MatchPrior);
        Assert.NotEqual(0.0, FellegiSunterEstimator.ComputeLogLikelihoodRatio(vectors[0], parameters));
    }

    [Fact]
    public void Below_the_minimum_pair_count_returns_the_heuristic_default_without_running_EM()
    {
        var vectors = new[]
        {
            Vector(("name", FieldAgreementLevel.Agree)),
            Vector(("name", FieldAgreementLevel.Disagree)),
        };

        var parameters = FellegiSunterEstimator.Estimate(vectors);

        Assert.Equal(FellegiSunterEstimator.HeuristicDefaultMAgreeProbability, parameters.MLevelProbabilities["name"][^1]);
        Assert.Equal(FellegiSunterEstimator.HeuristicDefaultUAgreeProbability, parameters.ULevelProbabilities["name"][^1]);
        Assert.Equal(FellegiSunterEstimator.HeuristicDefaultMatchPrior, parameters.MatchPrior);
        Assert.Equal(EstimationStatus.HeuristicDefault, parameters.Status);
    }

    [Fact]
    public void EM_learns_that_a_discriminating_field_agrees_more_under_match_than_non_match_and_reports_convergence()
    {
        // 10 "matchy" pairs (discriminating field mostly agrees, a noisy field is 50/50) and 10
        // "non-matchy" pairs (discriminating field mostly disagrees) -- enough pairs to clear
        // MinimumPairsForEmEstimation and let EM separate the two regimes.
        var vectors = new List<IReadOnlyDictionary<string, FieldAgreementLevel>>();
        for (var i = 0; i < 10; i++)
        {
            vectors.Add(Vector(
                ("discriminating", i % 10 == 0 ? FieldAgreementLevel.Disagree : FieldAgreementLevel.Agree),
                ("noisy", i % 2 == 0 ? FieldAgreementLevel.Agree : FieldAgreementLevel.Disagree)));
        }
        for (var i = 0; i < 10; i++)
        {
            vectors.Add(Vector(
                ("discriminating", i % 10 == 0 ? FieldAgreementLevel.Agree : FieldAgreementLevel.Disagree),
                ("noisy", i % 2 == 0 ? FieldAgreementLevel.Agree : FieldAgreementLevel.Disagree)));
        }

        var parameters = FellegiSunterEstimator.Estimate(vectors, maxIterations: 200);

        Assert.True(parameters.MLevelProbabilities["discriminating"][^1] > parameters.ULevelProbabilities["discriminating"][^1]);
        Assert.Equal(EstimationStatus.Converged, parameters.Status);
    }

    [Fact]
    public void A_maxIterations_cap_too_low_to_converge_is_reported_as_NotConverged()
    {
        // Same 20-vector batch as the convergence test above, but capped at 1 iteration -- the
        // parameters move measurably away from their 0.9/0.1 starting point on the very first
        // M-step, so delta cannot fall below the default tolerance in a single pass.
        var vectors = new List<IReadOnlyDictionary<string, FieldAgreementLevel>>();
        for (var i = 0; i < 10; i++)
        {
            vectors.Add(Vector(
                ("discriminating", i % 10 == 0 ? FieldAgreementLevel.Disagree : FieldAgreementLevel.Agree),
                ("noisy", i % 2 == 0 ? FieldAgreementLevel.Agree : FieldAgreementLevel.Disagree)));
        }
        for (var i = 0; i < 10; i++)
        {
            vectors.Add(Vector(
                ("discriminating", i % 10 == 0 ? FieldAgreementLevel.Agree : FieldAgreementLevel.Disagree),
                ("noisy", i % 2 == 0 ? FieldAgreementLevel.Agree : FieldAgreementLevel.Disagree)));
        }

        var parameters = FellegiSunterEstimator.Estimate(vectors, maxIterations: 1);

        Assert.Equal(EstimationStatus.NotConverged, parameters.Status);
    }

    [Fact]
    public void A_model_whose_match_component_agrees_less_is_relabeled_not_returned_as_is()
    {
        // EM converged the wrong way round: the component it calls "match" agrees on every field
        // less often than the one it calls "non-match". Left alone, every LLR flips sign and Match
        // means NonMatch. The mixture is symmetric, so swapping is the same optimum, correctly named.
        var swapped = new FieldLinkageParameters(
            BinaryLevels.Of(new Dictionary<string, double> { ["name"] = 0.2, ["email"] = 0.1 }),
            BinaryLevels.Of(new Dictionary<string, double> { ["name"] = 0.9, ["email"] = 0.8 }),
            0.3,
            EstimationStatus.Converged);

        var fixedUp = FellegiSunterEstimator.WithMatchComponentFirst(swapped);

        Assert.Equal(0.9, fixedUp.MLevelProbabilities["name"][^1]);
        Assert.Equal(0.2, fixedUp.ULevelProbabilities["name"][^1]);
        Assert.Equal(0.7, fixedUp.MatchPrior, precision: 12);
        Assert.Equal(EstimationStatus.Converged, fixedUp.Status);
        Assert.True(fixedUp.LabelsSwapped);
        Assert.True(FellegiSunterEstimator.ComputeLogLikelihoodRatio(
            Vector(("name", FieldAgreementLevel.Agree), ("email", FieldAgreementLevel.Agree)), fixedUp) > 0);
    }

    [Fact]
    public void A_correctly_labeled_model_is_returned_unchanged()
    {
        var parameters = new FieldLinkageParameters(
            BinaryLevels.Of(new Dictionary<string, double> { ["name"] = 0.9 }),
            BinaryLevels.Of(new Dictionary<string, double> { ["name"] = 0.1 }),
            0.4,
            EstimationStatus.Converged);

        var result = FellegiSunterEstimator.WithMatchComponentFirst(parameters);

        Assert.Same(parameters, result);
        Assert.False(result.LabelsSwapped);
    }

    [Fact]
    public void Relabeling_is_decided_on_the_whole_model_not_on_one_inverted_field()
    {
        // One strongly discriminating field the right way round, one weak field the wrong way
        // round: the model is correctly labeled and the weak field keeps its (negative) weight.
        var parameters = new FieldLinkageParameters(
            BinaryLevels.Of(new Dictionary<string, double> { ["strong"] = 0.95, ["weak"] = 0.4 }),
            BinaryLevels.Of(new Dictionary<string, double> { ["strong"] = 0.05, ["weak"] = 0.5 }),
            0.5,
            EstimationStatus.Converged);

        var result = FellegiSunterEstimator.WithMatchComponentFirst(parameters);

        Assert.Same(parameters, result);
        Assert.True(result.MLevelProbabilities["weak"][^1] < result.ULevelProbabilities["weak"][^1]);
    }

    [Fact]
    public void Estimate_never_returns_a_model_in_which_agreement_is_evidence_against_a_match()
    {
        // Batches shaped to pull EM in different directions: mostly-agreeing, mostly-disagreeing,
        // balanced, and a two-field batch whose fields disagree with each other. Whatever regime EM
        // lands in, the returned model must read agreement as evidence for a match -- the invariant
        // every downstream LLR sign depends on.
        var batches = new List<List<IReadOnlyDictionary<string, FieldAgreementLevel>>>();
        foreach (var agreeShare in new[] { 0.1, 0.3, 0.5, 0.7, 0.9 })
        {
            var batch = new List<IReadOnlyDictionary<string, FieldAgreementLevel>>();
            for (var i = 0; i < 40; i++)
            {
                var agrees = (i % 10) / 10.0 < agreeShare;
                batch.Add(Vector(
                    ("a", agrees ? FieldAgreementLevel.Agree : FieldAgreementLevel.Disagree),
                    ("b", agrees ^ (i % 3 == 0) ? FieldAgreementLevel.Agree : FieldAgreementLevel.Disagree)));
            }
            batches.Add(batch);
        }

        foreach (var batch in batches)
        {
            var parameters = FellegiSunterEstimator.Estimate(batch, maxIterations: 500);
            var allAgree = Vector(("a", FieldAgreementLevel.Agree), ("b", FieldAgreementLevel.Agree));

            Assert.NotEqual(EstimationStatus.HeuristicDefault, parameters.Status);
            Assert.True(FellegiSunterEstimator.ComputeLogLikelihoodRatio(allAgree, parameters) >= 0.0,
                $"agreement must never count against a match (LabelsSwapped={parameters.LabelsSwapped})");
        }
    }

    [Fact]
    public void ComputeLogLikelihoodRatio_is_positive_when_every_field_agrees()
    {
        var parameters = new FieldLinkageParameters(
            MLevelProbabilities: BinaryLevels.Of(new Dictionary<string, double> { ["name"] = 0.9, ["city"] = 0.9 }),
            ULevelProbabilities: BinaryLevels.Of(new Dictionary<string, double> { ["name"] = 0.1, ["city"] = 0.1 }),
            MatchPrior: 0.5,
            Status: EstimationStatus.Converged);
        var vector = Vector(("name", FieldAgreementLevel.Agree), ("city", FieldAgreementLevel.Agree));

        var llr = FellegiSunterEstimator.ComputeLogLikelihoodRatio(vector, parameters);

        Assert.True(llr > 0);
    }

    [Fact]
    public void ComputeLogLikelihoodRatio_is_negative_when_every_field_disagrees()
    {
        var parameters = new FieldLinkageParameters(
            MLevelProbabilities: BinaryLevels.Of(new Dictionary<string, double> { ["name"] = 0.9, ["city"] = 0.9 }),
            ULevelProbabilities: BinaryLevels.Of(new Dictionary<string, double> { ["name"] = 0.1, ["city"] = 0.1 }),
            MatchPrior: 0.5,
            Status: EstimationStatus.Converged);
        var vector = Vector(("name", FieldAgreementLevel.Disagree), ("city", FieldAgreementLevel.Disagree));

        var llr = FellegiSunterEstimator.ComputeLogLikelihoodRatio(vector, parameters);

        Assert.True(llr < 0);
    }

    [Fact]
    public void ComputeLogLikelihoodRatio_ignores_a_field_unseen_during_estimation()
    {
        var parameters = new FieldLinkageParameters(
            MLevelProbabilities: BinaryLevels.Of(new Dictionary<string, double> { ["name"] = 0.9 }),
            ULevelProbabilities: BinaryLevels.Of(new Dictionary<string, double> { ["name"] = 0.1 }),
            MatchPrior: 0.5,
            Status: EstimationStatus.Converged);
        var vector = Vector(("name", FieldAgreementLevel.Agree), ("unseen_field", FieldAgreementLevel.Agree));

        var llr = FellegiSunterEstimator.ComputeLogLikelihoodRatio(vector, parameters);

        Assert.Equal(Math.Log(0.9 / 0.1), llr, precision: 6);
    }

    // A deduplication batch of more than about a hundred records has a true match prior below one
    // percent. Twenty matches among four thousand pairs (0.5%) must come back as roughly that, not
    // as a floor. The agreement rates keep theirs: a value two non-matching pairs in four thousand
    // happen to share still counts as agreeing by chance one time in a hundred, which caps what one
    // coincidental agreement can weigh.
    [Fact]
    public void A_large_batch_estimates_its_own_match_prior_while_agreement_rates_keep_the_evidence_cap()
    {
        var vectors = new List<IReadOnlyDictionary<string, FieldAgreementLevel>>();
        for (var i = 0; i < 20; i++)
        {
            vectors.Add(Vector(("name", FieldAgreementLevel.Agree), ("birth", FieldAgreementLevel.Agree), ("city", FieldAgreementLevel.Agree)));
        }

        for (var i = 0; i < 3980; i++)
        {
            vectors.Add(Vector(
                ("name", FieldAgreementLevel.Disagree),
                ("birth", i < 2 ? FieldAgreementLevel.Agree : FieldAgreementLevel.Disagree),
                ("city", i % 10 == 0 ? FieldAgreementLevel.Agree : FieldAgreementLevel.Disagree)));
        }

        var parameters = FellegiSunterEstimator.Estimate(vectors);

        Assert.Equal(EstimationStatus.Converged, parameters.Status);
        Assert.InRange(parameters.MatchPrior, 0.004, 0.006);
        Assert.Equal(FellegiSunterEstimator.AgreementProbabilityFloor, parameters.ULevelProbabilities["birth"][^1], 12);
        Assert.Equal(FellegiSunterEstimator.AgreementProbabilityCeiling, parameters.MLevelProbabilities["name"][^1], 12);
    }

    // With a handful of pairs the prior's pseudo-count dominates and keeps it well inside (0, 1),
    // as the fixed floor used to, even when every pair agrees on everything.
    [Fact]
    public void A_small_batch_that_agrees_everywhere_still_estimates_strictly_inside_the_unit_interval()
    {
        var vectors = Enumerable.Range(0, FellegiSunterEstimator.MinimumPairsForEmEstimation)
            .Select(_ => Vector(("name", FieldAgreementLevel.Agree)))
            .ToList();

        var parameters = FellegiSunterEstimator.Estimate(vectors);

        Assert.InRange(parameters.MatchPrior, 0.01, 0.99);
        Assert.InRange(parameters.MLevelProbabilities["name"][^1], 0.01, 0.99);
        Assert.InRange(parameters.ULevelProbabilities["name"][^1], 0.01, 0.99);
        Assert.True(double.IsFinite(FellegiSunterEstimator.ComputeLogLikelihoodRatio(vectors[0], parameters)));
    }
}
