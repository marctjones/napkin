using System.Collections.Immutable;

using Napkin.Core.Geometry;

namespace Napkin.Core.Geometry.Tests;

/// <summary>
/// A bracing check entered by hand (docs/design/manual-code-values.md §3.5, §7.1, #249): part of its
/// box's value, set, edited and removed by one request each, never on a deck or roof, and refused by
/// the same rules the loader uses. Every value is synthetic.
/// </summary>
public class EnteredBracingTests
{
    static readonly IGeometryUpdater Updater = DirectUpdater.Instance;

    internal static EnteredBracing Row() => new(
        Length.Inches(99),
        Length.Inches(81),
        new EnteredCitation("SYNTHETIC TEST DATA - NOT CODE VALUES", "Section S-99", "p. 99, row 9", null),
        "A. Person",
        new DateOnly(2026, 9, 27),
        new EnteredBracingInputs("us-zz-test", Length.Inches(144), Length.Inches(96), [Length.Inches(54), Length.Inches(54)], 99, null, null, null, null, null));

    static Box Plain() => new(new EntityId(new Guid("00000000-0000-4000-8000-000000000001")), LayerId.Default, Point3.Origin, Length.Inches(144), Length.Inches(4), Length.Inches(96), BoxFace.Top, Angle.Zero);

    [Fact]
    public void A_boxs_entered_bracing_is_part_of_its_value_segment_lengths_included()
    {
        Box plain = Plain();
        Box entered = plain with { EnteredBracing = Row() };
        Assert.NotEqual(plain, entered);
        Assert.NotEqual(plain.GetHashCode(), entered.GetHashCode());
        Assert.Equal(entered, plain with { EnteredBracing = Row() });
        Assert.Equal(entered.GetHashCode(), (plain with { EnteredBracing = Row() }).GetHashCode());
        Assert.NotEqual(entered, plain with { EnteredBracing = Row() with { Provided = Length.Inches(82) } });

        // The segment lengths are compared as a sequence of values, not as a reference to an array.
        EnteredBracing other = Row() with { For = Row().For with { SegmentLengths = [Length.Inches(54), Length.Inches(55)] } };
        Assert.NotEqual(entered, plain with { EnteredBracing = other });
        Assert.Equal(Row().For, Row().For with { SegmentLengths = ImmutableArray.Create(Length.Inches(54), Length.Inches(54)) });
        Assert.Equal(Row().For.GetHashCode(), (Row().For with { SegmentLengths = [Length.Inches(54), Length.Inches(54)] }).GetHashCode());

        // Default is empty whichever way it arrives, so equality and hashing never meet a default array.
        EnteredBracingInputs viaWith = Row().For with { SegmentLengths = default };
        EnteredBracingInputs viaNew = new("us-zz-test", Length.Inches(144), Length.Inches(96), default, 99, null, null, null, null, null);
        Assert.Empty(viaWith.SegmentLengths);
        Assert.Equal(viaWith with { }, viaWith);
        Assert.Equal(viaNew, viaWith);
        Assert.Equal(viaNew.GetHashCode(), viaWith.GetHashCode());
    }

    [Fact]
    public void A_check_is_set_edited_and_removed_one_request_each_and_leaves_the_walls_other_inputs_alone()
    {
        SketchBuilder builder = new();
        EntityId wall = builder.AddBox(0, 0, 144, 4);
        Sketch withInputs = builder.Sketch.WithEntity(builder.BoxOf(wall) with { WallInputs = new WallInputs("roof", null) { Side = WallSide.Exterior } });

        Solved set = Assert.IsType<Solved>(Updater.Apply(withInputs, new SetEnteredBracing(wall, Row())));
        Assert.Equal(Row(), set.Sketch.Find<Box>(wall)!.EnteredBracing);
        Assert.Equal([wall], set.Changes.Modified);

        EnteredBracing edited = Row() with { Provided = Length.Inches(100) };
        Solved edit = Assert.IsType<Solved>(Updater.Apply(set.Sketch, new SetEnteredBracing(wall, edited)));
        Assert.Equal(edited, edit.Sketch.Find<Box>(wall)!.EnteredBracing);

        // The row is its own property: rewriting the wall's inputs, even to nothing, never drops it.
        Solved rewritten = Assert.IsType<Solved>(Updater.Apply(edit.Sketch, new SetWallInputs(wall, new WallInputs("floor", null))));
        Assert.Equal(edited, rewritten.Sketch.Find<Box>(wall)!.EnteredBracing);
        Solved cleared = Assert.IsType<Solved>(Updater.Apply(rewritten.Sketch, new SetWallInputs(wall, null)));
        Assert.Equal(edited, cleared.Sketch.Find<Box>(wall)!.EnteredBracing);

        Solved removed = Assert.IsType<Solved>(Updater.Apply(cleared.Sketch, new SetEnteredBracing(wall, null)));
        Assert.Null(removed.Sketch.Find<Box>(wall)!.EnteredBracing);
        Assert.Equal(builder.BoxOf(wall), removed.Sketch.Find<Box>(wall));
    }

    [Fact]
    public void A_check_is_refused_on_a_deck_a_roof_on_no_box_and_when_the_rules_refuse_it()
    {
        SketchBuilder builder = new();
        EntityId wall = builder.AddBox(0, 0, 144, 4);

        Sketch deck = builder.Sketch.WithEntity(builder.BoxOf(wall) with { Deck = new DeckInputs(JoistDirection.Out, Length.Inches(16), "2x8", new BeamSpec(2, "2x10"), "6x6", 3, Length.Zero, "5/4x6", new Length(128), false, null, null, null, null, null) });
        Assert.Equal(RejectionReason.DanglingReference, Assert.IsType<Rejected>(Updater.Apply(deck, new SetEnteredBracing(wall, Row()))).Reason);
        Assert.Equal(RejectionReason.UnknownEntity, Assert.IsType<Rejected>(Updater.Apply(builder.Sketch, new SetEnteredBracing(EntityId.New(), Row()))).Reason);
        EntityId node = builder.AddNode(0, 0);
        Assert.Equal(RejectionReason.DanglingReference, Assert.IsType<Rejected>(Updater.Apply(builder.Sketch, new SetEnteredBracing(node, Row()))).Reason);
        Assert.Equal(RejectionReason.NonPositiveSize, Assert.IsType<Rejected>(Updater.Apply(builder.Sketch, new SetEnteredBracing(wall, Row() with { Required = new Length(-1) }))).Reason);

        // What the file refuses, the updater refuses: a box that is an opening (said by its fill or by its
        // header row) or a room is not also a wall, so it has no bracing check.
        Box box = builder.BoxOf(wall);
        foreach (Box notAWall in new[] { box with { Opening = OpeningFill.Glass }, box with { EnteredHeader = EnteredHeaderTests.Row() }, box with { Room = RoomInputs.None } })
        {
            Assert.Equal(RejectionReason.DanglingReference, Assert.IsType<Rejected>(Updater.Apply(builder.Sketch.WithEntity(notAWall), new SetEnteredBracing(wall, Row()))).Reason);
        }

        // And the other way: a wall whose only input is its check is still a wall, so it takes no opening fill.
        Sketch checkOnly = builder.Sketch.WithEntity(box with { EnteredBracing = Row() });
        Assert.Null(checkOnly.Find<Box>(wall)!.WallInputs);
        Assert.Equal(RejectionReason.DanglingReference, Assert.IsType<Rejected>(Updater.Apply(checkOnly, new SetOpeningFill(wall, OpeningFill.Glass))).Reason);
    }

    public static TheoryData<EnteredBracing, string> Refused() => new()
    {
        { Row() with { Required = new Length(-1) }, "braced length" },
        { Row() with { Provided = new Length(-1) }, "braced length" },
        { Row() with { Citation = Row().Citation with { Code = "" } }, "code" },
        { Row() with { Citation = Row().Citation with { Table = " " } }, "table" },
        { Row() with { Citation = Row().Citation with { Location = "" } }, "page and row" },
        { Row() with { EnteredBy = " " }, "who entered it" },
        { Row() with { For = Row().For with { Pack = "US ZZ" } }, "pack id" },
        { Row() with { For = Row().For with { WallLength = Length.Zero } }, "length and height" },
        { Row() with { For = Row().For with { WallHeight = Length.Zero } }, "length and height" },
        { Row() with { For = Row().For with { SegmentLengths = [Length.Zero] } }, "segment" },
        { Row() with { For = Row().For with { GroundSnowLoadPsf = -1 } }, "not negative" },
        { Row() with { For = Row().For with { UltimateWindSpeedMph = -1 } }, "not negative" },
        { Row() with { For = Row().For with { RoofLiveLoadPsf = -1 } }, "not negative" },
        { Row() with { For = Row().For with { FrostDepth = new Length(-1) } }, "frost depth" },
        { Row() with { For = Row().For with { BuildingWidth = Length.Zero } }, "building width" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void Each_rule_refuses_its_own_field(EnteredBracing row, string named)
        => Assert.Contains(named, EnteredBracingRules.Refusal(row), StringComparison.Ordinal);

    [Fact]
    public void A_check_every_rule_accepts_is_accepted_zero_lengths_no_segments_and_every_site_value_included()
    {
        Assert.Null(EnteredBracingRules.Refusal(Row()));
        Assert.Null(EnteredBracingRules.Refusal(Row() with
        {
            Required = Length.Zero,
            Provided = Length.Zero,
            For = Row().For with { SegmentLengths = [], FrostDepth = Length.Zero, BuildingWidth = Length.Inches(1), UltimateWindSpeedMph = 0, RoofLiveLoadPsf = 0, SeismicDesignCategory = "Z" },
        }));
        Assert.Throws<ArgumentNullException>(() => EnteredBracingRules.Refusal(null!));
    }
}
