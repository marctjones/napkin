using System.Collections.Immutable;

using Napkin.Core.Geometry;
using Napkin.Core.RulesEngine;

namespace Napkin.Modules.Building;

/// <summary>One wall's line and its bracing result.</summary>
/// <param name="Line">The wall line: its segments and their methods.</param>
/// <param name="Result">What the adopted code's bracing provisions say about it.</param>
public sealed record WallBracingCheck(WallLine Line, BracingResult Result)
{
    /// <summary>The wall.</summary>
    public Wall Wall => Line.Wall;

    /// <summary>
    /// The check a person entered for this wall that no longer applies, and which of its inputs
    /// moved (docs/design/manual-code-values.md §6.4); null when there is none. The result beside it
    /// is the engine's own: a stale check never shows a number.
    /// </summary>
    public StaleBracing? Stale { get; init; }

    /// <summary>
    /// The check a person entered for this wall, now that napkin's own provisions answer it (§5.2):
    /// the result beside it is napkin's, never the check's. Null when there is none.
    /// </summary>
    public EnteredBracing? Superseded { get; init; }
}

/// <summary>An entered bracing check that no longer applies, and what moved since it was entered (manual-code-values §6.4).</summary>
/// <param name="Row">The check.</param>
/// <param name="Moved">Each input that differs from what the check was entered for, in the order §6.1 lists them.</param>
public sealed record StaleBracing(EnteredBracing Row, ValueList<MovedInput> Moved);

/// <summary>
/// The wall-bracing check (issue #39, docs/building.md): every wall line checked by the rules
/// engine against the project's adopted code and site. Pure and total like <see cref="CodeCheck"/>:
/// the same sketch and packs give the same results, every wall every time, and nothing is stored.
/// </summary>
public static class BracingCheck
{
    /// <summary>Every wall's bracing result.</summary>
    public static ImmutableArray<WallBracingCheck> Of(Sketch sketch, CodePacks packs)
    {
        ArgumentNullException.ThrowIfNull(sketch);
        ArgumentNullException.ThrowIfNull(packs);
        CodeResolution code = packs.Resolve(sketch.Code);
        return [.. WallLine.All(sketch).Select(line => Check(sketch, line, code))];
    }

    /// <summary>
    /// One wall line's check: the engine's own answer, or a bracing check a person entered by hand
    /// (manual-code-values §3.5, §5.1). An entered check is consulted only where napkin has nothing —
    /// a pack chosen with no bracing provisions — and only while every input it was entered for is
    /// exactly the live one. Wherever provisions exist, napkin's answer stands and the check is
    /// superseded (§5.2); it is never an override (§5.3).
    /// </summary>
    public static WallBracingCheck Check(Sketch sketch, WallLine line, CodeResolution code)
    {
        ArgumentNullException.ThrowIfNull(sketch);
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(code);
        BracingResult engine = For(sketch, line, code);
        if (line.Wall.Box.EnteredBracing is not { } row)
        {
            return new WallBracingCheck(line, engine);
        }

        ValueList<MovedInput> moved = Moved(sketch, line, code, row);
        return engine switch
        {
            BracingResult.NoData { Reason: BracingNoDataReason.NoBracingProvisions } when moved.Count == 0 => new WallBracingCheck(line, Entered(row)),
            BracingResult.NoData => new WallBracingCheck(line, engine) { Stale = new StaleBracing(row, moved) },

            // Passes, Fails, OutOfScope, or InputMissing for the provisions' own input: each means
            // napkin has provisions for this code.
            _ => new WallBracingCheck(line, engine) { Superseded = row },
        };
    }

    /// <summary>What the Bracing block offers a person to do about an entered check (manual-code-values §5.1, §6.4).</summary>
    public static CodeCheck.EnteredOffer OfferFor(WallBracingCheck check)
    {
        ArgumentNullException.ThrowIfNull(check);
        if (check.Wall.Box.EnteredBracing is null)
        {
            return check.Result is BracingResult.NoData { Reason: BracingNoDataReason.NoBracingProvisions } ? CodeCheck.EnteredOffer.Enter : CodeCheck.EnteredOffer.None;
        }

        return check.Result is BracingResult.Entered ? CodeCheck.EnteredOffer.EditOrRemove
            : check.Stale is not null ? CodeCheck.EnteredOffer.EnterAgainOrRemove
            : CodeCheck.EnteredOffer.RemoveOnly;
    }

    /// <summary>
    /// The inputs a check typed now would be entered for: the same live values <see cref="Moved"/>
    /// compares, so a check built from them is live the moment it is saved. Null when there is no pack.
    /// </summary>
    /// <param name="sketch">The design.</param>
    /// <param name="line">The wall line the check is for.</param>
    /// <param name="code">The project's resolved code.</param>
    public static EnteredBracingInputs? EnteredInputs(Sketch sketch, WallLine line, CodeResolution code)
    {
        ArgumentNullException.ThrowIfNull(sketch);
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(code);
        if (code.Pack is not { } pack)
        {
            return null;
        }

        SiteValues site = sketch.Site;
        return new EnteredBracingInputs(
            pack.Manifest.Id,
            line.Wall.Length,
            line.Wall.Height,
            [.. line.Segments.Select(segment => segment.Length)],
            site.GroundSnowLoadPsf,
            site.UltimateWindSpeedMph,
            site.SeismicDesignCategory,
            site.FrostDepth,
            site.BuildingWidth,
            site.RoofLiveLoadPsf);
    }

    /// <summary>
    /// The form's read-only "This wall" text: the wall, its length and height, each segment's
    /// length, the six site values as entered or "not entered", and the pack.
    /// </summary>
    public static string ThisWallWords(Wall wall, EnteredBracingInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(wall);
        ArgumentNullException.ThrowIfNull(inputs);
        string[] parts =
        [
            $"{wall.Name}, {CodeCheck.LengthWords(inputs.WallLength)} long, {CodeCheck.LengthWords(inputs.WallHeight)} high",
            $"segments {SegmentWords(inputs.SegmentLengths)}",
            $"ground snow load {CodeCheck.Psf(inputs.GroundSnowLoadPsf)}",
            $"wind {CodeCheck.Mph(inputs.UltimateWindSpeedMph)}",
            $"seismic {inputs.SeismicDesignCategory ?? CodeCheck.NotEnteredWords}",
            $"frost depth {CodeCheck.LengthWords(inputs.FrostDepth)}",
            $"building width {CodeCheck.LengthWords(inputs.BuildingWidth)}",
            $"roof live load {CodeCheck.Psf(inputs.RoofLiveLoadPsf)}",
            $"under {inputs.Pack}",
        ];
        return string.Join(" · ", parts);
    }

    /// <summary>The fixed text at the top of the bracing entry form (manual-code-values "How to use it", §3.5).</summary>
    public const string EnteredFormIntro =
        "You are typing two lengths from your own copy of the code into this project: the braced length the code requires of this wall, "
        + "as you work it out, and the braced length this wall provides, as you count it. napkin works out neither; it only compares the two. "
        + "napkin will use them for this wall only, label them " + EnteredRow.Tag + " wherever they appear, and stop using them the moment "
        + "the wall, an opening in it, the site values or the adopted code change. napkin does not check them. Apply your state's amendments yourself.";

    /// <summary>What the form says about the lengths it records (§2.1): as they are, including "not entered".</summary>
    public const string EnteredFormSiteNote =
        "The wall's lengths and the site values are recorded as they are, including any not entered; a change to one of them, even one now entered, makes the check stop applying.";

    /// <summary>
    /// The sentence under a stale bracing check: "The check ENTERED BY HAND by A. Person on 2026-09-27
    /// no longer applies: the wall's segment lengths moved from … to …. Enter the check again, or remove it."
    /// </summary>
    public static string StaleText(StaleBracing stale)
    {
        ArgumentNullException.ThrowIfNull(stale);
        return $"The check {EnteredRow.Tag} by {By(stale.Row)} no longer applies: {string.Join("; ", stale.Moved)}. Enter the check again, or remove it.";
    }

    /// <summary>
    /// "napkin now answers this from its own provisions. The check ENTERED BY HAND by A. Person on
    /// 2026-09-27 said braced 10'-0" of 6'-6" required; remove it." (§5.2).
    /// </summary>
    public static string SupersededText(EnteredBracing row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return $"napkin now answers this from its own provisions. The check {EnteredRow.Tag} by {By(row)} said "
               + $"braced {Show(row.Provided)} of {Show(row.Required)} required; remove it.";
    }

    private static string By(EnteredBracing row) => $"{row.EnteredBy} on {row.EnteredOn.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}";

    private static BracingResult.Entered Entered(EnteredBracing row)
        => new(
            row.Required,
            row.Provided,
            new EnteredRow(
                row.Citation.Code,
                row.Citation.Table,
                row.Citation.Location,
                row.Citation.Notes,
                row.EnteredBy,
                row.EnteredOn,
                row.For.Pack,
                new ValueList<string>([.. Recorded(row.For).Select(input => $"{CodeCheck.Input(input.Name)}: {input.Words}")])));

    /// <summary>
    /// Every input an entered check records, with what it was, in the order §6.1 lists them: the
    /// pack, the wall's length and height, its segment lengths and the six site values.
    /// </summary>
    private static IEnumerable<(string Name, string Words)> Recorded(EnteredBracingInputs was)
    {
        yield return ("pack", $"pack {was.Pack}");
        yield return ("wallLength", CodeCheck.LengthWords(was.WallLength));
        yield return ("wallHeight", CodeCheck.LengthWords(was.WallHeight));
        yield return ("segmentLengths", SegmentWords(was.SegmentLengths));
        yield return ("groundSnowLoad", CodeCheck.Psf(was.GroundSnowLoadPsf));
        yield return ("ultimateWindSpeed", CodeCheck.Mph(was.UltimateWindSpeedMph));
        yield return ("seismicDesignCategory", was.SeismicDesignCategory ?? CodeCheck.NotEnteredWords);
        yield return ("frostDepth", CodeCheck.LengthWords(was.FrostDepth));
        yield return ("buildingWidth", CodeCheck.LengthWords(was.BuildingWidth));
        yield return ("roofLiveLoad", CodeCheck.Psf(was.RoofLiveLoadPsf));
    }

    /// <summary>
    /// Which of a check's recorded inputs differ from the live ones, compared exactly, field by field
    /// (§6.1): another pack, a changed wall, an opening added or moved (the segment lengths), a site
    /// value going from not entered to entered.
    /// </summary>
    private static ValueList<MovedInput> Moved(Sketch sketch, WallLine line, CodeResolution code, EnteredBracing row)
    {
        SiteValues site = sketch.Site;
        EnteredBracingInputs was = row.For;
        ImmutableArray<Length> segments = [.. line.Segments.Select(segment => segment.Length)];

        // Compared as values, never as their words: a length 1/1024″ off still moved.
        (bool Same, string Now)[] live =
        [
            (code.Pack?.Manifest.Id == was.Pack, code.Pack is { } pack ? $"pack {pack.Manifest.Id}" : "no code"),
            (line.Wall.Length == was.WallLength, CodeCheck.LengthWords(line.Wall.Length)),
            (line.Wall.Height == was.WallHeight, CodeCheck.LengthWords(line.Wall.Height)),
            (segments.SequenceEqual(was.SegmentLengths), SegmentWords(segments)),
            (site.GroundSnowLoadPsf == was.GroundSnowLoadPsf, CodeCheck.Psf(site.GroundSnowLoadPsf)),
            (site.UltimateWindSpeedMph == was.UltimateWindSpeedMph, CodeCheck.Mph(site.UltimateWindSpeedMph)),
            (site.SeismicDesignCategory == was.SeismicDesignCategory, site.SeismicDesignCategory ?? CodeCheck.NotEnteredWords),
            (site.FrostDepth == was.FrostDepth, CodeCheck.LengthWords(site.FrostDepth)),
            (site.BuildingWidth == was.BuildingWidth, CodeCheck.LengthWords(site.BuildingWidth)),
            (site.RoofLiveLoadPsf == was.RoofLiveLoadPsf, CodeCheck.Psf(site.RoofLiveLoadPsf)),
        ];

        return new ValueList<MovedInput>(
        [
            .. Recorded(was).Zip(live)
                .Where(pair => !pair.Second.Same)
                .Select(pair => new MovedInput(pair.First.Name, pair.First.Words, pair.Second.Now)),
        ]);
    }

    private static string SegmentWords(ImmutableArray<Length> lengths)
        => lengths.IsEmpty ? "none" : string.Join(", ", lengths.Select(length => CodeCheck.LengthWords(length)));

    /// <summary>One wall line's result under a resolved code.</summary>
    public static BracingResult For(Sketch sketch, WallLine line, CodeResolution code)
    {
        ArgumentNullException.ThrowIfNull(sketch);
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(code);
        return code.Pack is { } pack
            ? RulesEngine.For(pack).CheckBracing(Request(sketch, line))
            : new BracingResult.NoData(BracingNoDataReason.NoPackSelected, null, code.Problem!);
    }

    /// <summary>The rules engine's question for a wall line: its length, the wall's height, its segments and methods, and the site.</summary>
    public static BracingRequest Request(Sketch sketch, WallLine line)
    {
        ArgumentNullException.ThrowIfNull(sketch);
        ArgumentNullException.ThrowIfNull(line);
        return new BracingRequest(
            new BracedWallLine(
                line.Wall.Length,
                line.Wall.Height,
                line.Segments.Select(s => new BracedSegment(s.Label, s.Length, s.Method)).ToValueList()),
            CodeCheck.Site(sketch.Site));
    }

    /// <summary>The methods a pack offers for a segment, in the pack's order; empty with no pack or no provisions.</summary>
    public static ImmutableArray<BracingMethod> Methods(LoadedPack? pack) => pack?.Bracing is { } b ? [.. b.Methods] : [];

    /// <summary>What a segment's picker offers first: no method, which is what napkin assumes until one is chosen.</summary>
    public const string NotBraced = "not braced";

    /// <summary>A segment's method that the adopted code does not have (another pack's), shown as it is: "zz-board (not in this code)".</summary>
    /// <param name="method">The method's id as the design stores it.</param>
    public static string NotInThisCode(string method) => $"{method} (not in this code)";

    /// <summary>The pickers' tooltip when the adopted code has no bracing methods to choose from.</summary>
    /// <param name="shortName">The code's short name ("CT 2022").</param>
    public static string NoProvisionsTip(string shortName)
        => $"{shortName} has no wall-bracing provisions loaded, so there is no method to choose (docs/rules-engine.md).";

    /// <summary>A passing line's headline: "Braced length 10'-0" of 6'-6" required: passes (ZZ-BRACE.1)."</summary>
    /// <param name="provided">The braced length.</param>
    /// <param name="required">The required length.</param>
    /// <param name="table">The section it is cited to.</param>
    public static string PassesText(Length provided, Length required, string table)
        => $"Braced length {Show(provided)} of {Show(required)} required: passes ({table}).";

    /// <summary>A failing line's headline: "Braced length 5'-0" of 6'-6" required: SHORT by 1'-6" (ZZ-BRACE.1)."</summary>
    /// <param name="provided">The braced length.</param>
    /// <param name="required">The required length.</param>
    /// <param name="shortfall">How much is missing.</param>
    /// <param name="table">The section it is cited to.</param>
    public static string FailsText(Length provided, Length required, Length shortfall, string table)
        => $"Braced length {Show(provided)} of {Show(required)} required: SHORT by {Show(shortfall)} ({table}).";

    /// <summary>The message bar's line when a wall's braced line comes to pass: "Wall 1's braced line now passes, braced 8'-0" of 6'-6" required (ZZ-BRACE.1)."</summary>
    /// <param name="wall">The wall's name.</param>
    /// <param name="provided">The braced length.</param>
    /// <param name="required">The required length.</param>
    /// <param name="table">The section it is cited to.</param>
    public static string NowPassesText(string wall, Length provided, Length required, string table)
        => $"{wall}'s braced line now {ShortPasses(provided, required, table)}.";

    /// <summary>The message bar's line when a wall's braced line comes to fail: "Wall 1's braced line is now SHORT by 1'-6", braced 5'-0" of 6'-6" required (ZZ-BRACE.1)."</summary>
    /// <param name="wall">The wall's name.</param>
    /// <param name="provided">The braced length.</param>
    /// <param name="required">The required length.</param>
    /// <param name="shortfall">How much is missing.</param>
    /// <param name="table">The section it is cited to.</param>
    public static string NowFailsText(string wall, Length provided, Length required, Length shortfall, string table)
        => $"{wall}'s braced line is now {ShortFails(provided, required, shortfall, table)}.";

    /// <summary>
    /// The result in plain words for the part panel: "Braced length 5'-0" of 6'-6" required: SHORT by
    /// 1'-6" (ZZ-BRACE.1)", the citation line, and the working behind it.
    /// </summary>
    public static CheckWords Words(BracingResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result switch
        {
            BracingResult.Passes p => new CheckWords(
                PassesText(p.Provided, p.Required, p.Citation.Table),
                p.Citation.ToString(),
                Details(p.Citation, p.Working),
                string.Empty),
            BracingResult.Fails f => new CheckWords(
                FailsText(f.Provided, f.Required, f.Shortfall, f.Citation.Table),
                f.Citation.ToString(),
                Details(f.Citation, f.Working),
                string.Empty),
            BracingResult.OutOfScope o => new CheckWords(
                $"This wall line is beyond what Section {o.Limit.Table} covers: {Limit(o.Explanation)} napkin stops here: get the bracing engineered.",
                $"Limit: {o.Limit}",
                Details(o.Limit, null),
                string.Empty),
            BracingResult.InputMissing m => new CheckWords(
                $"Not checked: {Named(m.Inputs)} {(m.Inputs.Count == 1 ? "is" : "are")} not entered, and napkin never assumes a value. "
                + $"Enter the site values under {CodeCheck.WhereToChoose}.",
                $"Section {m.Section}, {m.Code}",
                string.Empty,
                string.Empty),
            BracingResult.Entered e => new CheckWords(
                $"{EnteredRow.Tag} — " + (e.Meets ? PassesText(e.Provided, e.Required, e.Entry.Table) : FailsText(e.Provided, e.Required, e.Shortfall, e.Entry.Table)),
                e.Entry.ToString(),
                string.Join("\n", e.Entry.Inputs.Select(input => $"Entered for {input}").Concat(e.Entry.Notes is { } notes ? [$"Notes: {notes}"] : [])),
                string.Empty),

            // Only NoData is left: the union is closed at six (the reflection test holds it there).
            _ => NoDataWords((BracingResult.NoData)result),
        };
    }

    /// <summary>
    /// A wall line's check in plain words: <see cref="Words(BracingResult)"/>, and under a stale or
    /// superseded entered check the sentence that says so (manual-code-values §6.4, §5.2).
    /// </summary>
    public static CheckWords Words(WallBracingCheck check)
    {
        ArgumentNullException.ThrowIfNull(check);
        CheckWords words = Words(check.Result);
        return check.Stale is { } stale ? words with { Headline = $"{words.Headline} {StaleText(stale)}" }
            : check.Superseded is { } row ? words with { Headline = $"{words.Headline} {SupersededText(row)}" }
            : words;
    }

    /// <summary>A short form for a list or the message bar.</summary>
    public static string Short(BracingResult result) => result switch
    {
        BracingResult.Passes p => ShortPasses(p.Provided, p.Required, p.Citation.Table),
        BracingResult.Fails f => ShortFails(f.Provided, f.Required, f.Shortfall, f.Citation.Table),
        BracingResult.OutOfScope o => $"beyond Section {o.Limit.Table}: get it engineered",
        BracingResult.InputMissing m => $"not checked: {Named(m.Inputs)} not entered",
        BracingResult.Entered e => $"{EnteredRow.Tag} — braced {Show(e.Provided)} of {Show(e.Required)} required, "
                                   + (e.Meets ? "meets it" : $"SHORT by {Show(e.Shortfall)}")
                                   + $" ({e.Entry.EnteredBy}, {e.Entry.Code} {e.Entry.Table} {e.Entry.Location}; not napkin's data)",
        _ => "no data to check it against",
    };

    /// <summary>
    /// What a recompute changed, one sentence per wall whose bracing result differs, newly flagged
    /// first (design §7.3). Walls added or removed between the two are not changes of a result.
    /// </summary>
    public static ImmutableArray<string> Changes(IReadOnlyList<WallBracingCheck> before, IReadOnlyList<WallBracingCheck> after)
        => [.. Report(before, after).Changes.Where(Announced).Select(change => Sentence(after.First(c => c.Wall.Id == change.Element), change))];

    /// <summary>The engine's diff over the walls present both before and after.</summary>
    public static BracingRecomputeReport Report(IReadOnlyList<WallBracingCheck> before, IReadOnlyList<WallBracingCheck> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        HashSet<EntityId> both = [.. before.Select(c => c.Wall.Id).Intersect(after.Select(c => c.Wall.Id))];
        return Recompute.DiffBracing(
            [.. before.Where(c => both.Contains(c.Wall.Id)).Select(c => KeyValuePair.Create(c.Wall.Id, c.Result))],
            [.. after.Where(c => both.Contains(c.Wall.Id)).Select(c => KeyValuePair.Create(c.Wall.Id, c.Result))]);
    }

    /// <summary>
    /// The segments whose method did not carry over an edit, in plain words: a merge of segments
    /// with different methods, or a segment that is new (an opening moved past another, or split it)
    /// where an assigned one was before.
    /// </summary>
    public static ImmutableArray<string> Unassigned(IReadOnlyList<WallBracingCheck> before, IReadOnlyList<WallBracingCheck> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        List<string> said = [];
        foreach (WallBracingCheck now in after)
        {
            if (before.FirstOrDefault(c => c.Wall.Id == now.Wall.Id) is not { } was)
            {
                continue;
            }

            foreach (WallSegment segment in now.Line.Segments.Where(s => s.Method is null))
            {
                bool wasBraced = was.Line.Segments.Any(old => old.Method is not null
                                                              && old.Start < segment.End && segment.Start < old.End
                                                              && !(old.From == segment.From && old.To == segment.To));
                bool alreadySaid = was.Line.Segments.Any(old => old.From == segment.From && old.To == segment.To && old.Origin == AssignmentOrigin.MergedConflict);
                if (segment.Origin == AssignmentOrigin.MergedConflict && !alreadySaid)
                {
                    said.Add($"{now.Wall.Name}: the segment {segment.Label} merged braced segments with different methods, so it is not braced now; choose its method again.");
                }
                else if (wasBraced && segment.Origin != AssignmentOrigin.MergedConflict)
                {
                    said.Add($"{now.Wall.Name}: the segment {segment.Label} is a new segment where a braced one was, so it is not braced now; choose its method again.");
                }
            }
        }

        return [.. said];
    }

    /// <summary>A citation-only change is announced only when the code itself changed (a pack switch), not for a relabelled segment.</summary>
    private static bool Announced(BracingChange change)
        => change.Kind != BracingChangeKind.CitationOnly || CodeOf(change.Before) != CodeOf(change.After);

    /// <summary>The code a passing or failing result was computed under (the only results a citation-only change is between).</summary>
    private static AdoptedCodeRef CodeOf(BracingResult result)
        => result is BracingResult.Passes p ? p.Citation.Code : ((BracingResult.Fails)result).Citation.Code;

    private static string Sentence(WallBracingCheck after, BracingChange change)
    {
        string wall = after.Wall.Name;
        return change.Kind switch
        {
            // Short already ends "get it engineered", as the plain ToOutOfScope sentence relies on.
            BracingChangeKind.EnteredToOutOfScope =>
                $"{wall}'s bracing is now {Short(change.After)}. The check {EnteredRow.Tag} is superseded by napkin's own provisions; remove it.",
            // Three ways to lose the entered answer: an input it was entered for moved (stale); napkin's
            // own provisions now apply but need a site value (superseded, kept); or it was removed.
            BracingChangeKind.EnteredToNoAnswer => after.Stale is { } stale
                ? $"{wall}'s bracing: the check {EnteredRow.Tag} no longer applies ({string.Join("; ", stale.Moved.Select(m => $"{CodeCheck.Input(m.Input)} {m.Was} → {m.Now}"))}); {Short(change.After)}."
                : after.Superseded is not null
                    ? $"{wall}'s bracing is now {Short(change.After)}. The check {EnteredRow.Tag} is superseded by napkin's own provisions; remove it."
                    : $"{wall}'s bracing: the check {EnteredRow.Tag} was removed; {Short(change.After)}.",
            BracingChangeKind.EnteredToComputed =>
                $"{wall}'s bracing is now checked by napkin: {Short(change.After)} — instead of the check {EnteredRow.Tag}. Remove the entered check.",
            BracingChangeKind.EnteredChanged => $"{wall}'s entered bracing check changed: {Short(change.Before)} → {Short(change.After)}.",
            BracingChangeKind.ToEntered => $"{wall}'s bracing is now entered by hand: {Short(change.After)}.",
            _ => Sentence(wall, change),
        };
    }

    private static string Sentence(string wall, BracingChange change) => change.Kind switch
    {
        BracingChangeKind.PassToFail or BracingChangeKind.ToFail or BracingChangeKind.FailChanged =>
            NowFails(wall, (BracingResult.Fails)change.After),
        BracingChangeKind.FailToPass or BracingChangeKind.ToPass or BracingChangeKind.PassChanged =>
            NowPasses(wall, (BracingResult.Passes)change.After),
        BracingChangeKind.ToOutOfScope or BracingChangeKind.NoAnswerToOutOfScope or BracingChangeKind.OutOfScopeChanged =>
            $"{wall}'s bracing is now {Short(change.After)}.",
        BracingChangeKind.ToNoAnswer => $"{wall}'s bracing can no longer be checked: {Short(change.After)}.",
        BracingChangeKind.CitationOnly => $"{wall}'s bracing is unchanged, {Short(change.After)}, now under {CodeOf(change.After).ShortName}.",
        _ => $"{wall}'s bracing still cannot be checked: {Short(change.After)}.",
    };

    private static CheckWords NoDataWords(BracingResult.NoData n)
        => n.Code is { } code
            ? new CheckWords($"{n.Explanation} {CodeCheck.WhereToAddTables}", code.ToString(), string.Empty, string.Empty)
            : new CheckWords(n.Explanation, string.Empty, string.Empty, string.Empty);

    /// <summary>The band trace, working and source behind a result, plus UNREVIEWED (design §13 Decision 5) until the pack is signed off.</summary>
    private static string Details(Citation citation, BracingWorking? working)
        => string.Join(
            "\n",
            citation.Trace.Select(match => $"How it was found: {match}")
                .Concat(working?.Lines ?? [])
                .Concat(citation.Footnotes.Select(note => $"Footnote {note.Id}: {note.Text}"))
                .Append($"Source: {citation.Source.Title}, {citation.Source.Location} ({citation.Source.Url}, retrieved {citation.Source.RetrievedOn:yyyy-MM-dd})"))
           + citation.Code.UnreviewedSentence;

    private static string Limit(string explanation)
    {
        int at = explanation.IndexOf(" This wall line is outside", StringComparison.Ordinal);
        return at > 0 ? explanation[..at] : explanation;
    }

    private static string NowPasses(string wall, BracingResult.Passes p) => NowPassesText(wall, p.Provided, p.Required, p.Citation.Table);

    private static string NowFails(string wall, BracingResult.Fails f) => NowFailsText(wall, f.Provided, f.Required, f.Shortfall, f.Citation.Table);

    private static string ShortPasses(Length provided, Length required, string table)
        => $"passes, braced {Show(provided)} of {Show(required)} required ({table})";

    private static string ShortFails(Length provided, Length required, Length shortfall, string table)
        => $"SHORT by {Show(shortfall)}, braced {Show(provided)} of {Show(required)} required ({table})";

    private static string Show(Length length) => CellValue.Of(length).ToString();

    private static string Named(IEnumerable<string> inputs) => string.Join(", ", inputs.Select(input => CodeCheck.Input(input)));
}
