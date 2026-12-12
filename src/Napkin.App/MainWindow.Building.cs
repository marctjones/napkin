using System.Collections.Immutable;

using Avalonia.Controls;
using Avalonia.Interactivity;

using Napkin.Core.Geometry;
using Napkin.Core.Materials;
using Napkin.Core.RulesEngine;
using Napkin.Modules.Building;
using Napkin.Modules.Furniture;
using Napkin.Modules.Editing;

namespace Napkin.App;

// ---------------------------------------------------------------------------------------
// Walls and openings (#18): drawn in the plan, framed by FramingList, checked by CodeCheck
// ---------------------------------------------------------------------------------------
public partial class MainWindow
{
    IReadOnlyList<string> _packRoots = PackLocations.All();
    CodePacks? _packs;
    ImmutableArray<OpeningCheck> _checksShown = [];
    ImmutableArray<WallBracingCheck> _bracingShown = [];
    ImmutableArray<DeckChecks> _decksShown = [];
    AdoptedCodeRef? _codeShown;
    bool _sayingRecompute;
    bool _fillingBracing;
    readonly List<ComboBox> _bracingPickers = [];
    readonly List<TextBlock> _bracingLabels = [];
    bool _fillingSpacing;
    bool _fillingSupports;
    CodeWindow? _codeWindow;
    EnteredHeaderWindow? _enteredWindow;
    EnteredBracingWindow? _enteredBracingWindow;
    EntityId? _checkedOpening;
    EntityId? _checkedWall;

    /// <summary>The entry form for a bracing check, when open (manual-code-values §3.5, #249).</summary>
    public EnteredBracingWindow? EnteredBracingForm => _enteredBracingWindow;

    /// <summary><b>I have the code: enter this check…</b>, under a No data bracing check.</summary>
    public Button EnterBracingControl => EnterBracingButton;

    /// <summary><b>Enter the check again…</b>, under a stale entered bracing check.</summary>
    public Button EnterBracingAgainControl => EnterBracingAgainButton;

    /// <summary><b>Edit check…</b>, under a live entered bracing check.</summary>
    public Button EditBracingControl => EditBracingButton;

    /// <summary><b>Remove check</b>, under any entered bracing check.</summary>
    public Button RemoveBracingControl => RemoveBracingButton;

    /// <summary>The entry form for a header row, when open (manual-code-values, #247).</summary>
    public EnteredHeaderWindow? EnteredForm => _enteredWindow;

    /// <summary><b>I have the code: enter this row…</b>, under a No data code check.</summary>
    public Button EnterRowControl => EnterRowButton;

    /// <summary><b>Enter the row again…</b>, under a stale entered row.</summary>
    public Button EnterAgainControl => EnterAgainButton;

    /// <summary><b>Edit row…</b>, under a live entered row.</summary>
    public Button EditRowControl => EditRowButton;

    /// <summary><b>Remove row</b>, under any entered row.</summary>
    public Button RemoveRowControl => RemoveRowButton;

    /// <summary>
    /// Where napkin looks for code packs: the shipped folder beside the executable and the per-user
    /// one (<see cref="PackLocations.All()"/>). A test points it at its own synthetic packs.
    /// </summary>
    public IReadOnlyList<string> PackRoots
    {
        get => _packRoots;
        set
        {
            _packRoots = value ?? [];
            _packs = null;
            ResetRecompute();
            if (_cutList is not null)
            {
                _cutList.Packs = Packs;
            }

            if (_codeWindow is not null)
            {
                _codeWindow.Packs = Packs;
                _codeWindow.PackRoots = _packRoots;
            }
        }
    }

    /// <summary>The code packs found under <see cref="PackRoots"/>, read once.</summary>
    public CodePacks Packs => _packs ??= CodePacks.Discover(_packRoots);

    /// <summary>Every opening's header result for the design on screen, computed now.</summary>
    public ImmutableArray<OpeningCheck> Checks => CodeCheck.Of(Editor.Sketch, Packs);

    /// <summary>How walls are framed: the stud spacing default with the code check's sizes plugged in.</summary>
    public FramingOptions Framing => CodeCheck.Framing(Checks, MaterialsLibrary.Shipped);

    /// <summary>The panel's line naming the selected wall or opening, empty when neither is selected.</summary>
    public string FramingHeadlineText => FramingFields.IsVisible ? FramingHeadline.Text ?? string.Empty : string.Empty;

    /// <summary>The panel's framing summary for the selected wall, or the wall the selected opening is in.</summary>
    public string FramingText => FramingFields.IsVisible ? FramingReadout.Text ?? string.Empty : string.Empty;

    /// <summary>What the panel says could not be framed, empty when nothing.</summary>
    public string FramingProblemsText => FramingProblems.IsVisible ? FramingProblems.Text ?? string.Empty : string.Empty;

    /// <summary>The panel's notes on the framing: the spacing and the placeholder jacks.</summary>
    public string FramingNotesText => FramingFields.IsVisible ? FramingNotes.Text ?? string.Empty : string.Empty;

    /// <summary>The stud spacing picker.</summary>
    public ComboBox StudSpacingControl => StudSpacingBox;

    /// <summary>The picker for what the selected wall supports.</summary>
    public ComboBox SupportsControl => SupportsBox;

    /// <summary>Whether the supports picker is showing (a wall is selected).</summary>
    public bool IsShowingSupports => FramingFields.IsVisible && SupportsRow.IsVisible;

    /// <summary>The code check's headline for the selected opening, empty when no opening is selected.</summary>
    public string CodeCheckText => FramingFields.IsVisible && CodeCheckFields.IsVisible ? CodeCheckHeadline.Text ?? string.Empty : string.Empty;

    /// <summary>The code check's citation line for the selected opening.</summary>
    public string CodeCheckCitationText => FramingFields.IsVisible && CodeCheckFields.IsVisible ? CodeCheckCitation.Text ?? string.Empty : string.Empty;

    /// <summary>The code check's interpolation line for the selected opening, empty unless its span was interpolated by a footnote.</summary>
    public string CodeCheckInterpolationText
        => FramingFields.IsVisible && CodeCheckFields.IsVisible && CodeCheckInterpolation.IsVisible ? CodeCheckInterpolation.Text ?? string.Empty : string.Empty;

    /// <summary>The code check's working: band trace, footnotes, source.</summary>
    public string CodeCheckWorkingText => CodeCheckDetails.Text ?? string.Empty;

    /// <summary>Every wall's bracing result for the design on screen, computed now.</summary>
    public ImmutableArray<WallBracingCheck> BracingChecks => BracingCheck.Of(Editor.Sketch, Packs);

    /// <summary>The bracing check's headline for the selected wall (or the selected opening's), empty when neither is selected.</summary>
    public string BracingText => FramingFields.IsVisible && BracingFields.IsVisible ? BracingHeadline.Text ?? string.Empty : string.Empty;

    /// <summary>The bracing check's citation line.</summary>
    public string BracingCitationText => FramingFields.IsVisible && BracingFields.IsVisible ? BracingCitation.Text ?? string.Empty : string.Empty;

    /// <summary>The bracing check's working: the base row, each factor, each segment's contribution.</summary>
    public string BracingWorkingText => BracingDetails.Text ?? string.Empty;

    /// <summary>The segment lines in the Bracing block, start to end: "1. wall start to Window 1, 2'-6"".</summary>
    public IReadOnlyList<string> BracingSegmentTexts => BracingFields.IsVisible ? [.. _bracingLabels.Select(label => label.Text ?? string.Empty)] : [];

    /// <summary>The method picker of each segment, start to end.</summary>
    public IReadOnlyList<ComboBox> BracingPickers => BracingFields.IsVisible ? _bracingPickers : [];

    /// <summary>The Edit menu's entry for the code and site.</summary>
    public MenuItem CodeMenuEntry => CodeMenuItem;

    /// <summary>The code and site window, when open.</summary>
    public CodeWindow? CodeSite => _codeWindow;

    static readonly Length[] SpacingChoices =
    [
        .. MaterialsLibrary.Shipped.SpacingsFor("Wall").Select(spacing => spacing.Spacing)
            .Append(FramingOptions.DefaultSpacing)
            .Distinct()
            .Order(),
    ];

    static readonly string SpacingTip =
        "Spacings the library carries for walls: "
        + string.Join(", ", MaterialsLibrary.Shipped.SpacingsFor("Wall").Select(spacing => $"{spacing.Name} ({spacing.Source.ShortForm})"))
        + ". Saved with the wall; 16\" is napkin's design default, not a code requirement.";

    /// <summary>What a table's value for "supports" reads as in the picker: its words, dashes as spaces.</summary>
    public static string SupportsText(string value) => value.Replace('-', ' ');

    /// <summary>Opens the code and site window, or brings the open one forward.</summary>
    public CodeWindow OpenCode()
    {
        if (_codeWindow is null)
        {
            _codeWindow = new CodeWindow
            {
                ApplyRequest = (request, what) => Editor.Apply(request, what),
                Packs = Packs,
                PackRoots = _packRoots,
            };
            _codeWindow.Closed += (_, _) => _codeWindow = null;
        }

        _codeWindow.ShowDesign(CurrentDesign);
        _codeWindow.Show(this);
        _codeWindow.Activate();
        return _codeWindow;
    }

    void OnCodeClicked(object? sender, RoutedEventArgs e) => OpenCode();

    void OnEnterRowClicked(object? sender, RoutedEventArgs e) => OpenEnteredForm(EnteredFormMode.Enter);

    void OnEnterAgainClicked(object? sender, RoutedEventArgs e) => OpenEnteredForm(EnteredFormMode.EnterAgain);

    void OnEditRowClicked(object? sender, RoutedEventArgs e) => OpenEnteredForm(EnteredFormMode.Edit);

    void OnRemoveRowClicked(object? sender, RoutedEventArgs e) => RemoveEnteredRow();

    /// <summary>Opens the form for a header row for the opening the Code check block is showing, or brings the open one forward.</summary>
    public EnteredHeaderWindow? OpenEnteredForm(EnteredFormMode mode)
    {
        if (_checkedOpening is not { } opening)
        {
            return null;
        }

        _enteredWindow?.Close();
        _enteredWindow = new EnteredHeaderWindow
        {
            Live = () => (Editor.Sketch, Packs),
            Apply = (request, what) => Editor.Apply(request, what) is Succeeded,
            RememberName = name => Settings.Update(settings => settings with { EnteredBy = name }),
            DefaultName = Settings.Current.EnteredBy ?? Environment.UserName,
            HeaderChoices = HeaderChoices,
        };
        EnteredHeaderWindow form = _enteredWindow;
        form.Closed += (_, _) =>
        {
            if (ReferenceEquals(_enteredWindow, form))
            {
                _enteredWindow = null;
            }
        };
        if (!form.Open(opening, mode))
        {
            _enteredWindow = null;
            return null;
        }

        form.Show(this);
        form.Activate();
        return form;
    }

    void OnEnterBracingClicked(object? sender, RoutedEventArgs e) => OpenEnteredBracingForm(EnteredFormMode.Enter);

    void OnEnterBracingAgainClicked(object? sender, RoutedEventArgs e) => OpenEnteredBracingForm(EnteredFormMode.EnterAgain);

    void OnEditBracingClicked(object? sender, RoutedEventArgs e) => OpenEnteredBracingForm(EnteredFormMode.Edit);

    void OnRemoveBracingClicked(object? sender, RoutedEventArgs e) => RemoveEnteredBracing();

    /// <summary>Opens the form for a bracing check for the wall the Bracing block is showing, or replaces the open one.</summary>
    public EnteredBracingWindow? OpenEnteredBracingForm(EnteredFormMode mode)
    {
        if (_checkedWall is not { } wall)
        {
            return null;
        }

        _enteredBracingWindow?.Close();
        _enteredBracingWindow = new EnteredBracingWindow
        {
            Live = () => (Editor.Sketch, Packs),
            Apply = (request, what) => Editor.Apply(request, what) is Succeeded,
            RememberName = name => Settings.Update(settings => settings with { EnteredBy = name }),
            DefaultName = Settings.Current.EnteredBy ?? Environment.UserName,
        };
        EnteredBracingWindow form = _enteredBracingWindow;
        form.Closed += (_, _) =>
        {
            if (ReferenceEquals(_enteredBracingWindow, form))
            {
                _enteredBracingWindow = null;
            }
        };
        if (!form.Open(wall, mode))
        {
            _enteredBracingWindow = null;
            return null;
        }

        form.Show(this);
        form.Activate();
        return form;
    }

    /// <summary>Removes the entered bracing check from the wall the Bracing block is showing; one undo step.</summary>
    public void RemoveEnteredBracing()
    {
        if (_checkedWall is not { } id || Editor.Sketch.Find(id) is not Box { EnteredBracing: not null } box)
        {
            return;
        }

        Editor.Apply(new SetEnteredBracing(id, null), $"Removed the bracing check entered by hand for {new Wall(box).Name}");
    }

    /// <summary>Removes the entered header row from the opening the Code check block is showing; one undo step.</summary>
    public void RemoveEnteredRow()
    {
        if (_checkedOpening is not { } id || Opening.Find(Editor.Sketch.After(), id) is not { } opening || opening.Box.EnteredHeader is null)
        {
            return;
        }

        Editor.Apply(new SetEnteredHeader(id, null), $"Removed the header row entered by hand for {opening.Name}");
    }

    SitePlanWindow? _siteWindow;

    /// <summary>The site plan window, when it is open.</summary>
    public SitePlanWindow? SitePlanSite => _siteWindow;

    /// <summary>Project → Site plan…, for the GUI suite.</summary>
    public MenuItem SitePlanMenuEntry => SitePlanMenuItem;

    /// <summary>Opens Project → Site plan (permit-set §5), or brings it forward.</summary>
    public SitePlanWindow OpenSitePlan()
    {
        if (_siteWindow is null)
        {
            _siteWindow = new SitePlanWindow
            {
                ApplyRequest = (request, what) => Editor.Apply(request, what),
                SiteLayer = () => (Editor.LayerNamed(BuildingLayers.Site, out Request? add), add),
                AddUnderlay = (bytes, name) => Editor.AddUnderlay(bytes, name),
                ArmCalibration = done =>
                {
                    Activate();
                    DrawingCanvas.ArmCalibration(done);
                },
            };
            _siteWindow.Closed += (_, _) => _siteWindow = null;
        }

        _siteWindow.ShowDesign(CurrentDesign);
        _siteWindow.Show(this);
        _siteWindow.Activate();
        return _siteWindow;
    }

    void OnSitePlanClicked(object? sender, RoutedEventArgs e) => OpenSitePlan();

    /// <summary>Takes the results now on screen as the ones later changes are measured from.</summary>
    void ResetRecompute()
    {
        _checksShown = CodeCheck.Of(Editor.Sketch, Packs);
        _bracingShown = BracingCheck.Of(Editor.Sketch, Packs);
        _decksShown = DeckCheck.Of(Editor.Sketch, Packs);
        _codeShown = Packs.Resolve(Editor.Sketch.Code).Pack?.Code;
    }

    /// <summary>
    /// Recomputes every header (total, design §7.3) and, when any result changed since the last
    /// message, says so with that message: "Header for Window 1 changed: (1) 2x8 → (2) 2x10 (Table …)".
    /// </summary>
    /// <returns>Whether it put a new message up (which has then been shown).</returns>
    bool SayRecompute()
    {
        if (_sayingRecompute)
        {
            return false;
        }

        ImmutableArray<OpeningCheck> now = CodeCheck.Of(Editor.Sketch, Packs);
        ImmutableArray<WallBracingCheck> bracing = BracingCheck.Of(Editor.Sketch, Packs);
        ImmutableArray<DeckChecks> decks = DeckCheck.Of(Editor.Sketch, Packs);
        AdoptedCodeRef? code = Packs.Resolve(Editor.Sketch.Code).Pack?.Code;
        List<string> changes = [];

        // A switch of the code (or of its revision) is a total recompute of every result: say how
        // many changed, how many became flagged and how many can no longer be computed (#19, #39).
        if (code != _codeShown)
        {
            changes.Add(CodeCheck.SwitchSummary(code, CodeCheck.Report(_checksShown, now), BracingCheck.Report(_bracingShown, bracing), DeckCheck.Report(_decksShown, decks)));
        }

        changes.AddRange(BracingCheck.Changes(_bracingShown, bracing));
        changes.AddRange(CodeCheck.Changes(_checksShown, now));
        changes.AddRange(DeckCheck.Changes(_decksShown, decks));
        changes.AddRange(BracingCheck.Unassigned(_bracingShown, bracing));
        _checksShown = now;
        _bracingShown = bracing;
        _decksShown = decks;
        _codeShown = code;
        if (changes.Count == 0)
        {
            return false;
        }

        EditMessage? last = Editor.LastMessage;
        string text = string.Join(" ", (last is null ? [] : new[] { last.Text }).Concat(changes));
        _sayingRecompute = true;
        try
        {
            Editor.Show(last is null
                ? EditMessage.Plain(EditSeverity.Hint, text)
                : last with { Text = text, Severity = last.Severity == EditSeverity.Problem ? EditSeverity.Problem : EditSeverity.Hint });
        }
        finally
        {
            _sayingRecompute = false;
        }

        return true;
    }

    /// <summary>Fills the panel's framing part for a wall or an opening, or hides it for anything else.</summary>
    void ShowFraming(Box box)
    {
        // The wall as it will be; a demolished wall or opening, as it is (renovation-sketches §6.1).
        Sketch view = box.Phase == Phase.Demolish ? Editor.Sketch.Before() : Editor.Sketch.After();
        ImmutableArray<OpeningCheck> checks = CodeCheck.OfView(view, Packs);
        WallFraming? framing = FramingList.For(view, box.Id, MaterialsLibrary.Shipped, CodeCheck.Framing(checks, MaterialsLibrary.Shipped));
        FramingFields.IsVisible = framing is not null;
        if (framing is null)
        {
            return;
        }

        string Text(Length length) => length.Format(Editor.LabelFormat).Text;
        Wall wall = framing.Wall;
        OpeningFraming? opening = framing.Openings.FirstOrDefault(candidate => candidate.Opening.Id == box.Id);
        OpeningCheck? check = opening is null ? null : checks.FirstOrDefault(candidate => candidate.Opening.Id == box.Id);

        FramingHeadline.Text = opening is { } o
            ? $"{o.Opening.Name}: a {(o.Opening.Kind == OpeningKind.Door ? "door" : "window")} in {wall.Name}, "
              + $"{Text(o.Opening.Width)} × {Text(o.Opening.Height)} rough opening, sill {Text(o.Opening.Sill)}, "
              + $"{Text(o.Opening.Offset)} along. Header {Text(o.HeaderLength)} long in {Text(o.HeaderRoom)} of room"
              + (check?.Result is HeaderResult.Sized ? "." : check?.Result is HeaderResult.Entered ? ": entered by hand." : check?.NotChecked is not null ? ": your choice." : ": not yet sized.")
            : $"{wall.Name}: a wall of {framing.Stock?.Name ?? "no library"} studs, {Text(wall.Length)} long, "
              + $"{Text(wall.Thickness)} thick, {Text(wall.Height)} tall.";

        List<string> lines = [$"Framing of {wall.Name}: {framing.Summary}."];
        foreach (OpeningFraming each in framing.Openings)
        {
            lines.Add($"{each.Opening.Name}: {(each.Opening.Kind == OpeningKind.Door ? "door" : "window")}, "
                      + $"{Text(each.Opening.Width)} × {Text(each.Opening.Height)}, sill {Text(each.Opening.Sill)}, {Text(each.Opening.Offset)} along");
        }

        // A wall already there or coming out: what is new material and what comes out (§6.3).
        if (wall.Box.Phase != Phase.New && FramingDiff.Of(Editor.Sketch, MaterialsLibrary.Shipped, Packs).FirstOrDefault(diff => diff.Wall.Id == wall.Id) is { Changes: true } diff)
        {
            lines.Add($"{wall.Name} ({PhaseCommand.Word(wall.Box.Phase)}): {diff.Sentence}{(diff.FromExisting && !diff.Out.IsEmpty ? $", {diff.Assumption}" : string.Empty)}.");
        }

        FramingReadout.Text = string.Join("\n", lines);
        FramingProblems.IsVisible = !framing.Problems.IsEmpty && !framing.Pieces.IsEmpty;
        FramingProblems.Text = string.Join("\n", framing.Problems);
        FramingNotes.Text = string.Join("\n", framing.Notes);

        ShowCodeCheck(check);
        ShowSupports(opening is null ? wall : null);
        ShowWallType(opening is null ? wall : null);
        ShowBracing(wall);

        _fillingSpacing = true;
        try
        {
            StudSpacingBox.ItemsSource = SpacingChoices.Select(FramingList.SpacingWords).ToArray();
            StudSpacingBox.SelectedIndex = Array.IndexOf(SpacingChoices, framing.Spacing);
            ToolTip.SetTip(StudSpacingBox, SpacingTip);
        }
        finally
        {
            _fillingSpacing = false;
        }
    }

    void ShowCodeCheck(OpeningCheck? check)
    {
        CodeCheckFields.IsVisible = check is not null;
        _checkedOpening = check?.Opening.Id;
        if (check is null)
        {
            return;
        }

        CodeCheck.EnteredOffer offer = CodeCheck.OfferFor(check);
        EnterRowButton.IsVisible = offer == CodeCheck.EnteredOffer.Enter;
        EnterAgainButton.IsVisible = offer == CodeCheck.EnteredOffer.EnterAgainOrRemove;
        EditRowButton.IsVisible = offer == CodeCheck.EnteredOffer.EditOrRemove;
        RemoveRowButton.IsVisible = offer is CodeCheck.EnteredOffer.EditOrRemove or CodeCheck.EnteredOffer.EnterAgainOrRemove or CodeCheck.EnteredOffer.RemoveOnly;
        EnteredRowButtons.IsVisible = offer != CodeCheck.EnteredOffer.None;

        CheckWords words = CodeCheck.Words(check, MaterialsLibrary.Shipped);
        CodeCheckHeadline.Text = words.Headline;
        CodeCheckCitation.Text = words.Citation;
        CodeCheckCitation.IsVisible = words.Citation.Length > 0;
        CodeCheckInterpolation.Text = words.Interpolation;
        CodeCheckInterpolation.IsVisible = words.Interpolation.Length > 0;
        CodeCheckDetails.Text = words.Details;
        CodeCheckWorking.IsVisible = words.Details.Length > 0;
        ToolTip.SetTip(CodeCheckCitation, words.Details.Length > 0 ? words.Details : null);
    }

    /// <summary>
    /// The Bracing block for a wall (the selected one, or the selected opening's): each segment with
    /// its length and a method picker (the adopted code's methods; disabled with why when there are
    /// none), and the check's result in plain words with its citation.
    /// </summary>
    void ShowBracing(Wall wall)
    {
        WallLine line = WallLine.Of(Editor.Sketch, wall);
        CodeResolution code = Packs.Resolve(Editor.Sketch.Code);
        ImmutableArray<BracingMethod> methods = BracingCheck.Methods(code.Pack);
        WallBracingCheck check = BracingCheck.Check(Editor.Sketch, line, code);
        BracingResult result = check.Result;
        BracingFields.IsVisible = true;
        _checkedWall = wall.Id;
        CodeCheck.EnteredOffer offer = BracingCheck.OfferFor(check);
        EnterBracingButton.IsVisible = offer == CodeCheck.EnteredOffer.Enter;
        EnterBracingAgainButton.IsVisible = offer == CodeCheck.EnteredOffer.EnterAgainOrRemove;
        EditBracingButton.IsVisible = offer == CodeCheck.EnteredOffer.EditOrRemove;
        RemoveBracingButton.IsVisible = offer is CodeCheck.EnteredOffer.EditOrRemove or CodeCheck.EnteredOffer.EnterAgainOrRemove or CodeCheck.EnteredOffer.RemoveOnly;
        EnteredBracingButtons.IsVisible = offer != CodeCheck.EnteredOffer.None;
        string tip = methods.IsEmpty
            ? code.Pack is null
                ? $"No code selected: choose one under {CodeCheck.WhereToChoose} first."
                : BracingCheck.NoProvisionsTip(code.Pack.Code.ShortName)
            : "The bracing already on this segment, as the adopted code names its methods. Not braced until you choose; napkin never assumes it.";

        _fillingBracing = true;
        try
        {
            while (_bracingPickers.Count > line.Segments.Length)
            {
                BracingSegments.Children.RemoveAt(BracingSegments.Children.Count - 1);
                _bracingPickers.RemoveAt(_bracingPickers.Count - 1);
                _bracingLabels.RemoveAt(_bracingLabels.Count - 1);
            }

            while (_bracingPickers.Count < line.Segments.Length)
            {
                int index = _bracingPickers.Count;
                // The segment's words above its picker, so neither squeezes the other in a narrow panel.
                TextBlock label = new() { FontSize = 11, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
                ComboBox picker = new()
                {
                    FontSize = 12,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                    Margin = new Avalonia.Thickness(12, 1, 0, 2),
                    Tag = index,
                };
                Avalonia.Automation.AutomationProperties.SetName(picker, $"Bracing method, segment {index + 1}");
                picker.SelectionChanged += OnBracingChanged;
                StackPanel row = new();
                row.Children.Add(label);
                row.Children.Add(picker);
                BracingSegments.Children.Add(row);
                _bracingPickers.Add(picker);
                _bracingLabels.Add(label);
            }

            foreach (WallSegment segment in line.Segments)
            {
                _bracingLabels[segment.Index].Text = $"{segment.Index + 1}. {segment.Label}, {segment.Length.Format(Editor.LabelFormat).Text}";
                List<string> items = [BracingCheck.NotBraced, .. methods.Select(method => method.Name)];
                int selected = segment.Method is null ? 0 : methods.Select(method => method.Id).ToList().IndexOf(segment.Method) + 1;
                if (segment.Method is not null && selected == 0)
                {
                    // A method this code does not have (another pack's) is shown as it is, not dropped.
                    items.Add(BracingCheck.NotInThisCode(segment.Method));
                    selected = items.Count - 1;
                }

                ComboBox picker = _bracingPickers[segment.Index];
                picker.ItemsSource = items.ToArray();
                picker.SelectedIndex = selected;
                picker.IsEnabled = !methods.IsEmpty;
                ToolTip.SetTip(picker, tip);
            }
        }
        finally
        {
            _fillingBracing = false;
        }

        CheckWords words = BracingCheck.Words(check);
        BracingHeadline.Text = line.Segments.IsEmpty ? $"{words.Headline} ({wall.Name} has no solid segment to brace.)" : words.Headline;
        BracingHeadline.Foreground = result is BracingResult.Fails or BracingResult.OutOfScope
            ? this.FindResource("SystemErrorTextColor") is Avalonia.Media.Color error ? new Avalonia.Media.SolidColorBrush(error) : null
            : null;
        if (BracingHeadline.Foreground is null)
        {
            BracingHeadline.ClearValue(TextBlock.ForegroundProperty);
        }

        BracingCitation.Text = words.Citation;
        BracingCitation.IsVisible = words.Citation.Length > 0;
        BracingDetails.Text = words.Details;
        BracingWorking.IsVisible = words.Details.Length > 0;
        ToolTip.SetTip(BracingCitation, words.Details.Length > 0 ? words.Details : null);
    }

    void OnBracingChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_fillingBracing || sender is not ComboBox { Tag: int index, SelectedIndex: >= 0 and var chosen })
        {
            return;
        }

        ImmutableArray<BracingMethod> methods = BracingCheck.Methods(Packs.Resolve(Editor.Sketch.Code).Pack);
        if (chosen == 0)
        {
            SetSegmentBracing(index, null);
        }
        else if (chosen - 1 < methods.Length)
        {
            SetSegmentBracing(index, methods[chosen - 1].Id);
        }
    }

    /// <summary>
    /// Assigns a bracing method (null: not braced) to segment <paramref name="index"/> of the
    /// selected wall, or of the selected opening's wall; one undo step.
    /// </summary>
    public void SetSegmentBracing(int index, string? method)
    {
        if (SelectedWall() is not { } wall)
        {
            return;
        }

        WallLine line = WallLine.Of(Editor.Sketch, wall);
        // "Not braced" on a segment whose merged parts disagreed still writes: it clears the stale choices.
        if (index < 0 || index >= line.Segments.Length
            || (line.Segments[index].Method == method && line.Segments[index].Origin != AssignmentOrigin.MergedConflict))
        {
            return;
        }

        WallSegment segment = line.Segments[index];
        string? name = method is null ? null : BracingCheck.Methods(Packs.Resolve(Editor.Sketch.Code).Pack).FirstOrDefault(m => m.Id == method)?.Name ?? method;
        WallInputs inputs = (wall.Box.WallInputs ?? new WallInputs(null, null)) with { Bracing = line.Assign(index, method) };
        Editor.Apply(
            new SetWallInputs(wall.Id, inputs),
            method is null
                ? $"Cleared the bracing on {wall.Name}'s segment {segment.Label}"
                : $"Braced {wall.Name}'s segment {segment.Label} with {name}");
    }

    /// <summary>The supports picker for a selected wall: the adopted code's table values, or disabled with why.</summary>
    void ShowSupports(Wall? wall)
    {
        SupportsRow.IsVisible = wall is not null;
        if (wall is null)
        {
            return;
        }

        CodeResolution code = Packs.Resolve(Editor.Sketch.Code);
        ImmutableArray<string> values = CodeCheck.SupportsChoices(code.Pack, CodeCheck.KindOf(wall));
        string? chosen = wall.Box.WallInputs?.Supports;
        List<string> items = ["not chosen", .. values.Select(SupportsText)];
        if (chosen is not null && !values.Contains(chosen))
        {
            // A value the current code's table does not declare (another pack's) is shown as it is, not dropped.
            items.Add($"{SupportsText(chosen)} (not in this code's table)");
        }

        _fillingSupports = true;
        try
        {
            SupportsBox.ItemsSource = items.ToArray();
            SupportsBox.SelectedIndex = chosen is null ? 0 : values.Contains(chosen) ? values.IndexOf(chosen) + 1 : items.Count - 1;
            SupportsBox.IsEnabled = !values.IsEmpty;
            ToolTip.SetTip(
                SupportsBox,
                values.IsEmpty
                    ? code.Pack is null
                        ? $"No code selected: choose one under {CodeCheck.WhereToChoose} first."
                        : CodeCheck.NoHeaderTableTip(code.Pack.Code.ShortName)
                    : "What this wall carries, as the adopted code's header table names it. napkin never assumes it.");
        }
        finally
        {
            _fillingSupports = false;
        }
    }

    void OnSupportsChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_fillingSupports || SupportsBox.SelectedIndex < 0)
        {
            return;
        }

        ImmutableArray<string> values = SelectedWall() is { } selected
            ? CodeCheck.SupportsChoices(Packs.Resolve(Editor.Sketch.Code).Pack, CodeCheck.KindOf(selected))
            : [];
        int index = SupportsBox.SelectedIndex;
        if (index == 0)
        {
            SetWallSupports(null);
        }
        else if (index - 1 < values.Length)
        {
            SetWallSupports(values[index - 1]);
        }
    }

    /// <summary>The wall selected, or the wall the selected opening is in.</summary>
    Wall? SelectedWall()
        => Editor.OnlySelectedBox is not { } box ? null
            : Wall.Is(Editor.Sketch, box) ? new Wall(box)
            : Opening.Find(Editor.Sketch, box.Id)?.Wall;

    /// <summary>Says what the selected wall supports (null for "not chosen"); one undo step.</summary>
    public void SetWallSupports(string? supports)
    {
        if (SelectedWall() is not { } wall || wall.Box.WallInputs?.Supports == supports)
        {
            return;
        }

        WallInputs inputs = (wall.Box.WallInputs ?? new WallInputs(null, null)) with { Supports = supports };
        Editor.Apply(
            new SetWallInputs(wall.Id, inputs),
            supports is null ? $"Cleared what {wall.Name} supports" : $"Set {wall.Name} to support {SupportsText(supports)}");
    }

    void OnStudSpacingChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_fillingSpacing || StudSpacingBox.SelectedIndex < 0 || StudSpacingBox.SelectedIndex >= SpacingChoices.Length)
        {
            return;
        }

        SetStudSpacing(SpacingChoices[StudSpacingBox.SelectedIndex]);
    }

    /// <summary>Frames the selected wall (or the selected opening's) at this spacing; saved with it, one undo step.</summary>
    public void SetStudSpacing(Length spacing)
    {
        if (SelectedWall() is not { } wall)
        {
            return;
        }

        Length now = wall.Box.WallInputs?.StudSpacing ?? FramingOptions.DefaultSpacing;
        if (now == spacing && wall.Box.WallInputs?.StudSpacing is not null)
        {
            return;
        }

        WallInputs inputs = (wall.Box.WallInputs ?? new WallInputs(null, null)) with { StudSpacing = spacing };
        Editor.Apply(new SetWallInputs(wall.Id, inputs), $"Set {wall.Name}'s studs at {FramingList.SpacingWords(spacing)}");
    }
}
