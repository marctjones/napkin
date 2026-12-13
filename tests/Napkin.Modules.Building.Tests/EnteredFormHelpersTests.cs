using Napkin.Core.Geometry;
using Napkin.Core.Project;
using Napkin.Core.RulesEngine;

namespace Napkin.Modules.Building.Tests;

/// <summary>
/// What the Code check block offers about an entered row, and the inputs a row typed now is entered
/// for (docs/design/manual-code-values.md §5.1, §6.1, §13 slice B, #247): the Avalonia-free half of
/// the entry window, so its routing is tested here and not only through the GUI.
/// </summary>
/// <remarks>
/// <c>Fixtures/entered-header.scene.json</c> is SYNTHETIC TEST DATA - NOT CODE VALUES (see
/// <see cref="EnteredHeaderCheckTests"/>); every expectation below is worked out by hand from it.
/// </remarks>
public class EnteredFormHelpersTests
{
    static readonly string FixturePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "entered-header.scene.json");
    static readonly string RealPacks = Path.Combine(AppContext.BaseDirectory, "RealPacks");
    static readonly string RootOne = Path.Combine(AppContext.BaseDirectory, "CodePacks", "one");
    static readonly string BraceRoot = Path.Combine(AppContext.BaseDirectory, "CodePacks", "brace");

    static readonly CodePacks Ct = CodePacks.Discover([RealPacks]);
    static readonly CodePacks FrameAndBrace = CodePacks.Discover([RootOne, BraceRoot]);

    static readonly EntityId WallId = new(new Guid("62000000-0000-4000-8000-000000000001"));
    static readonly EntityId WindowId = new(new Guid("62000000-0000-4000-8000-000000000002"));

    static Sketch Fixture() => Assert.IsType<Loaded>(SceneReader.ReadFile(FixturePath)).Sketch;

    static Sketch WithoutRow(Sketch sketch) => sketch.WithEntity(sketch.Find<Box>(WindowId)! with { EnteredHeader = null });

    static Sketch WithWall(Sketch sketch, Func<WallInputs, WallInputs> change)
    {
        Box wall = sketch.Find<Box>(WallId)!;
        return sketch.WithEntity(wall with { WallInputs = change(wall.WallInputs!) });
    }

    static OpeningCheck Check(Sketch sketch, CodePacks? packs = null) => Assert.Single(CodeCheck.Of(sketch, packs ?? Ct));

    static Opening WindowIn(Sketch sketch) => Opening.Find(sketch, WindowId)!;

    [Fact]
    [Trait("Feature", "ENTR-009")]
    public void A_live_row_offers_edit_and_remove()
    {
        Assert.Equal(CodeCheck.EnteredOffer.EditOrRemove, CodeCheck.OfferFor(Check(Fixture())));
    }

    [Fact]
    [Trait("Feature", "ENTR-009")]
    public void A_stale_row_offers_to_enter_it_again_or_remove_it()
    {
        Sketch widened = Fixture().WithEntity(Fixture().Find<Box>(WindowId)! with { Width = Length.Inches(42) });
        OpeningCheck check = Check(widened);
        Assert.NotNull(check.Stale);
        Assert.Equal(CodeCheck.EnteredOffer.EnterAgainOrRemove, CodeCheck.OfferFor(check));
    }

    [Fact]
    [Trait("Feature", "ENTR-009")]
    public void No_row_under_no_table_with_a_pack_chosen_and_side_and_bearing_said_offers_the_entry_and_nothing_else_does()
    {
        Sketch bare = WithoutRow(Fixture());
        OpeningCheck noData = Check(bare);
        Assert.Equal(new HeaderResult.NoData(NoDataReason.NoTableForWallKind, null, WallKind.ExteriorBearing, string.Empty).Reason, Assert.IsType<HeaderResult.NoData>(noData.Result).Reason);
        Assert.Equal(CodeCheck.EnteredOffer.Enter, CodeCheck.OfferFor(noData));

        // No code adopted: nothing to enter a row under (§5.1).
        Assert.Equal(CodeCheck.EnteredOffer.None, CodeCheck.OfferFor(Check(bare with { Code = null })));

        // Side or bearing unsaid: say them first.
        Assert.Equal(CodeCheck.EnteredOffer.None, CodeCheck.OfferFor(Check(WithWall(bare, wall => wall with { Side = null }))));
        Assert.Equal(CodeCheck.EnteredOffer.None, CodeCheck.OfferFor(Check(WithWall(bare, wall => wall with { Bearing = null }))));

        // A wall marked not bearing is not code-checked at all.
        Assert.Equal(CodeCheck.EnteredOffer.None, CodeCheck.OfferFor(Check(WithWall(bare, wall => wall with { Bearing = false }))));
    }

    [Fact]
    [Trait("Feature", "ENTR-009")]
    public void A_row_that_napkins_own_table_superseded_or_that_a_not_bearing_wall_ignores_can_only_be_removed()
    {
        Sketch sketch = WithWall(Fixture(), wall => wall with { Supports = "zz-roof" });
        sketch = sketch.WithEntity(sketch.Find<Box>(WindowId)! with { Width = Length.Inches(36) });
        sketch = sketch with
        {
            Code = new CodeChoice("us-zz-frame", 1, CodeMode.Locked, new DateOnly(2026, 9, 25)),
            Site = sketch.Site with { GroundSnowLoadPsf = 30 },
        };
        OpeningCheck superseded = Check(sketch, FrameAndBrace);
        Assert.NotNull(superseded.Superseded);
        Assert.Equal(CodeCheck.EnteredOffer.RemoveOnly, CodeCheck.OfferFor(superseded));

        OpeningCheck ignored = Check(WithWall(Fixture(), wall => wall with { Bearing = false }));
        Assert.Null(ignored.Result);
        Assert.Equal(CodeCheck.EnteredOffer.RemoveOnly, CodeCheck.OfferFor(ignored));
    }

    [Fact]
    [Trait("Feature", "ENTR-009")]
    public void A_row_entered_for_the_inputs_napkin_builds_is_live_the_moment_it_is_saved()
    {
        Sketch bare = WithoutRow(Fixture());
        CodeResolution code = Ct.Resolve(bare.Code);
        EnteredHeaderInputs inputs = CodeCheck.EnteredInputs(bare, WindowIn(bare), code, "  synthetic-roof  ")!;

        Assert.Equal("us-ct-2022", inputs.Pack);
        Assert.Equal(WallSide.Exterior, inputs.Side);
        Assert.Equal("synthetic-roof", inputs.Supports);
        Assert.Equal(WindowIn(bare).Width, inputs.Span);
        Assert.Equal((99, 999, "Z"), (inputs.GroundSnowLoadPsf, inputs.UltimateWindSpeedMph, inputs.SeismicDesignCategory));
        Assert.Equal((null, Length.Inches(1188), null), (inputs.FrostDepth, inputs.BuildingWidth, inputs.RoofLiveLoadPsf));

        EnteredHeader row = new(
            2, "2x10", 1, 2, new EnteredCitation("SYNTHETIC TEST DATA - NOT CODE VALUES, Test Code 2099", "Table T-99", "p. 99, row 9", null), "A. Person", new DateOnly(2026, 9, 27), inputs);
        Sketch saved = bare.WithEntity(bare.Find<Box>(WindowId)! with { EnteredHeader = row });
        // The wall must say the same supports, as the form writes it with the row.
        saved = WithWall(saved, wall => wall with { Supports = inputs.Supports });
        OpeningCheck check = Check(saved);
        Assert.IsType<HeaderResult.Entered>(check.Result);
        Assert.Null(check.Stale);
    }

    [Fact]
    [Trait("Feature", "ENTR-009")]
    public void There_are_no_inputs_to_enter_a_row_for_without_a_code_or_a_said_side()
    {
        Sketch bare = WithoutRow(Fixture());
        Assert.Null(CodeCheck.EnteredInputs(bare with { Code = null }, WindowIn(bare), Ct.Resolve(null), "x"));
        Sketch unsaid = WithWall(bare, wall => wall with { Side = null });
        Assert.Null(CodeCheck.EnteredInputs(unsaid, WindowIn(unsaid), Ct.Resolve(unsaid.Code), "x"));
        Assert.Throws<ArgumentNullException>(() => CodeCheck.OfferFor(null!));
        Assert.Throws<ArgumentNullException>(() => CodeCheck.EnteredInputs(null!, WindowIn(bare), Ct.Resolve(bare.Code), "x"));
        Assert.Throws<ArgumentNullException>(() => CodeCheck.EnteredInputs(bare, null!, Ct.Resolve(bare.Code), "x"));
        Assert.Throws<ArgumentNullException>(() => CodeCheck.EnteredInputs(bare, WindowIn(bare), null!, "x"));
    }

    [Fact]
    [Trait("Feature", "ENTR-009")]
    public void The_this_opening_text_names_the_wall_the_span_the_six_site_values_and_the_pack()
    {
        Sketch bare = WithoutRow(Fixture());
        EnteredHeaderInputs inputs = CodeCheck.EnteredInputs(bare, WindowIn(bare), Ct.Resolve(bare.Code), "synthetic-roof")!;
        Assert.Equal(
            "Wall 1, exterior, bearing · header span 3'-0\" · ground snow load 99 psf · wind 999 mph · seismic Z · frost depth not entered"
            + " · building width 99'-0\" · roof live load not entered · under us-ct-2022",
            CodeCheck.ThisOpeningWords(WindowIn(bare), inputs));
        Assert.Contains(" · seismic not entered · ", CodeCheck.ThisOpeningWords(WindowIn(bare), inputs with { SeismicDesignCategory = null }), StringComparison.Ordinal);
        // A wall that has not been told it is bearing says so; one with no inputs at all has no side, so no form.
        Sketch notBearing = WithWall(bare, wall => wall with { Bearing = null });
        Assert.StartsWith("Wall 1, exterior, bearing not said · ", CodeCheck.ThisOpeningWords(WindowIn(notBearing), inputs), StringComparison.Ordinal);
        Sketch notBearingWall = WithWall(bare, wall => wall with { Bearing = false });
        Assert.StartsWith("Wall 1, exterior, bearing not said · ", CodeCheck.ThisOpeningWords(WindowIn(notBearingWall), inputs), StringComparison.Ordinal);
        Sketch noInputs = bare.WithEntity(bare.Find<Box>(WallId)! with { WallInputs = null });
        Assert.Null(CodeCheck.EnteredInputs(noInputs, WindowIn(noInputs), Ct.Resolve(noInputs.Code), "x"));
        Assert.StartsWith("Wall 1, exterior, bearing not said · ", CodeCheck.ThisOpeningWords(WindowIn(noInputs), inputs), StringComparison.Ordinal);
        Assert.Throws<ArgumentNullException>(() => CodeCheck.ThisOpeningWords(null!, inputs));
        Assert.Throws<ArgumentNullException>(() => CodeCheck.ThisOpeningWords(WindowIn(bare), null!));
    }

    [Fact]
    [Trait("Feature", "ENTR-010")]
    public void The_form_shows_the_packs_pending_amendment_for_the_table_typed_verbatim_and_nothing_for_another_table()
    {
        LoadedPack pack = Ct.Loaded.Single(candidate => candidate.Manifest.Id == "us-ct-2022");
        PendingAmendment amendment = pack.Pending.First();

        // Worked from the pack's own record, never from a literal: the text is whatever the pack carries.
        string expected = $"{pack.Code.ShortName} amends Table {amendment.Table} footnote {amendment.FootnoteId} ({amendment.Source.Location}): {amendment.Text}";
        Assert.Contains(expected, CodeCheck.PendingAmendmentLines(pack, $"table {amendment.Table.ToLowerInvariant()}, as printed"));
        Assert.Empty(CodeCheck.PendingAmendmentLines(pack, "Table T-99"));
        Assert.Empty(CodeCheck.PendingAmendmentLines(pack, string.Empty));
        Assert.Throws<ArgumentNullException>(() => CodeCheck.PendingAmendmentLines(null!, "x"));
        Assert.Throws<ArgumentNullException>(() => CodeCheck.PendingAmendmentLines(pack, null!));
        Assert.Equal("CT 2022", pack.Code.ShortName);
        Assert.Contains("ENTERED BY HAND", CodeCheck.EnteredFormIntro, StringComparison.Ordinal);
        Assert.Contains("Wall 1", CodeCheck.EnteredFormSupportsNote("Wall 1"), StringComparison.Ordinal);
    }
}
