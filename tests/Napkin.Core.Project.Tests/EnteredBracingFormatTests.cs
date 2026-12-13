using Napkin.Core.Geometry;

namespace Napkin.Core.Project.Tests;

/// <summary>
/// Scene format 18 (docs/design/manual-code-values.md §3.5, §7.1, #249): a wall's bracing check
/// entered by hand, strict both ways. Every value here is synthetic and chosen to look unlike any
/// real one.
/// </summary>
public class EnteredBracingFormatTests
{
    const string Row = """
        { "required": 8192, "provided": 4096,
          "citation": { "code": "SYNTHETIC TEST DATA - NOT CODE VALUES, Test Code 2099", "table": "Section S-99", "location": "p. 99, row 9", "notes": null },
          "enteredBy": "A. Person", "enteredOn": "2026-09-27",
          "for": { "pack": "us-zz-test", "wallLength": 147456, "wallHeight": 98304, "segments": [55296, 55296],
                   "groundSnowLoad": 99, "ultimateWindSpeed": null, "seismicDesignCategory": null,
                   "frostDepth": null, "buildingWidth": null, "roofLiveLoad": null } }
        """;

    static string WithRowText(string row, string wallFields = "\"supports\": null, \"studSpacing\": null, \"bracing\": null, \"side\": null, \"bearing\": null, \"header\": null")
        => Scenes.OneBox.With("\"wall\": null", "\"wall\": { " + wallFields + ", \"enteredBracing\": " + row + " }");

    static readonly string WithRow = WithRowText(Row);

    static readonly EnteredBracing Expected = new(
        Length.Inches(8),
        Length.Inches(4),
        new EnteredCitation("SYNTHETIC TEST DATA - NOT CODE VALUES, Test Code 2099", "Section S-99", "p. 99, row 9", null),
        "A. Person",
        new DateOnly(2026, 9, 27),
        new EnteredBracingInputs("us-zz-test", Length.Inches(144), Length.Inches(96), [Length.Inches(54), Length.Inches(54)], 99, null, null, null, null, null));

    static Box Shelf(Sketch sketch) => sketch.Find<Box>(new EntityId(new Guid(Scenes.BoxId)))!;

    [Fact]
    [Trait("Feature", "ENTR-017")]
    public void A_check_loads_as_written_and_round_trips_with_a_wall_that_says_nothing_else()
    {
        Sketch sketch = Scenes.Accept(WithRow);
        Box box = Shelf(sketch);
        Assert.Equal(Expected, box.EnteredBracing);
        Assert.Null(box.WallInputs);

        string written = SceneWriter.WriteToText(sketch);
        Assert.Equal(sketch, Scenes.Accept(written));
        Assert.Equal(written, SceneWriter.WriteToText(Scenes.Accept(written)));
        Assert.Contains("\"enteredBracing\": {", written, StringComparison.Ordinal);
        Assert.Null(Shelf(Scenes.Accept(Scenes.OneBox)).EnteredBracing);
        Assert.DoesNotContain("\"enteredBracing\": {", SceneWriter.WriteToText(Scenes.Accept(Scenes.OneBox)), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Feature", "ENTR-017")]
    public void The_check_round_trips_beside_the_walls_other_inputs_and_every_optional_field_filled()
    {
        string filled = WithRowText(
            Row
            .With("\"notes\": null", "\"notes\": \"counted the panels by hand\"")
            .With("\"ultimateWindSpeed\": null", "\"ultimateWindSpeed\": 99")
            .With("\"seismicDesignCategory\": null", "\"seismicDesignCategory\": \"Z\"")
            .With("\"frostDepth\": null", "\"frostDepth\": 1024")
            .With("\"buildingWidth\": null", "\"buildingWidth\": 2048")
            .With("\"roofLiveLoad\": null", "\"roofLiveLoad\": 99"),
            "\"supports\": \"test-roof\", \"studSpacing\": 24576, \"bracing\": null, \"side\": \"exterior\", \"bearing\": true, \"header\": null");
        Sketch sketch = Scenes.Accept(filled);
        Box box = Shelf(sketch);
        Assert.Equal("test-roof", box.WallInputs!.Supports);
        Assert.Equal(
            Expected with
            {
                Citation = Expected.Citation with { Notes = "counted the panels by hand" },
                For = Expected.For with
                {
                    UltimateWindSpeedMph = 99, SeismicDesignCategory = "Z", FrostDepth = Length.Inches(1), BuildingWidth = Length.Inches(2), RoofLiveLoadPsf = 99,
                },
            },
            box.EnteredBracing);
        Assert.Equal(sketch, Scenes.Accept(SceneWriter.WriteToText(sketch)));
    }

    [Fact]
    [Trait("Feature", "ENTR-017")]
    public void A_wall_with_nothing_at_all_has_one_spelling_and_a_wall_without_the_field_is_refused()
    {
        Scenes.RefuseWith(
            Scenes.OneBox.With("\"wall\": null", "\"wall\": { \"supports\": null, \"studSpacing\": null, \"bracing\": null, \"side\": null, \"bearing\": null, \"header\": null, \"enteredBracing\": null }"),
            LoadProblemKind.InvalidValue,
            "\"wall\": null");
        Scenes.RefuseWith(
            Scenes.OneBox.With("\"wall\": null", "\"wall\": { \"supports\": \"x\", \"studSpacing\": null, \"bracing\": null, \"side\": null, \"bearing\": null, \"header\": null }"),
            LoadProblemKind.MissingField,
            "enteredBracing");
    }

    [Theory]
    [InlineData("\"required\": 8192", "\"required\": -1", LoadProblemKind.InvalidValue, "required")]
    [InlineData("\"provided\": 4096", "\"provided\": -1", LoadProblemKind.InvalidValue, "provided")]
    [InlineData("\"code\": \"SYNTHETIC TEST DATA - NOT CODE VALUES, Test Code 2099\"", "\"code\": \"\"", LoadProblemKind.InvalidValue, "code")]
    [InlineData("\"table\": \"Section S-99\"", "\"table\": \"\"", LoadProblemKind.InvalidValue, "table")]
    [InlineData("\"location\": \"p. 99, row 9\"", "\"location\": \" \"", LoadProblemKind.InvalidValue, "location")]
    [InlineData("\"notes\": null", "\"notes\": \"\"", LoadProblemKind.InvalidValue, "notes")]
    [InlineData("\"enteredBy\": \"A. Person\"", "\"enteredBy\": \"\"", LoadProblemKind.InvalidValue, "enteredBy")]
    [InlineData("\"enteredOn\": \"2026-09-27\"", "\"enteredOn\": \"27/09/2026\"", LoadProblemKind.InvalidValue, "enteredOn")]
    [InlineData("\"enteredOn\": \"2026-09-27\"", "\"enteredOn\": null", LoadProblemKind.InvalidValue, "enteredOn")]
    [InlineData("\"pack\": \"us-zz-test\"", "\"pack\": \"US ZZ\"", LoadProblemKind.InvalidValue, "pack")]
    [InlineData("\"wallLength\": 147456", "\"wallLength\": 0", LoadProblemKind.InvalidValue, "wallLength")]
    [InlineData("\"wallHeight\": 98304", "\"wallHeight\": 0", LoadProblemKind.InvalidValue, "wallHeight")]
    [InlineData("\"segments\": [55296, 55296]", "\"segments\": [55296, 0]", LoadProblemKind.InvalidValue, "segments")]
    [InlineData("\"segments\": [55296, 55296]", "\"segments\": [55296, \"long\"]", LoadProblemKind.Malformed, "segments")]
    [InlineData("\"segments\": [55296, 55296]", "\"segments\": 55296", LoadProblemKind.Malformed, "segments")]
    [InlineData("\"segments\": [55296, 55296],", "", LoadProblemKind.MissingField, "segments")]
    [InlineData("\"groundSnowLoad\": 99", "\"groundSnowLoad\": -1", LoadProblemKind.InvalidValue, "groundSnowLoad")]
    [InlineData("\"ultimateWindSpeed\": null", "\"ultimateWindSpeed\": -1", LoadProblemKind.InvalidValue, "ultimateWindSpeed")]
    [InlineData("\"seismicDesignCategory\": null", "\"seismicDesignCategory\": \"\"", LoadProblemKind.InvalidValue, "seismicDesignCategory")]
    [InlineData("\"frostDepth\": null", "\"frostDepth\": -1", LoadProblemKind.InvalidValue, "frostDepth")]
    [InlineData("\"buildingWidth\": null", "\"buildingWidth\": 0", LoadProblemKind.InvalidValue, "buildingWidth")]
    [InlineData("\"roofLiveLoad\": null", "\"roofLiveLoad\": -1", LoadProblemKind.InvalidValue, "roofLiveLoad")]
    [InlineData("\"required\": 8192, ", "", LoadProblemKind.MissingField, "required")]
    [InlineData("\"roofLiveLoad\": null }", "\"roofLiveLoad\": null, \"side\": \"exterior\" }", LoadProblemKind.UnknownField, "side")]
    [Trait("Feature", "ENTR-017")]
    public void Each_refusal_names_the_field(string original, string replacement, LoadProblemKind kind, string named)
        => Scenes.RefuseWith(WithRowText(Row.With(original, replacement)), kind, named);

    // Copied from DeckFormatTests and RenovationFormatTests: each loads on its own (the controls below say so).
    const string ValidDeck = """
        { "joistDirection": "out", "joistSpacing": 16384, "joist": "2x8", "beam": { "plies": 2, "lumber": "2x10" },
          "post": "4x4", "postCount": 3, "cantilever": 12288, "decking": "5/4x6", "deckingGap": 128, "blocking": true,
          "supports": null, "species": null, "footingDepth": 43008,
          "hardware": [ { "name": "Joist hanger, 2x8", "quantity": 10 } ],
          "guard": { "height": 36864, "postSpacing": 73728, "balusterGap": 3584, "bottomClearance": 3584, "post": "4x4", "rail": "2x4", "cap": "2x6", "baluster": "2x2" },
          "stair": { "edge": "south", "at": 12288, "width": 36864, "run": 10240, "risers": null, "stringers": 3, "stringer": "2x12", "treadBoards": 2 } }
        """;

    const string ValidRoom = """
        { "drywall": "walls-and-ceiling", "sheet": { "width": 49152, "length": 98304 },
          "insulation": "exterior", "insulationBy": "area", "insulationCoverage": 40,
          "paint": "walls", "paintCoats": 2, "paintCoverage": 350,
          "flooring": true, "flooringWaste": 10, "flooringBox": 20,
          "baseboard": true, "baseboardStick": 98304,
          "measured": { "south": 172032, "north": 173056, "east": null, "west": null, "diagonal1": 225280, "diagonal2": null } }
        """;

    /// <summary>The one box with its part taken away, so a deck or a room on it is refused only for what else it is.</summary>
    static string NoPart(string json)
    {
        string without = System.Text.RegularExpressions.Regex.Replace(json, "\"part\": \\{.*?\"drawer\": null \\}", "\"part\": null", System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.NotEqual(json, without);
        return without;
    }

    [Fact]
    [Trait("Feature", "ENTR-017")]
    public void A_box_with_a_check_is_not_also_an_opening_a_deck_or_a_room()
    {
        Scenes.RefuseWith(WithRow.With("\"opening\": null", "\"opening\": { \"fill\": \"glass\", \"enteredHeader\": null }"), LoadProblemKind.InvalidValue, "opening");

        // Each is a deck or a room without the check; with it, the box would also be a wall.
        string bare = NoPart(Scenes.OneBox);
        Scenes.Accept(bare.With("\"deck\": null", "\"deck\": " + ValidDeck));
        Scenes.RefuseWith(NoPart(WithRow).With("\"deck\": null", "\"deck\": " + ValidDeck), LoadProblemKind.InvalidValue, "deck");
        Scenes.Accept(bare.With("\"room\": null", "\"room\": " + ValidRoom));
        Scenes.RefuseWith(NoPart(WithRow).With("\"room\": null", "\"room\": " + ValidRoom), LoadProblemKind.InvalidValue, "room");
    }
}
