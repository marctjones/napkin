using Avalonia.Input;

using Napkin.App.GuiTests.Harness;
using Napkin.Core.Geometry;
using Napkin.Core.RulesEngine;
using Napkin.Modules.Building;

using Xunit;

using static Napkin.App.GuiTests.Workflows.EnteredRowWorkflows;

namespace Napkin.App.GuiTests.Workflows;

/// <summary>
/// A bracing check entered by hand (docs/design/manual-code-values.md §3.5, §13 slice D, #249),
/// driven as a person drives it: open the sample, select the window, read No data under Bracing,
/// press <b>I have the code: enter this check…</b>, type the two lengths and where they were read,
/// see the check labelled, change the wall's segments by resizing the window and see the check go
/// stale, undo. Under the shipped Connecticut pack, which has no bracing provisions. Everything
/// typed is obviously synthetic, as in <see cref="EnteredRowWorkflows"/>.
/// </summary>
public class EnteredBracingWorkflows
{
    [GuiWorkflow("GUI-ENTR-03")]
    public void Enter_a_bracing_check_by_hand_see_it_labelled_change_the_walls_segments_and_undo() => GuiWorkflow.Run(app =>
    {
        MainWindow window = (MainWindow)app.Target;
        EntityId opening = SelectTheWindow(app, window);
        SelectTheWall(app, window);
        Box WallOf() => Assert.Single(Wall.All(window.CurrentDesign!.Sketch)).Box;
        app.Expect("under the shipped Connecticut pack, which has no bracing provisions, Bracing says No data and offers the entry", () =>
        {
            Assert.StartsWith(BracingResult.NoData.NoProvisionsExplanation("CT 2022"), window.BracingText, StringComparison.Ordinal);
            Assert.True(window.EnterBracingControl.IsVisible);
            Assert.False(window.EditBracingControl.IsVisible);
            Assert.False(window.EnterBracingAgainControl.IsVisible);
            Assert.False(window.RemoveBracingControl.IsVisible);
        });

        BracingWorkflows.Reveal(app, window, window.EnterBracingControl);
        app.Click(CentreOf(window, window.EnterBracingControl));
        EnteredBracingWindow form = window.EnteredBracingForm ?? throw new InvalidOperationException("The bracing form did not open.");
        AppDriver entry = AppDriver.Attach(form, "entr-03-form");
        entry.ResizeWindow(560, 1000);
        app.Expect("the form says what it is first, shows this wall and its segments, and Use this check waits for the check", () =>
        {
            Assert.Equal(BracingCheck.EnteredFormIntro, form.IntroLine);
            Assert.StartsWith("Wall 1, ", form.ThisWallLine, StringComparison.Ordinal);
            Assert.Contains(" · segments ", form.ThisWallLine, StringComparison.Ordinal);
            Assert.EndsWith(" · under us-ct-2022", form.ThisWallLine, StringComparison.Ordinal);
            Assert.False(form.UseCheck.IsEnabled);
            Assert.False(string.IsNullOrWhiteSpace(form.NameField.Text));
        });

        Type(entry, form, form.RequiredField, "8' 3\"");
        entry.Press(Key.Tab);
        entry.Type("6' 9\"");
        Type(entry, form, form.CodeField, SyntheticCode);
        Type(entry, form, form.TableField, "Section S-99");
        Type(entry, form, form.NameField, "A. Person");
        entry.SaveFrame("form-without-the-page-and-row");
        app.Expect("without the page and row Use this check is still disabled", () => Assert.False(form.UseCheck.IsEnabled));

        Type(entry, form, form.LocationField, "p. 99, row 9");
        app.Expect("with every required field filled, Use this check is enabled", () => Assert.True(form.UseCheck.IsEnabled));
        entry.Click(CentreOf(form, form.UseCheck));
        app.SaveFrame("check-entered");

        window.Activate();
        app.Expect("one step: the check is stored, the form is gone, and the panel carries the tag, both lengths and the shortfall derived", () =>
        {
            EnteredBracing row = WallOf().EnteredBracing!;
            Assert.Equal((Length.FeetInches(8, 3), Length.FeetInches(6, 9), "A. Person"), (row.Required, row.Provided, row.EnteredBy));
            Assert.Equal(new EnteredCitation(SyntheticCode, "Section S-99", "p. 99, row 9", null), row.Citation);
            Assert.Null(window.EnteredBracingForm);
            Assert.Equal($"{EnteredRow.Tag} — {BracingCheck.FailsText(Length.FeetInches(6, 9), Length.FeetInches(8, 3), Length.FeetInches(1, 6), "Section S-99")}", window.BracingText);
            Assert.True(window.EditBracingControl.IsVisible);
            Assert.True(window.RemoveBracingControl.IsVisible);
            Assert.False(window.EnterBracingControl.IsVisible);
            Assert.Equal("A. Person", window.Settings.Current.EnteredBy);
        });

        // A width typed on the wall's own label: its length and so its segment lengths move.
        app.Click(At(window, Point2.Inches(72, 2)));
        TypeWidth(app, window, opening, "3' 6\"");
        SelectTheWall(app, window);
        app.Expect("the wall resized, its segment lengths change and the check no longer applies: No data, the stale sentence names what moved, and the buttons change", () =>
        {
            Assert.StartsWith(BracingResult.NoData.NoProvisionsExplanation("CT 2022"), window.BracingText, StringComparison.Ordinal);
            Assert.Contains("no longer applies: ", window.BracingText, StringComparison.Ordinal);
            Assert.Contains("the wall's segment lengths moved from 4'-6\", 4'-6\" to 3'-6\"", window.BracingText, StringComparison.Ordinal);
            Assert.True(window.EnterBracingAgainControl.IsVisible);
            Assert.True(window.RemoveBracingControl.IsVisible);
            Assert.False(window.EditBracingControl.IsVisible);
        });

        app.SaveFrame("stale");
        app.Chord(Key.Z);
        app.Expect("undo puts the window back and the check applies again", () =>
        {
            Assert.StartsWith($"{EnteredRow.Tag} — Braced length 6'-9\"", window.BracingText, StringComparison.Ordinal);
            Assert.True(window.EditBracingControl.IsVisible);
            Assert.False(window.EnterBracingAgainControl.IsVisible);
        });

        app.Chord(Key.Z);
        app.Expect("one more undo takes the check: the entry was one step", () =>
        {
            Assert.Null(WallOf().EnteredBracing);
            Assert.True(window.EnterBracingControl.IsVisible);
            Assert.StartsWith(BracingResult.NoData.NoProvisionsExplanation("CT 2022"), window.BracingText, StringComparison.Ordinal);
        });

        app.SaveFrame("undone");
    }, packRoots: [Shipped]);

    /// <summary>A click on the wall in the plan, away from the window, and its Bracing block showing.</summary>
    static void SelectTheWall(AppDriver app, MainWindow window)
    {
        app.Click(At(window, Point2.Inches(20, 2)));
        app.Expect("the wall is selected and its Bracing block is showing", () =>
        {
            Assert.Equal(Assert.Single(Wall.All(window.CurrentDesign!.Sketch)).Id, window.Editor.OnlySelected);
            Assert.True(window.EnterBracingControl.IsVisible || window.EditBracingControl.IsVisible || window.EnterBracingAgainControl.IsVisible);
        });
    }
}
