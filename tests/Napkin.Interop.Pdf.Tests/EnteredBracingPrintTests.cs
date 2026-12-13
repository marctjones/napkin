using Napkin.Core.Geometry;
using Napkin.Core.Materials;
using Napkin.Core.RulesEngine;
using Napkin.Modules.Building;

namespace Napkin.Interop.Pdf.Tests;

/// <summary>
/// A bracing check entered by hand, on paper (docs/design/manual-code-values.md §3.5, #249): the
/// sheet's notes and the permit list print it as the panel shows it, labelled ENTERED BY HAND and
/// filed as not sized, never as napkin's own sizing; a stale check prints that it no longer applies
/// and never its lengths.
/// </summary>
/// <remarks>
/// Under the SYNTHETIC <c>us-zz-frame</c> pack (CodePacks/README.md), which has a header table and no
/// bracing provisions. The check's lengths, citation and person are made up and say so; the check is
/// typed for exactly the wall's live inputs, read the way the entry form reads them.
/// </remarks>
public class EnteredBracingPrintTests
{
    static readonly CodePacks One = CodePacks.Discover([Path.Combine(AppContext.BaseDirectory, "CodePacks", "one")]);
    static readonly CodePacks OneAndBrace = CodePacks.Discover([Path.Combine(AppContext.BaseDirectory, "CodePacks", "one"), Path.Combine(AppContext.BaseDirectory, "CodePacks", "brace")]);
    static readonly CodeChoice Frame = new("us-zz-frame", 1, CodeMode.Locked, new DateOnly(2026, 9, 25));
    static readonly MaterialsLibrary Library = MaterialsLibrary.Shipped;
    static readonly LayerId WallLayer = LayerId.New(), OpeningLayer = LayerId.New();

    // 8'-3" required, 6'-9" provided: short by 1'-6", worked out by hand.
    const string Headline = "ENTERED BY HAND — Braced length 6'-9\" of 8'-3\" required: SHORT by 1'-6\" (Section S-99).";

    const string Provenance = "ENTERED BY HAND — A. Person, 2026-09-27, from SYNTHETIC TEST DATA - NOT CODE VALUES, Test Code 2099, Section S-99, p. 99, row 9. "
                              + "Typed from a copy of the code; not napkin's data, not reviewed by napkin.";

    /// <summary>A 12 ft exterior bearing wall with a 60″ window in it, snow 30, and a check typed for exactly that.</summary>
    static Sketch Entered()
    {
        Box wall = new Box(EntityId.New(), WallLayer, Point3.Origin, Length.Inches(144), Length.Inches(3, 1, 2), Length.Inches(96), BoxFace.Top, Angle.Zero)
        {
            Name = "Wall 1",
            WallInputs = new WallInputs("zz-roof", null) { Side = WallSide.Exterior, Bearing = true },
        };
        Box window = new Box(EntityId.New(), OpeningLayer, new Point3(Length.Inches(12), Length.Zero, Length.Inches(36)), Length.Inches(60), Length.Inches(3, 1, 2), Length.Inches(42), BoxFace.Top, Angle.Zero)
        {
            Name = "Window 1",
        };
        Sketch sketch = Sketch.Empty
            .WithLayer(new Layer(WallLayer, BuildingLayers.Wall))
            .WithLayer(new Layer(OpeningLayer, BuildingLayers.Opening))
            .WithEntity(wall)
            .WithEntity(window) with
        {
            Code = Frame,
            Site = SiteValues.NotEntered with { GroundSnowLoadPsf = 30 },
        };

        EnteredBracingInputs inputs = BracingCheck.EnteredInputs(sketch, Assert.Single(WallLine.All(sketch)), One.Resolve(sketch.Code))!;
        EnteredBracing row = new(
            Length.Inches(99),
            Length.Inches(81),
            new EnteredCitation("SYNTHETIC TEST DATA - NOT CODE VALUES, Test Code 2099", "Section S-99", "p. 99, row 9", null),
            "A. Person",
            new DateOnly(2026, 9, 27),
            inputs);
        return sketch.WithEntity(wall with { EnteredBracing = row });
    }

    [Fact]
    [Trait("Feature", "ENTR-018")]
    public void The_sheet_notes_and_the_permit_list_print_an_entered_check_labelled_and_filed_as_not_sized()
    {
        Sketch sketch = Entered();
        Assert.IsType<BracingResult.Entered>(Assert.Single(BracingCheck.Of(sketch, One)).Result);

        SheetNote note = Assert.Single(SheetNotes.Of(sketch, One, Library), candidate => candidate.Heading == "Wall 1: bracing");
        Assert.Equal([Headline, Provenance], note.Lines);

        PermitItem item = Assert.Single(PermitItems.Of(sketch, One, Library), candidate => candidate.What == "Wall 1: bracing");
        Assert.Equal(PermitStatus.NotSized, item.Status);
        Assert.Equal([Headline, Provenance], item.Lines);
    }

    [Fact]
    [Trait("Feature", "ENTR-018")]
    public void A_stale_check_prints_that_it_no_longer_applies_and_never_its_lengths()
    {
        Sketch live = Entered();
        Sketch stale = live with { Site = live.Site with { GroundSnowLoadPsf = 31 } };
        const string Sentence = "The check ENTERED BY HAND by A. Person on 2026-09-27 no longer applies: the ground snow load moved from 30 psf to 31 psf. "
                                + "Enter the check again, or remove it.";

        SheetNote note = Assert.Single(SheetNotes.Of(stale, One, Library), candidate => candidate.Heading == "Wall 1: bracing");
        Assert.EndsWith(Sentence, note.Lines[0], StringComparison.Ordinal);

        PermitItem item = Assert.Single(PermitItems.Of(stale, One, Library), candidate => candidate.What == "Wall 1: bracing");
        Assert.Equal(PermitStatus.NotSized, item.Status);
        Assert.EndsWith(Sentence, item.Lines[0], StringComparison.Ordinal);

        Assert.All(note.Lines.Concat(item.Lines), line => Assert.DoesNotContain("6'-9\"", line, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Feature", "ENTR-018")]
    public void Under_napkins_own_provisions_its_answer_prints_first_filed_as_sized_and_the_check_says_it_is_superseded()
    {
        // The SYNTHETIC us-zz-brace-a pack has bracing provisions; at 90 mph it works the line out itself.
        Sketch live = Entered();
        Sketch onBrace = live with
        {
            Code = new CodeChoice("us-zz-brace-a", 1, CodeMode.Locked, new DateOnly(2026, 9, 25)),
            Site = live.Site with { UltimateWindSpeedMph = 90 },
        };
        WallBracingCheck check = Assert.Single(BracingCheck.Of(onBrace, OneAndBrace));
        Assert.IsType<BracingResult.Fails>(check.Result);
        const string Sentence = "napkin now answers this from its own provisions. The check ENTERED BY HAND by A. Person on 2026-09-27 said braced 6'-9\" of 8'-3\" required; remove it.";

        SheetNote note = Assert.Single(SheetNotes.Of(onBrace, OneAndBrace, Library), candidate => candidate.Heading == "Wall 1: bracing");
        Assert.Equal(BracingCheck.Words(check.Result).Headline + " " + Sentence, note.Lines[0]);

        PermitItem item = Assert.Single(PermitItems.Of(onBrace, OneAndBrace, Library), candidate => candidate.What == "Wall 1: bracing");
        Assert.Equal(PermitStatus.Sized, item.Status);
        Assert.Equal(BracingCheck.Words(check.Result).Headline + " " + Sentence, item.Lines[0]);
        Assert.DoesNotContain(item.Lines, line => line.StartsWith("ENTERED BY HAND", StringComparison.Ordinal));
    }
}
