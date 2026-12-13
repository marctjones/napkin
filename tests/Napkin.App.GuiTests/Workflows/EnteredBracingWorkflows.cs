using System.Globalization;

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
/// driven as a person drives it: open the sample, select the window (its wall's Bracing block shows
/// with it), read No data, press <b>I have the code: enter this check…</b>, type the two lengths and
/// where they were read, see the check labelled and announced, widen the window so the wall's
/// segments change and see the check go stale, said in the panel and the message bar, enter it again
/// for the wall as it is now and undo that, then undo back to no check (GUI-ENTR-03); edit a check and
/// remove it, undoing each (GUI-ENTR-04). Under the shipped Connecticut pack, which has no bracing
/// provisions.
/// </summary>
/// <remarks>
/// Everything typed is obviously synthetic, as in <see cref="EnteredRowWorkflows"/>: the citation
/// starts <c>SYNTHETIC TEST DATA - NOT CODE VALUES</c>, the lengths are made up and the person is
/// "A. Person". The sample's wall is 12'-0" with a 3'-0" window in the middle: two 4'-6" segments.
/// Widening the window by 6" from its own corner leaves 4'-6" and 4'-0".
/// </remarks>
public class EnteredBracingWorkflows
{
    [GuiWorkflow("GUI-ENTR-03")]
    public void Enter_a_bracing_check_by_hand_see_it_labelled_widen_the_window_and_undo() => GuiWorkflow.Run(app =>
    {
        MainWindow window = (MainWindow)app.Target;
        EntityId opening = SelectTheWindow(app, window);
        Box WallOf() => Assert.Single(Wall.All(window.CurrentDesign!.Sketch)).Box;
        app.Expect("with the window selected, its wall's Bracing says No data under the shipped Connecticut pack and offers the entry", () =>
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
            Assert.StartsWith("Wall 1, 12'-0\" long, ", form.ThisWallLine, StringComparison.Ordinal);
            Assert.Contains(" · segments 4'-6\", 4'-6\" · ", form.ThisWallLine, StringComparison.Ordinal);
            Assert.EndsWith(" · under us-ct-2022", form.ThisWallLine, StringComparison.Ordinal);
            Assert.False(form.UseCheck.IsEnabled);
            Assert.False(string.IsNullOrWhiteSpace(form.NameField.Text));
        });

        // The pointer into Required, the keyboard (Tab) to Provided.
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
        app.Expect("one step: the check is stored, the form is gone, the panel carries the tag, both lengths and the shortfall derived, and the message bar says so", () =>
        {
            EnteredBracing row = WallOf().EnteredBracing!;
            Assert.Equal((Length.FeetInches(8, 3), Length.FeetInches(6, 9), "A. Person"), (row.Required, row.Provided, row.EnteredBy));
            Assert.Equal(new EnteredCitation(SyntheticCode, "Section S-99", "p. 99, row 9", null), row.Citation);
            Assert.Null(window.EnteredBracingForm);
            Assert.Equal($"{EnteredRow.Tag} — {BracingCheck.FailsText(Length.FeetInches(6, 9), Length.FeetInches(8, 3), Length.FeetInches(1, 6), "Section S-99")}", window.BracingText);
            Assert.True(window.EditBracingControl.IsVisible);
            Assert.True(window.RemoveBracingControl.IsVisible);
            Assert.False(window.EnterBracingControl.IsVisible);
            Assert.Contains("Wall 1's bracing is now entered by hand: ", window.MessageOnScreen, StringComparison.Ordinal);
            Assert.Equal("A. Person", window.Settings.Current.EnteredBy);
        });

        app.Expect("the window is still the selection, so the width typed next is the window's", () => Assert.Equal(opening, window.Editor.OnlySelected));
        TypeWidth(app, window, opening, "3' 6\"");
        string today = DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        app.Expect("the window made wider, its wall's segments change and only they: the check no longer applies, said in the panel and the message bar", () =>
        {
            Assert.Equal(Length.FeetInches(3, 6), window.CurrentDesign!.Sketch.Find<Box>(opening)!.Width);
            Assert.Equal(Length.Feet(12), WallOf().Width);
            Assert.StartsWith(BracingResult.NoData.NoProvisionsExplanation("CT 2022"), window.BracingText, StringComparison.Ordinal);
            Assert.EndsWith(
                $"The check {EnteredRow.Tag} by A. Person on {today} no longer applies: the wall's segment lengths moved from 4'-6\", 4'-6\" to 4'-6\", 4'-0\". Enter the check again, or remove it.",
                window.BracingText,
                StringComparison.Ordinal);
            Assert.True(window.EnterBracingAgainControl.IsVisible);
            Assert.True(window.RemoveBracingControl.IsVisible);
            Assert.False(window.EditBracingControl.IsVisible);
            Assert.Contains($"Wall 1's bracing: the check {EnteredRow.Tag} no longer applies (the wall's segment lengths 4'-6\", 4'-6\" → 4'-6\", 4'-0\")", window.MessageOnScreen, StringComparison.Ordinal);
        });

        app.SaveFrame("stale");

        // Enter the check again: the old lengths and citation to correct, for the wall as it is now.
        BracingWorkflows.Reveal(app, window, window.EnterBracingAgainControl);
        app.Click(CentreOf(window, window.EnterBracingAgainControl));
        EnteredBracingWindow again = window.EnteredBracingForm ?? throw new InvalidOperationException("The form did not open again.");
        AppDriver reentry = AppDriver.Attach(again, "entr-03-again");
        reentry.ResizeWindow(560, 1000);
        app.Expect("Enter the check again… opens the form with the old lengths and citation, and this wall as it is now", () =>
        {
            Assert.Equal("8'-3\"", again.RequiredField.Text);
            Assert.Equal("6'-9\"", again.ProvidedField.Text);
            Assert.Equal(SyntheticCode, again.CodeField.Text);
            Assert.Equal("Section S-99", again.TableField.Text);
            Assert.Equal("p. 99, row 9", again.LocationField.Text);
            Assert.Contains(" · segments 4'-6\", 4'-0\" · ", again.ThisWallLine, StringComparison.Ordinal);
            Assert.True(again.UseCheck.IsEnabled);
        });

        reentry.SaveFrame("enter-again-form");
        Type(reentry, again, again.ProvidedField, "6' 0\"");
        reentry.Click(CentreOf(again, again.UseCheck));
        window.Activate();
        app.Expect("one step: the check is entered for the wall as it is now, applies, and the message bar says so", () =>
        {
            EnteredBracing row = WallOf().EnteredBracing!;
            Assert.Equal(Length.Feet(6), row.Provided);
            Assert.Equal([Length.FeetInches(4, 6), Length.Feet(4)], row.For.SegmentLengths);
            Assert.Null(window.EnteredBracingForm);
            Assert.Equal($"{EnteredRow.Tag} — {BracingCheck.FailsText(Length.Feet(6), Length.FeetInches(8, 3), Length.FeetInches(2, 3), "Section S-99")}", window.BracingText);
            Assert.True(window.EditBracingControl.IsVisible);
            Assert.False(window.EnterBracingAgainControl.IsVisible);
            Assert.Contains("Wall 1's bracing is now entered by hand: ", window.MessageOnScreen, StringComparison.Ordinal);
        });

        app.Chord(Key.Z);
        app.Expect("undo takes back entering it again: the first check, stale again", () =>
        {
            Assert.Equal(Length.FeetInches(6, 9), WallOf().EnteredBracing!.Provided);
            Assert.True(window.EnterBracingAgainControl.IsVisible);
        });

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

    [GuiWorkflow("GUI-ENTR-04")]
    public void Edit_an_entered_bracing_check_then_remove_it_and_undo_each() => GuiWorkflow.Run(app =>
    {
        MainWindow window = (MainWindow)app.Target;
        SelectTheWindow(app, window);
        Box WallOf() => Assert.Single(Wall.All(window.CurrentDesign!.Sketch)).Box;
        EnterACheck(app, window);
        EnteredBracing entered = WallOf().EnteredBracing!;
        app.Expect("the check is entered and live", () => Assert.StartsWith($"{EnteredRow.Tag} — Braced length 6'-9\"", window.BracingText, StringComparison.Ordinal));

        BracingWorkflows.Reveal(app, window, window.EditBracingControl);
        app.Click(CentreOf(window, window.EditBracingControl));
        EnteredBracingWindow form = window.EnteredBracingForm ?? throw new InvalidOperationException("The bracing form did not open for editing.");
        AppDriver edit = AppDriver.Attach(form, "entr-04-form");
        edit.ResizeWindow(560, 1000);
        app.Expect("Edit check… opens the form with the check's own lengths and citation, and Use this check ready", () =>
        {
            Assert.Equal("8'-3\"", form.RequiredField.Text);
            Assert.Equal("6'-9\"", form.ProvidedField.Text);
            Assert.Equal(SyntheticCode, form.CodeField.Text);
            Assert.Equal("Section S-99", form.TableField.Text);
            Assert.Equal("p. 99, row 9", form.LocationField.Text);
            Assert.True(form.UseCheck.IsEnabled);
        });

        edit.SaveFrame("edit-form");

        // The keyboard: select the provided length and type over it, then a note.
        edit.Click(CentreOf(form, form.ProvidedField));
        edit.Chord(Key.A);
        edit.Type("8' 3\"");
        Type(edit, form, form.NotesField, "synthetic note, typed by a test");
        edit.Click(CentreOf(form, form.UseCheck));
        window.Activate();
        app.Expect("one step: the check now meets it, the note is in the working, and the message bar says it changed", () =>
        {
            EnteredBracing row = WallOf().EnteredBracing!;
            Assert.Equal(Length.FeetInches(8, 3), row.Provided);
            Assert.Equal("synthetic note, typed by a test", row.Citation.Notes);
            Assert.Equal($"{EnteredRow.Tag} — {BracingCheck.PassesText(Length.FeetInches(8, 3), Length.FeetInches(8, 3), "Section S-99")}", window.BracingText);
            Assert.Contains("Notes: synthetic note, typed by a test", window.BracingWorkingText, StringComparison.Ordinal);
            Assert.Contains("Wall 1's entered bracing check changed: ", window.MessageOnScreen, StringComparison.Ordinal);
        });

        app.SaveFrame("edited");
        app.Chord(Key.Z);
        app.Expect("one undo puts the first check back, exactly", () => Assert.Equal(entered, WallOf().EnteredBracing));

        BracingWorkflows.Reveal(app, window, window.RemoveBracingControl);
        app.Click(CentreOf(window, window.RemoveBracingControl));
        app.Expect("Remove check: No data again, the entry button is back, and the message bar says what was removed", () =>
        {
            Assert.Null(WallOf().EnteredBracing);
            Assert.StartsWith(BracingResult.NoData.NoProvisionsExplanation("CT 2022"), window.BracingText, StringComparison.Ordinal);
            Assert.True(window.EnterBracingControl.IsVisible);
            Assert.False(window.RemoveBracingControl.IsVisible);
            Assert.Contains("Removed the bracing check entered by hand for Wall 1", window.MessageOnScreen, StringComparison.Ordinal);
        });

        app.SaveFrame("removed");
        app.Chord(Key.Z);
        app.Expect("undo puts the check back, live", () =>
        {
            Assert.Equal(entered, WallOf().EnteredBracing);
            Assert.StartsWith($"{EnteredRow.Tag} — Braced length 6'-9\"", window.BracingText, StringComparison.Ordinal);
            Assert.True(window.EditBracingControl.IsVisible);
        });
    }, packRoots: [Shipped]);

    /// <summary>The whole entry, with the pointer and the keyboard: 8'-3" required, 6'-9" provided, the synthetic citation, A. Person.</summary>
    static void EnterACheck(AppDriver app, MainWindow window)
    {
        BracingWorkflows.Reveal(app, window, window.EnterBracingControl);
        app.Click(CentreOf(window, window.EnterBracingControl));
        EnteredBracingWindow form = window.EnteredBracingForm ?? throw new InvalidOperationException("The bracing form did not open.");
        AppDriver entry = AppDriver.Attach(form, "entr-setup-bracing");
        entry.ResizeWindow(560, 1000);
        Type(entry, form, form.RequiredField, "8' 3\"");
        entry.Press(Key.Tab);
        entry.Type("6' 9\"");
        Type(entry, form, form.CodeField, SyntheticCode);
        Type(entry, form, form.TableField, "Section S-99");
        Type(entry, form, form.LocationField, "p. 99, row 9");
        Type(entry, form, form.NameField, "A. Person");
        entry.Click(CentreOf(form, form.UseCheck));
        window.Activate();
    }
}
