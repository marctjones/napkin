using Avalonia.Controls;
using Avalonia.Interactivity;

using Napkin.Core.Geometry;
using Napkin.Modules.Building;

namespace Napkin.App;

/// <summary>
/// One bracing check a person worked out from their own copy of the code, for one wall (issue #249,
/// docs/design/manual-code-values.md §3.5): two typed lengths, the braced length required and the
/// braced length provided, and where they were read. napkin computes neither; it only compares them.
/// The window shows what napkin knows (the wall, its segments, the site values) and asks for the two
/// lengths, where they were read and who is entering them; <b>Use this check</b> stays disabled until
/// every required field has text.
/// </summary>
/// <remarks>
/// Not modal, like <see cref="EnteredHeaderWindow"/>. Everything the check records is read from the
/// live design when <b>Use this check</b> is pressed, not when the form was opened.
/// </remarks>
public partial class EnteredBracingWindow : Window
{
    private EntityId? _wall;
    private EnteredFormMode _mode;
    private bool _filling;

    /// <summary>An empty window, for the designer and for a test.</summary>
    public EnteredBracingWindow()
    {
        InitializeComponent();
        foreach (TextBox box in Fields)
        {
            box.TextChanged += (_, _) => Changed();
        }

        IntroText.Text = BracingCheck.EnteredFormIntro;
        SiteNote.Text = BracingCheck.EnteredFormSiteNote;
        NameNote.Text = CodeCheck.EnteredFormNameNote;
    }

    /// <summary>The design and the packs as they are now, read again whenever the check is saved: set by the owner.</summary>
    public Func<(Sketch Sketch, CodePacks Packs)>? Live { get; set; }

    /// <summary>Puts a request through the owner's editor as one undo step; true when it was applied: set by the owner.</summary>
    public Func<Request, string, bool>? Apply { get; set; }

    /// <summary>Keeps the name just used for next time: set by the owner.</summary>
    public Action<string>? RememberName { get; set; }

    /// <summary>The name offered first: the last one used, else the operating system's user name; the owner sets it.</summary>
    public string DefaultName { get; set; } = Environment.UserName;

    /// <summary>The date a check is stamped with; today unless a test says otherwise.</summary>
    public Func<DateOnly> Today { get; set; } = () => DateOnly.FromDateTime(DateTime.Today);

    /// <summary>The wall this form is for, or null when none is open.</summary>
    public EntityId? WallId => _wall;

    /// <summary>The fixed text at the top.</summary>
    public string IntroLine => IntroText.Text ?? string.Empty;

    /// <summary>The read-only line about this wall.</summary>
    public string ThisWallLine => WallText.Text ?? string.Empty;

    /// <summary>Why the check was not entered, empty when it was or nothing was tried.</summary>
    public string ErrorLine => ErrorText.IsVisible ? ErrorText.Text ?? string.Empty : string.Empty;

    /// <summary>The braced length required, as typed.</summary>
    public TextBox RequiredField => RequiredBox;

    /// <summary>The braced length provided, as typed.</summary>
    public TextBox ProvidedField => ProvidedBox;

    /// <summary>The code and edition.</summary>
    public TextBox CodeField => CodeBox;

    /// <summary>The section or table.</summary>
    public TextBox TableField => TableBox;

    /// <summary>The page and row.</summary>
    public TextBox LocationField => LocationBox;

    /// <summary>The notes.</summary>
    public TextBox NotesField => NotesBox;

    /// <summary>Who is entering the check.</summary>
    public TextBox NameField => NameBox;

    /// <summary>The button that saves the check.</summary>
    public Button UseCheck => UseButton;

    /// <summary>The button that closes the form without saving.</summary>
    public Button CancelCheck => CancelButton;

    private IEnumerable<TextBox> Fields => [RequiredBox, ProvidedBox, CodeBox, TableBox, LocationBox, NotesBox, NameBox];

    /// <summary>
    /// Opens the form for one wall. For an edit or a second entry the fields start as the existing
    /// check's; otherwise they are empty, except the name. Returns false (and shows nothing) when
    /// the wall or a code is not there.
    /// </summary>
    public bool Open(EntityId wall, EnteredFormMode mode)
    {
        _wall = wall;
        _mode = mode;
        if (Context() is not { } context)
        {
            return false;
        }

        EnteredBracing? row = mode == EnteredFormMode.Enter ? null : context.Line.Wall.Box.EnteredBracing;
        _filling = true;
        try
        {
            RequiredBox.Text = row is { } r ? Show(r.Required) : string.Empty;
            ProvidedBox.Text = row is { } p ? Show(p.Provided) : string.Empty;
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

        Title = $"{(mode switch { EnteredFormMode.Edit => "Edit the bracing check", EnteredFormMode.EnterAgain => "Enter the bracing check again", _ => "Enter a bracing check" })} — {context.Line.Wall.Name}";
        ErrorText.IsVisible = false;
        Changed();
        return true;
    }

    /// <summary>Follows the design: closes when the wall or the code it needs is gone. The fields the person typed are kept.</summary>
    public void Refresh()
    {
        if (_wall is null)
        {
            return;
        }

        if (Context() is null)
        {
            Close();
            return;
        }

        Changed();
    }

    private static string Show(Length length) => length.Format(LengthFormat.Default).Text;

    private (WallLine Line, EnteredBracingInputs Inputs)? Context()
    {
        if (_wall is not { } id || Live?.Invoke() is not { } live)
        {
            return null;
        }

        WallLine? line = WallLine.All(live.Sketch).FirstOrDefault(candidate => candidate.Wall.Id == id);
        CodeResolution code = live.Packs.Resolve(live.Sketch.Code);
        return line is not null && BracingCheck.EnteredInputs(live.Sketch, line, code) is { } inputs ? (line, inputs) : null;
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

        WallText.Text = BracingCheck.ThisWallWords(context.Line.Wall, context.Inputs);
        UseButton.IsEnabled = Build(context.Inputs) is { } row && EnteredBracingRules.Refusal(row) is null;
    }

    /// <summary>A typed length napkin holds exactly, or null: empty, not a length, or one that would have to be rounded.</summary>
    private static Length? Typed(string? text)
        => Length.TryParse(text, out Length value, out bool rounded) && !rounded && value >= Length.Zero ? value : null;

    /// <summary>The check the fields say, entered for these inputs and stamped today; null while a required field is empty or a length is not one.</summary>
    private EnteredBracing? Build(EnteredBracingInputs inputs)
    {
        if (Typed(RequiredBox.Text) is not { } required || Typed(ProvidedBox.Text) is not { } provided)
        {
            return null;
        }

        string code = (CodeBox.Text ?? string.Empty).Trim();
        string table = (TableBox.Text ?? string.Empty).Trim();
        string location = (LocationBox.Text ?? string.Empty).Trim();
        string name = (NameBox.Text ?? string.Empty).Trim();
        string notes = (NotesBox.Text ?? string.Empty).Trim();
        if (code.Length == 0 || table.Length == 0 || location.Length == 0 || name.Length == 0)
        {
            return null;
        }

        return new EnteredBracing(required, provided, new EnteredCitation(code, table, location, notes.Length == 0 ? null : notes), name, Today(), inputs);
    }

    private void OnUseClicked(object? sender, RoutedEventArgs e)
    {
        if (Context() is not { } context || Build(context.Inputs) is not { } row || EnteredBracingRules.Refusal(row) is not null)
        {
            Say("The wall changed under the form, or a field is not filled in, or a length is not one napkin can hold exactly. Check it and press Use this check again.");
            return;
        }

        string wall = context.Line.Wall.Name;
        string what = _mode switch
        {
            EnteredFormMode.Edit => $"Edited the bracing check for {wall}",
            EnteredFormMode.EnterAgain => $"Entered the bracing check again for {wall}",
            _ => $"Entered a bracing check for {wall}",
        };
        if (Apply is not { } apply || !apply(new SetEnteredBracing(context.Line.Wall.Id, row), what))
        {
            Say("napkin could not save the check: the design would not take it.");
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
