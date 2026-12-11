using System.Collections.Immutable;
using System.Globalization;

using Avalonia.Controls;
using Avalonia.Interactivity;

using Napkin.Core.Geometry;
using Napkin.Core.RulesEngine;
using Napkin.Modules.Building;

namespace Napkin.App;

/// <summary>What the entry form is for (docs/design/manual-code-values.md "How to use it", §6.4).</summary>
public enum EnteredFormMode
{
    /// <summary>A first row, under No data.</summary>
    Enter,

    /// <summary>A live row, changed.</summary>
    Edit,

    /// <summary>A stale row, entered again against the inputs now: the form is prefilled with its outputs and citation.</summary>
    EnterAgain,
}

/// <summary>
/// One header row a person read from their own copy of the code, for one opening (issue #247,
/// docs/design/manual-code-values.md §2, §6.4). The window shows what napkin knows (the opening, the
/// site values, the pack's pending amendment for the table typed) and asks for the row, where it was
/// read and who is entering it. It fills nothing in but the name; <b>Use this row</b> stays disabled
/// until every required field has text.
/// </summary>
/// <remarks>
/// Not modal, like <see cref="CodeWindow"/>: the drawing goes on being edited. Everything the row
/// records is read from the live design when <b>Use this row</b> is pressed, not when the form was
/// opened, and the row is saved with what the wall supports as one undo step, because the row is
/// stale unless the wall says the same thing (§16 item 7).
/// </remarks>
public partial class EnteredHeaderWindow : Window
{
    private const string ChooseHeader = "choose the header";

    private EntityId? _opening;
    private EnteredFormMode _mode;
    private string? _extraHeader;
    private bool _filling;

    /// <summary>An empty window, for the designer and for a test.</summary>
    public EnteredHeaderWindow()
    {
        InitializeComponent();
        foreach (TextBox box in Fields)
        {
            box.TextChanged += (_, _) => Changed();
        }

        TableBox.TextChanged += (_, _) => ShowAmendments();
        HeaderBox.SelectionChanged += (_, _) => Changed();
        IntroText.Text = CodeCheck.EnteredFormIntro;
        SiteNote.Text = CodeCheck.EnteredFormSiteNote;
        NameNote.Text = CodeCheck.EnteredFormNameNote;
    }

    /// <summary>The design and the packs as they are now, read again whenever the row is saved: set by the owner.</summary>
    public Func<(Sketch Sketch, CodePacks Packs)>? Live { get; set; }

    /// <summary>Puts a request through the owner's editor as one undo step; true when it was applied: set by the owner.</summary>
    public Func<Request, string, bool>? Apply { get; set; }

    /// <summary>Keeps the name just used for next time: set by the owner.</summary>
    public Action<string>? RememberName { get; set; }

    /// <summary>The name offered first: the last one used, else the operating system's user name; the owner sets it.</summary>
    public string DefaultName { get; set; } = Environment.UserName;

    /// <summary>The date a row is stamped with; today unless a test says otherwise.</summary>
    public Func<DateOnly> Today { get; set; } = () => DateOnly.FromDateTime(DateTime.Today);

    /// <summary>The headers a person may choose: one to three plies of each dimension 2x lumber in the library.</summary>
    public ImmutableArray<TypedHeader> HeaderChoices { get; set; } = [];

    /// <summary>The opening this form is for, or null when none is open.</summary>
    public EntityId? OpeningId => _opening;

    /// <summary>The fixed text at the top.</summary>
    public string IntroLine => IntroText.Text ?? string.Empty;

    /// <summary>The pack's pending amendment for the table typed, verbatim; empty when none.</summary>
    public string AmendmentLine => AmendmentText.IsVisible ? AmendmentText.Text ?? string.Empty : string.Empty;

    /// <summary>The read-only line about this opening.</summary>
    public string OpeningLine => OpeningText.Text ?? string.Empty;

    /// <summary>Why the row was not entered, empty when it was or nothing was tried.</summary>
    public string ErrorLine => ErrorText.IsVisible ? ErrorText.Text ?? string.Empty : string.Empty;

    /// <summary>What the wall supports, as typed.</summary>
    public TextBox SupportsField => SupportsBox;

    /// <summary>The header picker.</summary>
    public ComboBox HeaderPicker => HeaderBox;

    /// <summary>Jack studs each side.</summary>
    public TextBox JackField => JackBox;

    /// <summary>King studs each side.</summary>
    public TextBox KingField => KingBox;

    /// <summary>The code and edition.</summary>
    public TextBox CodeField => CodeBox;

    /// <summary>The table.</summary>
    public TextBox TableField => TableBox;

    /// <summary>The page and row.</summary>
    public TextBox LocationField => LocationBox;

    /// <summary>The notes.</summary>
    public TextBox NotesField => NotesBox;

    /// <summary>Who is entering the row.</summary>
    public TextBox NameField => NameBox;

    /// <summary>The button that saves the row.</summary>
    public Button UseRow => UseButton;

    /// <summary>The button that closes the form without saving.</summary>
    public Button CancelRow => CancelButton;

    private IEnumerable<TextBox> Fields => [SupportsBox, JackBox, KingBox, CodeBox, TableBox, LocationBox, NotesBox, NameBox];

    /// <summary>
    /// Opens the form for one opening. For an edit or a second entry the fields start as the existing
    /// row's; otherwise they are empty, except the name. Returns false (and shows nothing) when the
    /// opening or its inputs are not there.
    /// </summary>
    public bool Open(EntityId opening, EnteredFormMode mode)
    {
        _opening = opening;
        _mode = mode;
        if (Context() is not { } context)
        {
            return false;
        }

        EnteredHeader? row = mode == EnteredFormMode.Enter ? null : context.Opening.Box.EnteredHeader;
        _filling = true;
        try
        {
            _extraHeader = row is { } r && HeaderChoices.All(choice => choice.Plies != r.Plies || choice.Lumber != r.Lumber)
                ? new TypedHeader(r.Plies, r.Lumber).ToString()
                : null;
            HeaderBox.ItemsSource = new[] { ChooseHeader }.Concat(HeaderChoices.Select(header => header.ToString())).Concat(_extraHeader is null ? Array.Empty<string>() : new[] { _extraHeader }).ToArray();
            HeaderBox.SelectedIndex = row is null ? 0 : IndexOfHeader(row);
            string? wallSays = context.Opening.Wall.Box.WallInputs?.Supports;
            SupportsBox.Text = (mode == EnteredFormMode.Edit ? row?.For.Supports : wallSays ?? row?.For.Supports) ?? wallSays ?? string.Empty;
            JackBox.Text = row?.JackStuds.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            KingBox.Text = row?.KingStuds.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            CodeBox.Text = row?.Citation.Code ?? string.Empty;
            TableBox.Text = row?.Citation.Table ?? string.Empty;
            LocationBox.Text = row?.Citation.Location ?? string.Empty;
            NotesBox.Text = row?.Citation.Notes ?? string.Empty;
            NameBox.Text = DefaultName;
        }
        finally
        {
            _filling = false;
        }

        Title = $"{(mode switch { EnteredFormMode.Edit => "Edit the header row", EnteredFormMode.EnterAgain => "Enter the header row again", _ => "Enter a header row" })} — {context.Opening.Name}";
        SupportsNote.Text = CodeCheck.EnteredFormSupportsNote(context.Opening.Wall.Name);
        ErrorText.IsVisible = false;
        Changed();
        ShowAmendments();
        return true;
    }

    /// <summary>
    /// Follows the design: re-reads what this opening is now, and closes when the opening or what the
    /// form needs of it (a code, the wall's side) is gone. The fields the person typed are kept.
    /// </summary>
    public void Refresh()
    {
        if (_opening is null)
        {
            return;
        }

        if (Context() is null)
        {
            Close();
            return;
        }

        Changed();
        ShowAmendments();
    }

    private int IndexOfHeader(EnteredHeader row)
    {
        string wanted = new TypedHeader(row.Plies, row.Lumber).ToString();
        int at = ((string[])HeaderBox.ItemsSource!).ToList().IndexOf(wanted);
        return at < 0 ? 0 : at;
    }

    private (Opening Opening, CodeResolution Code, Sketch Sketch, EnteredHeaderInputs Inputs)? Context()
    {
        if (_opening is not { } id || Live?.Invoke() is not { } live)
        {
            return null;
        }

        Sketch sketch = live.Sketch.After();
        if (Opening.Find(sketch, id) is not { } opening)
        {
            return null;
        }

        CodeResolution code = live.Packs.Resolve(sketch.Code);
        return CodeCheck.EnteredInputs(sketch, opening, code, SupportsBox.Text ?? string.Empty) is { } inputs
            ? (opening, code, sketch, inputs)
            : null;
    }

    private void Changed()
    {
        if (_filling)
        {
            return;
        }

        ErrorText.IsVisible = false;
        if (Context() is not { } context)
        {
            UseButton.IsEnabled = false;
            return;
        }

        OpeningText.Text = CodeCheck.ThisOpeningWords(context.Opening, context.Inputs);
        UseButton.IsEnabled = Build(context.Inputs) is { } row && EnteredHeaderRules.Refusal(row) is null;
    }

    private void ShowAmendments()
    {
        string[] lines = Context() is { Code.Pack: { } pack }
            ? [.. CodeCheck.PendingAmendmentLines(pack, TableBox.Text ?? string.Empty)]
            : [];
        AmendmentText.Text = string.Join("\n", lines);
        AmendmentText.IsVisible = lines.Length > 0;
    }

    /// <summary>The row the fields say, entered for these inputs and stamped today; null while a required field is empty or a count is not a whole number.</summary>
    private EnteredHeader? Build(EnteredHeaderInputs inputs)
    {
        TypedHeader? header = HeaderBox.SelectedIndex switch
        {
            <= 0 => null,
            int at when at - 1 < HeaderChoices.Length => HeaderChoices[at - 1],
            _ when _extraHeader is not null && HeaderBox.SelectedItem as string == _extraHeader => ParseExtra(_extraHeader),
            _ => null,
        };
        if (header is null
            || !int.TryParse(JackBox.Text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int jack)
            || !int.TryParse(KingBox.Text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int king))
        {
            return null;
        }

        string code = (CodeBox.Text ?? string.Empty).Trim();
        string table = (TableBox.Text ?? string.Empty).Trim();
        string location = (LocationBox.Text ?? string.Empty).Trim();
        string name = (NameBox.Text ?? string.Empty).Trim();
        string notes = (NotesBox.Text ?? string.Empty).Trim();
        if (code.Length == 0 || table.Length == 0 || location.Length == 0 || name.Length == 0 || inputs.Supports.Length == 0)
        {
            return null;
        }

        return new EnteredHeader(
            header.Plies,
            header.Lumber,
            jack,
            king,
            new EnteredCitation(code, table, location, notes.Length == 0 ? null : notes),
            name,
            Today(),
            inputs);
    }

    private static TypedHeader? ParseExtra(string text)
    {
        // "(2) 2x99": a header an earlier row named that this library does not offer.
        int close = text.IndexOf(") ", StringComparison.Ordinal);
        return text.StartsWith('(') && close > 1 && int.TryParse(text[1..close], NumberStyles.None, CultureInfo.InvariantCulture, out int plies)
            ? new TypedHeader(plies, text[(close + 2)..])
            : null;
    }

    private void OnUseClicked(object? sender, RoutedEventArgs e)
    {
        if (Context() is not { } context || Build(context.Inputs) is not { } row || EnteredHeaderRules.Refusal(row) is not null)
        {
            Say("The opening or the wall changed under the form, or a field is not filled in. Check it and press Use this row again.");
            return;
        }

        // The wall says the same thing as the row, in the same undo step: the recorded supports is compared exactly with the wall's.
        Wall wall = context.Opening.Wall;
        WallInputs wallInputs = (wall.Box.WallInputs ?? new WallInputs(null, null)) with { Supports = row.For.Supports };
        string what = _mode switch
        {
            EnteredFormMode.Edit => $"Edited the header row for {context.Opening.Name}",
            EnteredFormMode.EnterAgain => $"Entered the header row again for {context.Opening.Name}",
            _ => $"Entered a header row for {context.Opening.Name}",
        };
        if (Apply is not { } apply || !apply(Batch.Of(new SetWallInputs(wall.Id, wallInputs), new SetEnteredHeader(context.Opening.Id, row)), what))
        {
            Say("napkin could not save the row: the design would not take it.");
            return;
        }

        RememberName?.Invoke(row.EnteredBy);
        Close();
    }

    private void OnCancelClicked(object? sender, RoutedEventArgs e) => Close();

    private void Say(string text)
    {
        ErrorText.Text = text;
        ErrorText.IsVisible = true;
    }
}
