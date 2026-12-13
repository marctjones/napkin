using Napkin.Core.Geometry;

namespace Napkin.Core.RulesEngine.Tests;

/// <summary>
/// The sixth bracing result (docs/design/manual-code-values.md §3.5, §6.3, #249): two typed lengths
/// compared exactly, labelled in every string form, never built by the engine, and told apart from
/// napkin's own answers by the recompute's diff. SYNTHETIC TEST DATA - NOT CODE VALUES throughout.
/// </summary>
public class EnteredBracingResultTests
{
    static readonly AdoptedCodeRef Code = new("us-zz-test", 1, "ZZ TEST", "IRC 2099", ReviewStatus.Unreviewed);

    static readonly SourceRef Source = new("zz-synthetic", "ZZ synthetic source", "p. 1", "https://example.invalid/zz", "synthetic printing", new DateOnly(2026, 9, 26), "none");

    static readonly EnteredRow Row = new("Test Code 2099", "Section S-99", "p. 99, row 9", null, "A. Person", new DateOnly(2026, 9, 27), "us-zz-test", ValueList<string>.Empty);

    static BracingResult.Entered Entered(int required, int provided) => new(Length.Inches(required), Length.Inches(provided), Row);

    static readonly EntityId Wall = new(new Guid("00000000-0000-4000-8000-000000000001"));

    static BracingResult.NoData NoData => new(BracingNoDataReason.NoBracingProvisions, Code, "no provisions");

    static BracingResult.OutOfScope OutOfScope
        => new(OutOfScopeReason.SpanExceedsTable, new Citation(Code, "S-1", "r1", "row", CitationLayer.ModelCode, Source, ValueList<FootnoteRef>.Empty, ValueList<BandMatch>.Empty), "beyond");

    static BracingChangeKind Kind(BracingResult was, BracingResult now)
        => Assert.Single(Recompute.DiffBracing([KeyValuePair.Create(Wall, was)], [KeyValuePair.Create(Wall, now)]).Changes).Kind;

    [Fact]
    [Trait("Feature", "ENTR-012")]
    public void The_shortfall_is_derived_and_met_means_provided_at_least_required()
    {
        BracingResult.Entered short6 = Entered(99, 81);
        Assert.False(short6.Meets);
        Assert.Equal(Length.Inches(18), short6.Shortfall);
        Assert.Equal("ENTERED BY HAND — braced 6'-9\" of 8'-3\" required: SHORT by 1'-6\" — " + Row, short6.ToString());

        BracingResult.Entered exact = Entered(99, 99);
        Assert.True(exact.Meets);
        Assert.Equal(Length.Zero, exact.Shortfall);
        Assert.Equal("ENTERED BY HAND — braced 8'-3\" of 8'-3\" required: meets it — " + Row, exact.ToString());

        Assert.True(Entered(0, 0).Meets);
        Assert.StartsWith(EnteredRow.Tag, Entered(99, 120).ToString(), StringComparison.Ordinal);
        Assert.Equal(Entered(99, 81), Entered(99, 81));
        Assert.NotEqual(Entered(99, 81), Entered(99, 82));
    }

    [Fact]
    [Trait("Feature", "ENTR-016")]
    public void A_recompute_tells_an_entered_check_from_napkins_own_answers()
    {
        Assert.Equal(BracingChangeKind.EnteredChanged, Kind(Entered(99, 81), Entered(99, 82)));
        Assert.Equal(BracingChangeKind.EnteredToOutOfScope, Kind(Entered(99, 81), OutOfScope));
        Assert.Equal(BracingChangeKind.EnteredToNoAnswer, Kind(Entered(99, 81), NoData));
        Assert.Equal(BracingChangeKind.EnteredToNoAnswer, Kind(Entered(99, 81), new BracingResult.InputMissing(ValueList.Of("groundSnowLoad"), "S-1", Code, "needs the snow load")));
        Assert.Equal(BracingChangeKind.ToEntered, Kind(NoData, Entered(99, 81)));
        Assert.Equal(BracingChangeKind.ToEntered, Kind(OutOfScope, Entered(99, 81)));
    }

    [Fact]
    [Trait("Feature", "ENTR-016")]
    public void An_entered_check_that_loses_its_answer_or_becomes_out_of_scope_is_reported_where_the_status_line_looks()
    {
        BracingRecomputeReport lost = Recompute.DiffBracing([KeyValuePair.Create(Wall, (BracingResult)Entered(99, 81))], [KeyValuePair.Create(Wall, (BracingResult)NoData)]);
        Assert.Single(lost.NoLongerComputable);
        Assert.Empty(lost.NewlyFlagged);

        BracingRecomputeReport flagged = Recompute.DiffBracing([KeyValuePair.Create(Wall, (BracingResult)Entered(99, 81))], [KeyValuePair.Create(Wall, (BracingResult)OutOfScope)]);
        Assert.Single(flagged.NewlyFlagged);
        Assert.Empty(flagged.NoLongerComputable);

        // The engine alone never builds one: the same request with and without a pack never answers Entered.
        Assert.DoesNotContain(
            Recompute.Bracing(null, [KeyValuePair.Create(Wall, new BracingRequest(new BracedWallLine(Length.Inches(144), Length.Inches(96), ValueList<BracedSegment>.Empty), new SiteInputs(null, null, null, null, null, null, null)))]),
            result => result.Value is BracingResult.Entered);
    }
}
