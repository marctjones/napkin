using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

using Napkin.App.GuiTests.Harness;
using Napkin.Core.Geometry;
using Napkin.Core.RulesEngine;
using Napkin.Modules.Building;

using Xunit;

namespace Napkin.App.GuiTests.Workflows;

/// <summary>
/// A header row entered by hand (docs/design/manual-code-values.md "How to use it", §13 slice B,
/// #247), driven as a person drives it: open the sample, select the window, read No data, press
/// <b>I have the code: enter this row…</b>, fill the form, see the row labelled in the panel, resize
/// the window and see the row go stale, undo; edit and remove it, each one undo step.
/// </summary>
/// <remarks>
/// Under the shipped Connecticut pack, which has no header table. Everything typed is obviously
/// synthetic — the citation starts <c>SYNTHETIC TEST DATA - NOT CODE VALUES</c>, the person is
/// "A. Person" and the wall "supports" a made-up <c>synthetic-roof</c> — so no value here is, or can
/// be mistaken for, one read from a code. The prefilled operating-system user name is always
/// overwritten and never asserted.
/// </remarks>
public class EnteredRowWorkflows
{
    internal static readonly string Shipped = Path.Combine(AppContext.BaseDirectory, "packs");

    internal const string SyntheticCode = "SYNTHETIC TEST DATA - NOT CODE VALUES, Test Code 2099";

    [GuiWorkflow("GUI-ENTR-01")]
    public void Enter_a_header_row_by_hand_see_it_labelled_resize_the_window_and_undo() => GuiWorkflow.Run(app =>
    {
        MainWindow window = (MainWindow)app.Target;
        EntityId opening = SelectTheWindow(app, window);
        app.Expect("under the shipped Connecticut pack, which has no header table, the window says No data and offers the entry", () =>
        {
            Assert.StartsWith(HeaderResult.NoData.NoTableExplanation("CT 2022", WallKind.ExteriorBearing), window.CodeCheckText, StringComparison.Ordinal);
            Assert.True(window.EnterRowControl.IsVisible);
            Assert.False(window.EditRowControl.IsVisible);
            Assert.False(window.EnterAgainControl.IsVisible);
            Assert.False(window.RemoveRowControl.IsVisible);
        });

        EnteredHeaderWindow form = OpenForm(app, window, window.EnterRowControl);
        AppDriver entry = AppDriver.Attach(form, "entr-01-form");
        entry.ResizeWindow(560, 1100);
        app.Expect("the form says what it is first, shows this opening, and Use this row waits for the row", () =>
        {
            Assert.Equal(CodeCheck.EnteredFormIntro, form.IntroLine);
            Assert.Equal(
                "Wall 1, exterior, bearing · header span 3'-0\" · ground snow load not entered · wind not entered · seismic not entered"
                + " · frost depth not entered · building width not entered · roof live load not entered · under us-ct-2022",
                form.OpeningLine);
            Assert.False(form.UseRow.IsEnabled);
            Assert.Equal(string.Empty, form.AmendmentLine);
            Assert.False(string.IsNullOrWhiteSpace(form.NameField.Text));
        });

        Type(entry, form, form.SupportsField, "synthetic-roof");
        PickHeader(entry, form, downs: 4);
        string header = form.HeaderPicker.SelectedItem!.ToString()!;
        Type(entry, form, form.JackField, "1");
        entry.Press(Key.Tab);
        entry.Type("2");
        Type(entry, form, form.CodeField, SyntheticCode);
        Type(entry, form, form.TableField, "Table R602.7(1)");
        Type(entry, form, form.NameField, "A. Person");
        entry.SaveFrame("form-without-the-page-and-row");
        app.Expect("the pack's own pending amendment for the table typed is shown verbatim, and the row is not yet complete", () =>
        {
            LoadedPack pack = window.Packs.Resolve(window.CurrentDesign!.Sketch.Code).Pack!;
            Assert.NotEmpty(pack.Pending);
            string[] expected = [.. CodeCheck.PendingAmendmentLines(pack, "Table R602.7(1)")];
            Assert.NotEmpty(expected);
            Assert.Equal(string.Join("\n", expected), form.AmendmentLine);
            Assert.All(pack.Pending.Where(p => "Table R602.7(1)".Contains(p.Table, StringComparison.Ordinal)), p => Assert.Contains(p.Text, form.AmendmentLine, StringComparison.Ordinal));
            Assert.False(form.UseRow.IsEnabled);
        });

        Type(entry, form, form.LocationField, "p. 99, row 9");
        app.Expect("with every required field filled, Use this row is enabled", () => Assert.True(form.UseRow.IsEnabled));
        entry.Click(CentreOf(form, form.UseRow));
        app.SaveFrame("row-entered");

        window.Activate();
        app.Expect("one step: the wall says what it supports, the row is stored, the form is gone, and the panel carries the tag, the name and the citation", () =>
        {
            Sketch sketch = window.CurrentDesign!.Sketch;
            Assert.Equal("synthetic-roof", Assert.Single(Wall.All(sketch)).Box.WallInputs!.Supports);
            EnteredHeader row = sketch.Find<Box>(opening)!.EnteredHeader!;
            Assert.Equal((1, 2, "A. Person"), (row.JackStuds, row.KingStuds, row.EnteredBy));
            Assert.Equal(DateOnly.FromDateTime(DateTime.Today), row.EnteredOn);
            Assert.Equal(new EnteredCitation(SyntheticCode, "Table R602.7(1)", "p. 99, row 9", null), row.Citation);
            Assert.Equal(header, new TypedHeader(row.Plies, row.Lumber).ToString());
            Assert.Null(window.EnteredForm);
            Assert.StartsWith($"{EnteredRow.Tag} — Header {header}, 1 jack stud and 2 king studs each side.", window.CodeCheckText, StringComparison.Ordinal);
            Assert.StartsWith($"{EnteredRow.Tag} — A. Person, ", window.CodeCheckCitationText, StringComparison.Ordinal);
            Assert.Contains($"from {SyntheticCode}, Table R602.7(1), p. 99, row 9. Typed from a copy of the code; not napkin's data, not reviewed by napkin.", window.CodeCheckCitationText, StringComparison.Ordinal);
            Assert.Contains("entered by hand", window.FramingHeadlineText, StringComparison.Ordinal);
            Assert.True(window.EditRowControl.IsVisible);
            Assert.True(window.RemoveRowControl.IsVisible);
            Assert.False(window.EnterRowControl.IsVisible);
            Assert.Contains("Header for Window 1 is now entered by hand", window.MessageOnScreen, StringComparison.Ordinal);
            Assert.Equal("A. Person", window.Settings.Current.EnteredBy);
        });

        TypeWidth(app, window, opening, "3' 6\"");
        app.Expect("the window made wider, the row no longer applies: No data, the stale sentence names what moved, and the buttons change", () =>
        {
            Assert.StartsWith(HeaderResult.NoData.NoTableExplanation("CT 2022", WallKind.ExteriorBearing), window.CodeCheckText, StringComparison.Ordinal);
            Assert.Contains("no longer applies: the header span moved from 3'-0\" to 3'-6\".", window.CodeCheckText, StringComparison.Ordinal);
            Assert.True(window.EnterAgainControl.IsVisible);
            Assert.True(window.RemoveRowControl.IsVisible);
            Assert.False(window.EditRowControl.IsVisible);
            Assert.Contains("the row ENTERED BY HAND no longer applies", window.MessageOnScreen, StringComparison.Ordinal);
        });

        app.SaveFrame("stale");
        app.Chord(Key.Z);
        app.Expect("undo puts the window back and the row applies again", () =>
        {
            Assert.StartsWith($"{EnteredRow.Tag} — Header {header}", window.CodeCheckText, StringComparison.Ordinal);
            Assert.True(window.EditRowControl.IsVisible);
            Assert.False(window.EnterAgainControl.IsVisible);
        });

        app.Chord(Key.Z);
        app.Expect("one more undo takes the row and what the wall supports together: the entry was one step", () =>
        {
            Sketch sketch = window.CurrentDesign!.Sketch;
            Assert.Null(sketch.Find<Box>(opening)!.EnteredHeader);
            Assert.Null(Assert.Single(Wall.All(sketch)).Box.WallInputs!.Supports);
            Assert.True(window.EnterRowControl.IsVisible);
            Assert.StartsWith(HeaderResult.NoData.NoTableExplanation("CT 2022", WallKind.ExteriorBearing), window.CodeCheckText, StringComparison.Ordinal);
        });

        app.SaveFrame("undone");
    }, packRoots: [Shipped]);

    [GuiWorkflow("GUI-ENTR-02")]
    public void Edit_an_entered_row_then_remove_it_and_undo_each() => GuiWorkflow.Run(app =>
    {
        MainWindow window = (MainWindow)app.Target;
        EntityId opening = SelectTheWindow(app, window);
        string first = EnterARow(app, window);
        EnteredHeader entered = window.CurrentDesign!.Sketch.Find<Box>(opening)!.EnteredHeader!;
        app.Expect("the row is entered and live", () => Assert.StartsWith(EnteredRow.Tag, window.CodeCheckText, StringComparison.Ordinal));

        EnteredHeaderWindow form = OpenForm(app, window, window.EditRowControl);
        AppDriver edit = AppDriver.Attach(form, "entr-02-form");
        edit.ResizeWindow(560, 1100);
        app.Expect("Edit row… opens the form with the row's own header, studs and citation, and Use this row ready", () =>
        {
            Assert.Equal(first, form.HeaderPicker.SelectedItem!.ToString());
            Assert.Equal("1", form.JackField.Text);
            Assert.Equal("2", form.KingField.Text);
            Assert.Equal(SyntheticCode, form.CodeField.Text);
            Assert.Equal("p. 99, row 9", form.LocationField.Text);
            Assert.Equal("synthetic-roof", form.SupportsField.Text);
            Assert.True(form.UseRow.IsEnabled);
        });

        // The keyboard: Tab from the header picker's field to the jack studs, one more jack, then a note.
        edit.Click(CentreOf(form, form.JackField));
        edit.Chord(Key.A);
        edit.Type("2");
        Type(edit, form, form.NotesField, "synthetic note, typed by a test");
        edit.Click(CentreOf(form, form.HeaderPicker));
        edit.Press(Key.Down);
        edit.Press(Key.Enter);
        string second = form.HeaderPicker.SelectedItem!.ToString()!;
        edit.Click(CentreOf(form, form.UseRow));
        window.Activate();
        app.Expect("one undo step: the new member and counts are shown and the note is in the working", () =>
        {
            EnteredHeader row = window.CurrentDesign!.Sketch.Find<Box>(opening)!.EnteredHeader!;
            Assert.NotEqual(first, second);
            Assert.Equal(second, new TypedHeader(row.Plies, row.Lumber).ToString());
            Assert.Equal((2, 2), (row.JackStuds, row.KingStuds));
            Assert.StartsWith($"{EnteredRow.Tag} — Header {second}, 2 jack studs and 2 king studs each side.", window.CodeCheckText, StringComparison.Ordinal);
            Assert.Contains("Notes: synthetic note, typed by a test", window.CodeCheckWorkingText, StringComparison.Ordinal);
            Assert.Contains("Header for Window 1's entered row changed", window.MessageOnScreen, StringComparison.Ordinal);
        });

        app.SaveFrame("edited");
        app.Chord(Key.Z);
        app.Expect("one undo puts the first row back, exactly", () =>
            Assert.Equal(entered, window.CurrentDesign!.Sketch.Find<Box>(opening)!.EnteredHeader));

        app.Click(CentreOf(window, window.RemoveRowControl));
        app.Expect("Remove row: No data again, the entry button is back, and what the wall supports stays", () =>
        {
            Sketch sketch = window.CurrentDesign!.Sketch;
            Assert.Null(sketch.Find<Box>(opening)!.EnteredHeader);
            Assert.Equal("synthetic-roof", Assert.Single(Wall.All(sketch)).Box.WallInputs!.Supports);
            Assert.StartsWith(HeaderResult.NoData.NoTableExplanation("CT 2022", WallKind.ExteriorBearing), window.CodeCheckText, StringComparison.Ordinal);
            Assert.True(window.EnterRowControl.IsVisible);
            Assert.False(window.RemoveRowControl.IsVisible);
        });

        app.SaveFrame("removed");
        app.Chord(Key.Z);
        app.Expect("undo puts the row back, live", () =>
        {
            Assert.Equal(entered, window.CurrentDesign!.Sketch.Find<Box>(opening)!.EnteredHeader);
            Assert.StartsWith($"{EnteredRow.Tag} — Header {first}", window.CodeCheckText, StringComparison.Ordinal);
            Assert.True(window.EditRowControl.IsVisible);
        });
    }, packRoots: [Shipped]);

    // ---- Steps ---------------------------------------------------------------------------

    /// <summary>File → Samples → Building → Window in an existing wall, then a click on Window 1 in the plan.</summary>
    internal static EntityId SelectTheWindow(AppDriver app, MainWindow window)
    {
        app.Click(CentreOf(window, window.FileMenuItem));
        app.Click(CentreOf(window, window.SamplesMenuItem));
        app.Click(CentreOf(window, window.SamplesBuildingMenuItem!));
        app.Click(CentreOf(window, window.GetVisualDescendants().OfType<MenuItem>().Single(item => (item.Header as string) == "Window in an existing wall")));
        app.Click(At(window, Point2.Inches(72, 2)));
        EntityId id = window.Editor.OnlySelected ?? throw new InvalidOperationException("Nothing is selected.");
        Assert.Equal("Window 1", window.CurrentDesign!.Sketch.Find<Box>(id)!.Name);
        return id;
    }

    /// <summary>Presses a Code check button and returns the form it opens.</summary>
    static EnteredHeaderWindow OpenForm(AppDriver app, MainWindow window, Button button)
    {
        app.Click(CentreOf(window, button));
        return window.EnteredForm ?? throw new InvalidOperationException("The entry form did not open.");
    }

    /// <summary>The whole entry, with the pointer and the keyboard; returns the header chosen.</summary>
    static string EnterARow(AppDriver app, MainWindow window)
    {
        EnteredHeaderWindow form = OpenForm(app, window, window.EnterRowControl);
        AppDriver entry = AppDriver.Attach(form, "entr-setup-form");
        entry.ResizeWindow(560, 1100);
        Type(entry, form, form.SupportsField, "synthetic-roof");
        PickHeader(entry, form, downs: 4);
        string header = form.HeaderPicker.SelectedItem!.ToString()!;
        Type(entry, form, form.JackField, "1");
        entry.Press(Key.Tab);
        entry.Type("2");
        Type(entry, form, form.CodeField, SyntheticCode);
        Type(entry, form, form.TableField, "Table R602.7(1)");
        Type(entry, form, form.LocationField, "p. 99, row 9");
        Type(entry, form, form.NameField, "A. Person");
        entry.Click(CentreOf(form, form.UseRow));
        window.Activate();
        return header;
    }

    /// <summary>Clicks a field, selects what is there and types over it.</summary>
    internal static void Type(AppDriver driver, Visual root, TextBox field, string text)
    {
        driver.Click(CentreOf(root, field));
        driver.Chord(Key.A);
        driver.Type(text);
    }

    static void PickHeader(AppDriver driver, Visual root, int downs)
    {
        EnteredHeaderWindow form = (EnteredHeaderWindow)root;
        driver.Click(CentreOf(root, form.HeaderPicker));
        for (int i = 0; i < downs; i++)
        {
            driver.Press(Key.Down);
        }

        driver.Press(Key.Enter);
    }

    /// <summary>Types a width on the opening's width label.</summary>
    internal static void TypeWidth(AppDriver app, MainWindow window, EntityId opening, string width)
    {
        app.Click(InWindow(window, window.Canvas.SelectionDimensionLabelAt(opening, Napkin.App.Editing.SizeAxis.Width)
            ?? throw new InvalidOperationException("The opening shows no width label.")));
        app.Press(Key.A, AppDriver.CommandModifier);
        app.Type(width);
        app.Press(Key.Enter);
    }

    internal static Point At(MainWindow window, Point2 world) => InWindow(window, window.Canvas.View.ToScreen(world));

    static Point InWindow(MainWindow window, Point onCanvas)
    {
        Point origin = window.Canvas.TranslatePoint(new Point(0, 0), window)!.Value;
        return new Point(onCanvas.X + origin.X, onCanvas.Y + origin.Y);
    }

    internal static Point CentreOf(Visual root, Visual control)
    {
        Point topLeft = control.TranslatePoint(new Point(0, 0), root)
            ?? throw new InvalidOperationException("The control is not in this window.");
        Size size = control.Bounds.Size;
        return topLeft + new Point(size.Width / 2, size.Height / 2);
    }
}
