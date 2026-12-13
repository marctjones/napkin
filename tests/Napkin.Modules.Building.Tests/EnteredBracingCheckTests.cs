using System.Collections.Immutable;

using Napkin.Core.Geometry;
using Napkin.Core.Project;
using Napkin.Core.RulesEngine;

namespace Napkin.Modules.Building.Tests;

/// <summary>
/// A bracing check entered by hand, routed by the bracing check (docs/design/manual-code-values.md
/// §3.5, §5, §6, §13 slice D, #249): consulted only where the adopted pack has no bracing provisions
/// and only while every input it was entered for is exactly the live one; stale, naming what moved,
/// otherwise; superseded by napkin's own provisions; labelled in every string form.
/// </summary>
/// <remarks>
/// <c>Fixtures/entered-bracing.scene.json</c> is SYNTHETIC TEST DATA - NOT CODE VALUES: its check's
/// citation says so, its lengths are 8'-3" required and 6'-9" provided, its site values are 99s and a
/// Z, and it follows the shipped CT pack only because that pack has no bracing provisions — no number
/// in it is, or claims to be, from any code. Every expected string below is worked out by hand from
/// the fixture (a 12'-0" wall, 8'-0" high, with a 3'-0" window leaving two 4'-6" segments), never
/// read back from napkin.
/// </remarks>
public class EnteredBracingCheckTests
{
    static readonly string FixturePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "entered-bracing.scene.json");
    static readonly string RealPacks = Path.Combine(AppContext.BaseDirectory, "RealPacks");
    static readonly string RootOne = Path.Combine(AppContext.BaseDirectory, "CodePacks", "one");
    static readonly string BraceRoot = Path.Combine(AppContext.BaseDirectory, "CodePacks", "brace");

    static readonly CodePacks Ct = CodePacks.Discover([RealPacks]);
    static readonly CodePacks CtAndBrace = CodePacks.Discover([RealPacks, BraceRoot]);
    static readonly CodePacks FrameAndBrace = CodePacks.Discover([RootOne, BraceRoot]);

    static readonly EntityId WallId = new(new Guid("62000000-0000-4000-8000-000000000001"));
    static readonly EntityId WindowId = new(new Guid("62000000-0000-4000-8000-000000000002"));

    const string Provenance = "ENTERED BY HAND — A. Person, 2026-09-27, from SYNTHETIC TEST DATA - NOT CODE VALUES, Test Code 2099, Section S-99, p. 99, row 9. "
                              + "Typed from a copy of the code; not napkin's data, not reviewed by napkin.";

    static Sketch Fixture() => Assert.IsType<Loaded>(SceneReader.ReadFile(FixturePath)).Sketch;

    static Box WallBox(Sketch sketch) => sketch.Find<Box>(WallId)!;

    static Box Window(Sketch sketch) => sketch.Find<Box>(WindowId)!;

    static EnteredBracing Row(Sketch sketch) => WallBox(sketch).EnteredBracing!;

    static Sketch WithWall(Sketch sketch, Func<Box, Box> change) => sketch.WithEntity(change(WallBox(sketch)));

    static Sketch WithRow(Sketch sketch, Func<EnteredBracing, EnteredBracing> change) => WithWall(sketch, wall => wall with { EnteredBracing = change(wall.EnteredBracing!) });

    static WallBracingCheck Check(Sketch sketch, CodePacks? packs = null) => Assert.Single(BracingCheck.Of(sketch, packs ?? Ct));

    [Fact]
    public void The_fixture_loads_at_format_18_and_writes_back_identical()
    {
        string text = File.ReadAllText(FixturePath);
        Assert.Equal(text, SceneWriter.WriteToText(Fixture()));
        Assert.StartsWith("SYNTHETIC TEST DATA - NOT CODE VALUES", Row(Fixture()).Citation.Code, StringComparison.Ordinal);
        Assert.Equal([Length.Inches(54), Length.Inches(54)], Row(Fixture()).For.SegmentLengths);
    }

    [Fact]
    [Trait("Feature", "ENTR-012")]
    public void Where_the_pack_has_no_bracing_provisions_and_nothing_moved_the_check_is_the_entered_check_labelled_in_every_string_form()
    {
        WallBracingCheck check = Check(Fixture());
        BracingResult.Entered entered = Assert.IsType<BracingResult.Entered>(check.Result);
        Assert.Equal(new Length(101376), entered.Required);
        Assert.Equal(new Length(82944), entered.Provided);
        Assert.False(entered.Meets);
        Assert.Equal(new Length(18432), entered.Shortfall);
        Assert.Null(check.Stale);
        Assert.Null(check.Superseded);

        string line = "braced 6'-9\" of 8'-3\" required";
        Assert.Equal($"ENTERED BY HAND — {line}: SHORT by 1'-6\" — {Provenance}", entered.ToString());

        CheckWords words = BracingCheck.Words(check);
        Assert.Equal("ENTERED BY HAND — Braced length 6'-9\" of 8'-3\" required: SHORT by 1'-6\" (Section S-99).", words.Headline);
        Assert.Equal(Provenance, words.Citation);
        Assert.Equal(
            string.Join(
                "\n",
                "Entered for the adopted code: pack us-ct-2022",
                "Entered for the wall's length: 12'-0\"",
                "Entered for the wall's height: 8'-0\"",
                "Entered for the wall's segment lengths: 4'-6\", 4'-6\"",
                "Entered for the ground snow load: 99 psf",
                "Entered for the wind speed: 999 mph",
                "Entered for the seismic design category: Z",
                "Entered for the frost depth: not entered",
                "Entered for the building width: 99'-0\"",
                "Entered for the roof live load: not entered"),
            words.Details);

        Assert.Equal(
            $"ENTERED BY HAND — {line}, SHORT by 1'-6\" (A. Person, SYNTHETIC TEST DATA - NOT CODE VALUES, Test Code 2099 Section S-99 p. 99, row 9; not napkin's data)",
            BracingCheck.Short(entered));
        Assert.All(new[] { entered.ToString(), words.Headline, words.Citation, BracingCheck.Short(entered) }, form => Assert.Contains("ENTERED BY HAND", form, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Feature", "ENTR-012")]
    public void Provided_at_least_required_meets_it_and_the_shortfall_is_zero_and_notes_are_said()
    {
        Sketch sketch = WithRow(Fixture(), row => row with
        {
            Provided = row.Required,
            Citation = row.Citation with { Notes = "counted the panels by hand" },
        });
        BracingResult.Entered entered = Assert.IsType<BracingResult.Entered>(Check(sketch).Result);
        Assert.True(entered.Meets);
        Assert.Equal(Length.Zero, entered.Shortfall);
        CheckWords words = BracingCheck.Words(entered);
        Assert.Equal("ENTERED BY HAND — Braced length 8'-3\" of 8'-3\" required: passes (Section S-99).", words.Headline);
        Assert.EndsWith("\nNotes: counted the panels by hand", words.Details, StringComparison.Ordinal);
        Assert.Contains("meets it", BracingCheck.Short(entered), StringComparison.Ordinal);
    }

    public static TheoryData<string, string[]> Moves() => new()
    {
        // What moves, and the recorded inputs that therefore differ (a longer wall also lengthens its last segment).
        { "wallLength", ["wallLength", "segmentLengths"] },
        { "wallHeight", ["wallHeight"] },
        { "windowMoved", ["segmentLengths"] },
        { "windowAdded", ["segmentLengths"] },
        { "pack", ["pack"] },
        { "groundSnowLoad", ["groundSnowLoad"] },
        { "ultimateWindSpeed", ["ultimateWindSpeed"] },
        { "seismicDesignCategory", ["seismicDesignCategory"] },
        { "frostDepth", ["frostDepth"] },
        { "buildingWidth", ["buildingWidth"] },
        { "roofLiveLoad", ["roofLiveLoad"] },
    };

    [Theory]
    [MemberData(nameof(Moves))]
    [Trait("Feature", "ENTR-013")]
    public void Moving_any_recorded_input_makes_the_check_stale_naming_exactly_what_moved(string what, string[] moved)
    {
        Sketch sketch = Fixture();
        CodePacks packs = Ct;
        switch (what)
        {
            case "wallLength":
                sketch = WithWall(sketch, wall => wall with { Width = Length.Inches(150) });
                break;
            case "wallHeight":
                sketch = WithWall(sketch, wall => wall with { Depth = Length.Inches(108) });
                break;
            case "windowMoved":
                sketch = sketch.WithEntity(Window(sketch) with { Anchor = Window(sketch).Anchor with { X = Window(sketch).Anchor.X + Length.Inches(6) } });
                break;
            case "windowAdded":
                sketch = sketch.WithEntity(Window(sketch) with { Id = new EntityId(new Guid("62000000-0000-4000-8000-000000000009")), Anchor = Window(sketch).Anchor with { X = Length.Inches(6) }, Width = Length.Inches(24), Name = "Window 2" });
                break;
            case "pack":
                sketch = sketch with { Code = new CodeChoice("us-zz-frame", 1, CodeMode.Following, null) };
                packs = FrameAndBrace;
                break;
            case "groundSnowLoad":
                sketch = sketch with { Site = sketch.Site with { GroundSnowLoadPsf = 98 } };
                break;
            case "ultimateWindSpeed":
                sketch = sketch with { Site = sketch.Site with { UltimateWindSpeedMph = 998 } };
                break;
            case "seismicDesignCategory":
                sketch = sketch with { Site = sketch.Site with { SeismicDesignCategory = "Y" } };
                break;
            case "frostDepth":
                sketch = sketch with { Site = sketch.Site with { FrostDepth = Length.Inches(42) } };
                break;
            case "buildingWidth":
                sketch = sketch with { Site = sketch.Site with { BuildingWidth = Length.Feet(98) } };
                break;
            case "roofLiveLoad":
                sketch = sketch with { Site = sketch.Site with { RoofLiveLoadPsf = 99 } };
                break;
        }

        WallBracingCheck check = Check(sketch, packs);
        Assert.Equal(BracingNoDataReason.NoBracingProvisions, Assert.IsType<BracingResult.NoData>(check.Result).Reason);
        StaleBracing stale = Assert.IsType<StaleBracing>(check.Stale);
        Assert.Equal(Row(Fixture()), stale.Row);
        Assert.Equal(moved, stale.Moved.Select(m => m.Input));
        Assert.Null(check.Superseded);
        Assert.Contains("no longer applies", BracingCheck.StaleText(stale), StringComparison.Ordinal);
        Assert.DoesNotContain("braced 6'-9\"", BracingCheck.Words(check).Headline, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Feature", "ENTR-013")]
    public void The_moved_inputs_say_what_they_were_and_what_they_are_now_and_values_are_compared_not_words()
    {
        Sketch wider = WithWall(Fixture(), wall => wall with { Depth = wall.Depth + new Length(1) });
        StaleBracing stale = Assert.IsType<StaleBracing>(Check(wider).Stale);
        MovedInput only = Assert.Single(stale.Moved);
        Assert.Equal("wallHeight", only.Input);
        Assert.Equal("the wall's height moved from 8'-0\" to 8'-0\"", only.ToString());

        Sketch moved = WithWall(Fixture(), wall => wall with { Depth = Length.Inches(108) });
        Assert.Equal(
            "The check ENTERED BY HAND by A. Person on 2026-09-27 no longer applies: the wall's height moved from 8'-0\" to 9'-0\". Enter the check again, or remove it.",
            BracingCheck.StaleText(Check(moved).Stale!));

        Sketch cleared = Fixture() with { Site = Fixture().Site with { SeismicDesignCategory = null } };
        Assert.Equal([new MovedInput("seismicDesignCategory", "Z", "not entered")], Check(cleared).Stale!.Moved);
    }

    [Fact]
    [Trait("Feature", "ENTR-013")]
    public void A_site_length_is_compared_as_a_value_entered_on_both_sides_on_neither_or_on_one()
    {
        // Entered when the check was typed and now, and equal: live. Both entered but different: stale, naming it.
        Sketch both = WithRow(Fixture(), row => row with { For = row.For with { FrostDepth = Length.Inches(36) } }) with { Site = Fixture().Site with { FrostDepth = Length.Inches(36) } };
        Assert.IsType<BracingResult.Entered>(Check(both).Result);
        Sketch deeper = both with { Site = both.Site with { FrostDepth = Length.Inches(42) } };
        Assert.Equal([new MovedInput("frostDepth", "3'-0\"", "3'-6\"")], Check(deeper).Stale!.Moved);

        // Not entered then or now: live. Entered when the check was typed, not entered now: stale.
        Sketch neither = WithRow(Fixture(), row => row with { For = row.For with { BuildingWidth = null } }) with { Site = Fixture().Site with { BuildingWidth = null } };
        Assert.IsType<BracingResult.Entered>(Check(neither).Result);
        Sketch unsaid = Fixture() with { Site = Fixture().Site with { BuildingWidth = null } };
        Assert.Equal([new MovedInput("buildingWidth", "99'-0\"", "not entered")], Check(unsaid).Stale!.Moved);
    }

    [Fact]
    [Trait("Feature", "ENTR-014")]
    public void Under_a_pack_with_bracing_provisions_napkins_own_answer_stands_and_the_check_is_superseded_never_entered()
    {
        Sketch onBrace = Fixture() with { Code = new CodeChoice("us-zz-brace-a", 1, CodeMode.Following, null) };
        WallBracingCheck check = Check(onBrace, CtAndBrace);

        Assert.IsNotType<BracingResult.Entered>(check.Result);
        Assert.IsNotType<BracingResult.NoData>(check.Result);
        Assert.Equal(Row(Fixture()), check.Superseded);
        Assert.Null(check.Stale);
        Assert.Equal(
            "napkin now answers this from its own provisions. The check ENTERED BY HAND by A. Person on 2026-09-27 said braced 6'-9\" of 8'-3\" required; remove it.",
            BracingCheck.SupersededText(check.Superseded!));
        Assert.EndsWith(BracingCheck.SupersededText(check.Superseded!), BracingCheck.Words(check).Headline, StringComparison.Ordinal);

        // The engine alone never answers Entered, whatever pack it is given.
        foreach (CodePacks packs in new[] { Ct, CtAndBrace, FrameAndBrace })
        {
            Assert.IsNotType<BracingResult.Entered>(BracingCheck.For(Fixture(), Check(Fixture()).Line, packs.Resolve(Fixture().Code)));
            Assert.IsNotType<BracingResult.Entered>(BracingCheck.For(onBrace, Check(onBrace, CtAndBrace).Line, packs.Resolve(onBrace.Code)));
        }
    }

    [Fact]
    [Trait("Feature", "ENTR-014")]
    public void With_no_pack_selected_the_check_is_stale_not_entered()
    {
        Sketch none = Fixture() with { Code = null };
        WallBracingCheck check = Check(none);
        Assert.Equal(BracingNoDataReason.NoPackSelected, Assert.IsType<BracingResult.NoData>(check.Result).Reason);
        Assert.Equal("pack", Assert.Single(check.Stale!.Moved).Input);
    }

    [Fact]
    [Trait("Feature", "ENTR-013")]
    [Trait("Feature", "ENTR-014")]
    public void A_stale_or_superseded_sentence_is_a_sentence_of_its_own_after_any_headline()
    {
        // Under CT the No data headline ends in a path, with no full stop, and on its own reads as it always has…
        WallBracingCheck stale = Check(WithWall(Fixture(), wall => wall with { Width = Length.Inches(150) }));
        BracingResult.NoData noData = Assert.IsType<BracingResult.NoData>(stale.Result);
        string plain = $"{noData.Explanation} {CodeCheck.WhereToAddTables}";
        Assert.Equal(plain, BracingCheck.Words(noData).Headline);

        // …so the stale sentence after it gets the full stop between them.
        Assert.Equal($"{plain}. {BracingCheck.StaleText(stale.Stale!)}", BracingCheck.Words(stale).Headline);
        Assert.Contains("docs/rules-engine.md. The check ENTERED BY HAND by A. Person", BracingCheck.Words(stale).Headline, StringComparison.Ordinal);

        // A headline that already ends in a full stop gets no second one: no pack selected…
        WallBracingCheck none = Check(Fixture() with { Code = null });
        string noPack = BracingCheck.Words(none.Result).Headline;
        Assert.EndsWith(".", noPack, StringComparison.Ordinal);
        Assert.Equal($"{noPack} {BracingCheck.StaleText(none.Stale!)}", BracingCheck.Words(none).Headline);

        // …and napkin's own answer, under a pack with bracing provisions.
        WallBracingCheck superseded = Check(Fixture() with { Code = new CodeChoice("us-zz-brace-a", 1, CodeMode.Following, null) }, CtAndBrace);
        string answer = BracingCheck.Words(superseded.Result).Headline;
        Assert.EndsWith(".", answer, StringComparison.Ordinal);
        Assert.Equal($"{answer} {BracingCheck.SupersededText(superseded.Superseded!)}", BracingCheck.Words(superseded).Headline);
    }

    [Fact]
    [Trait("Feature", "ENTR-012")]
    public void The_result_union_is_closed_at_six()
    {
        Type[] members = [.. typeof(BracingResult).GetNestedTypes().Where(t => t.IsSubclassOf(typeof(BracingResult)))];
        Assert.Equal(
            ["Entered", "Fails", "InputMissing", "NoData", "OutOfScope", "Passes"],
            members.Select(t => t.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Feature", "ENTR-015")]
    public void What_the_block_offers_follows_the_routing()
    {
        // No row, no provisions: enter one. A live check: edit or remove. A stale one: enter again or remove. A superseded one: remove.
        Sketch noRow = WithWall(Fixture(), wall => wall with { EnteredBracing = null });
        Assert.Equal(CodeCheck.EnteredOffer.Enter, BracingCheck.OfferFor(Check(noRow)));
        Assert.Equal(CodeCheck.EnteredOffer.EditOrRemove, BracingCheck.OfferFor(Check(Fixture())));
        Assert.Equal(CodeCheck.EnteredOffer.EnterAgainOrRemove, BracingCheck.OfferFor(Check(Fixture() with { Site = Fixture().Site with { GroundSnowLoadPsf = 98 } })));
        Sketch onBrace = Fixture() with { Code = new CodeChoice("us-zz-brace-a", 1, CodeMode.Following, null) };
        Assert.Equal(CodeCheck.EnteredOffer.RemoveOnly, BracingCheck.OfferFor(Check(onBrace, CtAndBrace)));

        // Under napkin's own provisions with no row there is nothing to offer.
        Sketch braceNoRow = WithWall(onBrace, wall => wall with { EnteredBracing = null });
        Assert.Equal(CodeCheck.EnteredOffer.None, BracingCheck.OfferFor(Check(braceNoRow, CtAndBrace)));
    }

    [Fact]
    [Trait("Feature", "ENTR-015")]
    public void A_check_entered_for_the_inputs_napkin_builds_is_live_the_moment_it_is_saved()
    {
        Sketch noRow = WithWall(Fixture(), wall => wall with { EnteredBracing = null });
        WallBracingCheck none = Check(noRow);
        EnteredBracingInputs inputs = Assert.IsType<EnteredBracingInputs>(BracingCheck.EnteredInputs(noRow, none.Line, Ct.Resolve(noRow.Code)));
        Assert.Equal(Row(Fixture()).For, inputs);

        EnteredBracing typed = Row(Fixture()) with { For = inputs };
        Assert.IsType<BracingResult.Entered>(Check(WithWall(noRow, wall => wall with { EnteredBracing = typed })).Result);
        Assert.Null(BracingCheck.EnteredInputs(noRow, none.Line, new CodeResolution(null, "no pack")));
        Assert.Equal(
            "Wall 1, 12'-0\" long, 8'-0\" high · segments 4'-6\", 4'-6\" · ground snow load 99 psf · wind 999 mph · seismic Z · frost depth not entered · building width 99'-0\" · roof live load not entered · under us-ct-2022",
            BracingCheck.ThisWallWords(none.Wall, inputs));

        // A wall with no solid segment (an opening the whole length of it), and no seismic category entered.
        Assert.Equal(
            "Wall 1, 12'-0\" long, 8'-0\" high · segments none · ground snow load 99 psf · wind 999 mph · seismic not entered · frost depth not entered · building width 99'-0\" · roof live load not entered · under us-ct-2022",
            BracingCheck.ThisWallWords(none.Wall, inputs with { SegmentLengths = [], SeismicDesignCategory = null }));
    }

    [Fact]
    [Trait("Feature", "ENTR-016")]
    public void Each_new_change_kind_has_its_sentence_in_the_order_serious_ones_come_first()
    {
        Sketch live = Fixture();
        WallBracingCheck entered = Check(live);
        WallBracingCheck noRow = Check(WithWall(live, wall => wall with { EnteredBracing = null }));
        WallBracingCheck stale = Check(live with { Site = live.Site with { GroundSnowLoadPsf = 98 } });
        Sketch onBrace = live with { Code = new CodeChoice("us-zz-brace-a", 1, CodeMode.Following, null) };
        WallBracingCheck superseded = Check(onBrace, CtAndBrace);
        WallBracingCheck edited = Check(WithRow(live, row => row with { Provided = row.Required }));

        // Entered → napkin's own provisions answer: said, with the flagged kinds first.
        Assert.Equal(
            ["Wall 1's bracing: the check ENTERED BY HAND no longer applies (the ground snow load 99 psf → 98 psf); no data to check it against."],
            BracingCheck.Changes([entered], [stale]));
        Assert.Equal(
            ["Wall 1's bracing: the check ENTERED BY HAND was removed; no data to check it against."],
            BracingCheck.Changes([entered], [noRow]));
        Assert.Equal(
            ["Wall 1's bracing is now entered by hand: " + BracingCheck.Short(entered.Result) + "."],
            BracingCheck.Changes([noRow], [entered]));
        Assert.Equal(
            ["Wall 1's entered bracing check changed: " + BracingCheck.Short(entered.Result) + " → " + BracingCheck.Short(edited.Result) + "."],
            BracingCheck.Changes([entered], [edited]));
        // Napkin's own provisions arrive. At the fixture's 999 mph they say the wall line is beyond them:
        // flagged, and the entered check superseded. "get it engineered" is said once, by Short.
        Assert.IsType<BracingResult.OutOfScope>(superseded.Result);
        BracingRecomputeReport beyond = BracingCheck.Report([entered], [superseded]);
        Assert.Equal(BracingChangeKind.EnteredToOutOfScope, Assert.Single(beyond.Changes).Kind);
        Assert.Single(beyond.NewlyFlagged);
        string beyondSaid = Assert.Single(BracingCheck.Changes([entered], [superseded]));
        Assert.Equal(
            $"Wall 1's bracing is now {BracingCheck.Short(superseded.Result)}. The check ENTERED BY HAND is superseded by napkin's own provisions; remove it.",
            beyondSaid);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(beyondSaid, "get it engineered"));

        // Within them (90 mph), napkin works the line out itself: no method is chosen on either segment, so it is short.
        Sketch inRange = onBrace with { Site = onBrace.Site with { UltimateWindSpeedMph = 90 } };
        WallBracingCheck computed = Check(inRange, CtAndBrace);
        Assert.IsType<BracingResult.Fails>(computed.Result);
        Assert.Equal(Row(Fixture()), computed.Superseded);
        Assert.Equal(BracingChangeKind.EnteredToComputed, Assert.Single(BracingCheck.Report([entered], [computed]).Changes).Kind);
        Assert.Equal(
            [$"Wall 1's bracing is now checked by napkin: {BracingCheck.Short(computed.Result)} — instead of the check ENTERED BY HAND. Remove the entered check."],
            BracingCheck.Changes([entered], [computed]));

        // Napkin's own provisions apply but need a site value that is not entered: still superseded, never "removed".
        Sketch missing = onBrace with { Site = onBrace.Site with { UltimateWindSpeedMph = null } };
        WallBracingCheck lacking = Check(missing, CtAndBrace);
        Assert.IsType<BracingResult.InputMissing>(lacking.Result);
        Assert.Equal(Row(Fixture()), lacking.Superseded);
        Assert.Equal(BracingChangeKind.EnteredToNoAnswer, Assert.Single(BracingCheck.Report([entered], [lacking]).Changes).Kind);
        Assert.Equal(
            [$"Wall 1's bracing is now {BracingCheck.Short(lacking.Result)}. The check ENTERED BY HAND is superseded by napkin's own provisions; remove it."],
            BracingCheck.Changes([entered], [lacking]));

        // Flagged and lost counts reach the status line.
        Assert.Contains(
            BracingCheck.Report([entered], [stale]).NoLongerComputable,
            change => change.Kind == BracingChangeKind.EnteredToNoAnswer);
    }

    [Fact]
    [Trait("Feature", "ENTR-016")]
    public void An_entered_checks_kinds_are_ranked_beside_their_twins()
    {
        BracingChangeKind[] order = [.. Enum.GetValues<BracingChangeKind>()];
        Assert.True(Array.IndexOf(order, BracingChangeKind.EnteredToOutOfScope) < Array.IndexOf(order, BracingChangeKind.ToNoAnswer));
        Assert.True(Array.IndexOf(order, BracingChangeKind.EnteredToNoAnswer) < Array.IndexOf(order, BracingChangeKind.FailChanged));
        Assert.True(Array.IndexOf(order, BracingChangeKind.ToEntered) < Array.IndexOf(order, BracingChangeKind.CitationOnly));
        Assert.Equal(5, order.Count(kind => kind.ToString().Contains("Entered", StringComparison.Ordinal)));
    }
}
