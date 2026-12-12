using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;

using Napkin.Core.Geometry;

namespace Napkin.Core.Project;

/// <summary>
/// Turns one parsed scene document into a <see cref="Sketch"/>, or into the list of reasons it was
/// refused. Strict throughout: an unknown field, a repeated field, a decimal where an integer
/// belongs, an id that names nothing or names the wrong kind of thing are each a refusal.
/// </summary>
/// <remarks>
/// One binder reads one document; it holds the problems found so far, so it is not reusable and
/// not thread-safe. <see cref="SceneReader"/> makes one per call.
/// </remarks>
internal sealed class SceneBinder
{
    private readonly List<LoadProblem> problems = [];
    private readonly Dictionary<EntityId, Entity> entities = [];
    private readonly Dictionary<RelationshipId, Relationship> relationships = [];
    private readonly List<KindCheck> kindChecks = [];
    private readonly List<DriveCheck> driveChecks = [];

    /// <summary>Reads a document that has already been parsed as JSON.</summary>
    internal LoadResult Read(JsonElement root, IGeometryUpdater updater)
    {
        JsonFields? document = ReadFields(root, string.Empty, "the document");
        if (document is null)
        {
            return Refuse();
        }

        // The stamp is read and judged before any of the scene is parsed: a file from another
        // format version is refused for that reason alone, whatever else is wrong with it.
        FormatStamp? stamp = ReadStamp(document);
        if (stamp is null)
        {
            return Refuse();
        }

        ImmutableList<Layer> layers = ReadLayers(document);
        ReadEntities(document);
        ReadRelationships(document);
        ImmutableList<FastenerChoice> fastenerChoices = ReadFastenerChoices(document);
        ImmutableList<SupplyLine> supplies = ReadSupplies(document);
        (bool codeRead, CodeChoice? code) = ReadCode(document);
        SiteValues? site = ReadSite(document);
        FurnitureMarks? furniture = ReadFurniture(document);
        RejectUnknownFields(document);

        if (problems.Count > 0)
        {
            return Refuse();
        }

        // Every id a reference names exists and names the right kind of entity. This runs before
        // anything evaluates geometry, because the checker reads a feature off whatever entity an
        // id names and cannot be asked about a feature of a node.
        ResolveReferences();
        if (problems.Count > 0)
        {
            return Refuse();
        }

        Sketch sketch = new(
            entities.ToImmutableDictionary(),
            relationships.ToImmutableDictionary(),
            layers)
        {
            FastenerChoices = fastenerChoices,
            Supplies = supplies,
            Code = codeRead ? code : null,
            Site = site ?? SiteValues.NotEntered,
            Furniture = furniture ?? FurnitureMarks.None,
        };

        ValidationResult validation = sketch.Validate();
        if (!validation.IsValid)
        {
            foreach (ValidationError error in validation.Errors)
            {
                problems.Add(new LoadProblem(KindOf(error.Kind), string.Empty, error.Message));
            }

            return Refuse();
        }

        RefuseUnsupportedRelationships(sketch, updater);
        if (problems.Count > 0)
        {
            return Refuse();
        }

        CheckReport report;
        try
        {
            report = RelationshipChecker.Check(sketch);
        }
        catch (OverflowException exception)
        {
            problems.Add(new LoadProblem(
                LoadProblemKind.OutOfRange,
                string.Empty,
                $"The file's geometry is too large to evaluate: {exception.Message}"));
            return Refuse();
        }

        if (!report.AllHold)
        {
            foreach (Violation violation in report.Violations)
            {
                Relationship relationship = sketch.Relationships[violation.Relationship];
                problems.Add(new LoadProblem(
                    LoadProblemKind.RelationshipViolated,
                    string.Empty,
                    $"The file's geometry does not satisfy its own {NameOf(relationship)} relationship "
                    + $"{violation.Relationship}: it is out by {violation.Residual}."));
            }

            return Refuse();
        }

        return new Loaded(sketch, stamp);
    }

    private static LoadProblemKind KindOf(ValidationErrorKind kind) => kind switch
    {
        ValidationErrorKind.DanglingReference => LoadProblemKind.DanglingReference,
        ValidationErrorKind.WrongEntityKind => LoadProblemKind.WrongReferenceKind,
        ValidationErrorKind.NonPositiveSize => LoadProblemKind.InvalidValue,
        ValidationErrorKind.DuplicateRelationship => LoadProblemKind.DuplicateRelationship,
        ValidationErrorKind.UnknownLayer => LoadProblemKind.DanglingReference,
        _ => LoadProblemKind.InvalidValue,
    };

    private static string NameOf(Relationship relationship) => relationship switch
    {
        Anchored => SceneNames.Anchored,
        Coincident => SceneNames.Coincident,
        Horizontal => SceneNames.Horizontal,
        Vertical => SceneNames.Vertical,
        Flush => SceneNames.Flush,
        Joint => SceneNames.Joint,
        AxisDistance => SceneNames.AxisDistance,
        ParamValue => SceneNames.ParamValue,
        EqualParam => SceneNames.EqualParam,
        Centered => SceneNames.Centered,
        Geometry.Parallel => SceneNames.Parallel,
        Perpendicular => SceneNames.Perpendicular,
        AngleBetween => SceneNames.AngleBetween,
        Distance => SceneNames.Distance,
        PointOnEdge => SceneNames.PointOnEdge,
        Symmetric => SceneNames.Symmetric,
        Tangent => SceneNames.Tangent,
        Radius => SceneNames.Radius,
        _ => relationship.GetType().Name,
    };

    private static string Describe(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => "an object",
        JsonValueKind.Array => "an array",
        JsonValueKind.String => "text",
        JsonValueKind.Number => "a number",
        JsonValueKind.True or JsonValueKind.False => "a boolean",
        JsonValueKind.Null => "null",
        _ => "nothing",
    };

    private LoadResult Refuse()
    {
        if (problems.Count == 0)
        {
            throw new InvalidOperationException("A refusal with no problem in it is a bug in the reader.");
        }

        return new Refused([.. problems]);
    }

    private void Add(LoadProblemKind kind, string location, string message)
        => problems.Add(new LoadProblem(kind, location, message));

    // -----------------------------------------------------------------------------------------
    // The stamp
    // -----------------------------------------------------------------------------------------

    private FormatStamp? ReadStamp(JsonFields document)
    {
        int before = problems.Count;
        long? version = ReadInteger(document, SceneNames.FormatVersion);
        if (version is not { } found)
        {
            return null;
        }

        if (found != FormatStamp.CurrentVersion)
        {
            Add(
                LoadProblemKind.UnsupportedFormatVersion,
                $"/{SceneNames.FormatVersion}",
                $"The file is format version {found.ToString(CultureInfo.InvariantCulture)}; this build of napkin reads "
                + $"format version {FormatStamp.CurrentVersion.ToString(CultureInfo.InvariantCulture)} and no other. "
                + "napkin is a beta and writes no migration code: a file from another version cannot be opened.");
            return null;
        }

        JsonFields? units = ReadObject(document, SceneNames.Units);
        if (units is null)
        {
            return null;
        }

        string? length = ReadText(units, SceneNames.UnitsLength);
        string? angle = ReadText(units, SceneNames.UnitsAngle);
        RejectUnknownFields(units);

        if (length is not null && length != FormatStamp.InchGrid)
        {
            Add(
                LoadProblemKind.UnsupportedUnits,
                $"{units.Path}/{SceneNames.UnitsLength}",
                $"The file stores lengths in \"{length}\"; napkin stores them in \"{FormatStamp.InchGrid}\".");
        }

        if (angle is not null && angle != FormatStamp.Arcsecond)
        {
            Add(
                LoadProblemKind.UnsupportedUnits,
                $"{units.Path}/{SceneNames.UnitsAngle}",
                $"The file stores angles in \"{angle}\"; napkin stores them in \"{FormatStamp.Arcsecond}\".");
        }

        return problems.Count > before ? null : new FormatStamp((int)found, length!, angle!);
    }

    // -----------------------------------------------------------------------------------------
    // Layers, entities, relationships
    // -----------------------------------------------------------------------------------------

    private ImmutableList<Layer> ReadLayers(JsonFields document)
    {
        ImmutableList<Layer>.Builder layers = ImmutableList.CreateBuilder<Layer>();
        HashSet<LayerId> seen = [];

        foreach ((JsonElement element, string path) in ReadArray(document, SceneNames.Layers))
        {
            JsonFields? fields = ReadFields(element, path, "a layer");
            if (fields is null)
            {
                continue;
            }

            Guid? id = ReadId(fields, SceneNames.Id);
            string? name = ReadText(fields, SceneNames.Name);
            RejectUnknownFields(fields);

            if (id is not { } value || name is null)
            {
                continue;
            }

            LayerId layerId = new(value);
            if (!seen.Add(layerId))
            {
                Add(LoadProblemKind.DuplicateId, path, $"Two layers share the id {value}.");
                continue;
            }

            layers.Add(new Layer(layerId, name));
        }

        return layers.ToImmutable();
    }

    private void ReadEntities(JsonFields document)
    {
        foreach ((JsonElement element, string path) in ReadArray(document, SceneNames.Entities))
        {
            JsonFields? fields = ReadFields(element, path, "an entity");
            if (fields is null)
            {
                continue;
            }

            Guid? id = ReadId(fields, SceneNames.Id);
            string? type = ReadText(fields, SceneNames.Type);
            Guid? layer = ReadId(fields, SceneNames.Layer);

            // Every entity carries a name, whatever its type: a named dimension reads better in a
            // conflict message, and an empty string is a legal "unnamed" (format version 2).
            string? name = ReadText(fields, SceneNames.Name);

            // Every entity carries its phase (format version 10, renovation-sketches §7).
            Phase? phase = ReadEnum(fields, SceneNames.Phase, SceneNames.Phases, "phase");

            if (id is not { } entityId || type is null || layer is not { } layerId)
            {
                RejectUnknownFields(fields);
                continue;
            }

            Entity? entity = type switch
            {
                SceneNames.Node => ReadNode(fields, new EntityId(entityId), new LayerId(layerId)),
                SceneNames.Segment => ReadSegment(fields, new EntityId(entityId), new LayerId(layerId)),
                SceneNames.Box => ReadBox(fields, new EntityId(entityId), new LayerId(layerId)),
                SceneNames.Dimension => ReadDimension(fields, new EntityId(entityId), new LayerId(layerId)),
                SceneNames.NoteType => ReadNote(fields, new EntityId(entityId), new LayerId(layerId)),
                SceneNames.BoundaryType => ReadBoundary(fields, new EntityId(entityId), new LayerId(layerId)),
                SceneNames.StrutType => ReadStrut(fields, new EntityId(entityId), new LayerId(layerId)),
                _ => UnknownType(fields, type),
            };

            RejectUnknownFields(fields);

            if (entity is null || name is null || phase is not { } entityPhase)
            {
                continue;
            }

            entity = entity with { Name = name, Phase = entityPhase };

            if (!entities.TryAdd(entity.Id, entity))
            {
                Add(LoadProblemKind.DuplicateId, path, $"Two entities share the id {entityId}.");
            }
        }
    }

    private Entity? UnknownType(JsonFields fields, string type)
    {
        Add(
            LoadProblemKind.UnknownValue,
            $"{fields.Path}/{SceneNames.Type}",
            $"\"{type}\" is not an entity type this build knows. The types are: {SceneNames.List(SceneNames.EntityTypes)}.");
        return null;
    }

    /// <summary>
    /// A strut (format version 11, <c>docs/design/angled-parts.md</c> &#xA7;7): two exact ends, the
    /// plane each is cut to, the reference axis and the cross-section. Every field is required; the
    /// strut's own invariants (14&#x2013;17) are the kernel's, judged by <see cref="Sketch.Validate"/>
    /// once the file has its shape, which derives the blank once for invariant 17. The blank is never
    /// in the file.
    /// </summary>
    private Entity? ReadStrut(JsonFields fields, EntityId id, LayerId layer)
    {
        Point3? from = ReadPoint3(fields, SceneNames.From);
        Point3? to = ReadPoint3(fields, SceneNames.To);
        EndCut? fromCut = ReadEnum(fields, SceneNames.FromCut, SceneNames.EndCuts, "end cut");
        EndCut? toCut = ReadEnum(fields, SceneNames.ToCut, SceneNames.EndCuts, "end cut");
        Axis? reference = ReadEnum(fields, SceneNames.Reference, SceneNames.ReferenceAxes, "reference axis");
        long? height = RefuseNonPositive(fields, SceneNames.Height, ReadInteger(fields, SceneNames.Height), "strut");
        long? depth = RefuseNonPositive(fields, SceneNames.Depth, ReadInteger(fields, SceneNames.Depth), "strut");
        (bool partRead, Part? part) = ReadPart(fields);

        return from is { } start && to is { } end && fromCut is { } startCut && toCut is { } endCut
            && reference is { } axis && height is { } tall && depth is { } deep && partRead
            ? new Strut(id, layer, start, end, startCut, endCut, axis, new Length(tall), new Length(deep)) { Part = part }
            : null;
    }

    private Entity? ReadNode(JsonFields fields, EntityId id, LayerId layer)
    {
        Point2? position = ReadPoint(fields, SceneNames.Position);
        return position is { } value ? new Node(id, layer, value) : null;
    }

    /// <summary>
    /// A note (format version 10): a position, its words and a symbol. The words may be empty only
    /// when there is a symbol to draw.
    /// </summary>
    /// <summary>A lot's boundary (format version 15): its point of beginning and its courses as the survey prints them.</summary>
    private Entity? ReadBoundary(JsonFields fields, EntityId id, LayerId layer)
    {
        int before = problems.Count;
        Point2? start = ReadPoint(fields, SceneNames.Start);
        ImmutableArray<Course>.Builder courses = ImmutableArray.CreateBuilder<Course>();
        foreach ((JsonElement element, string path) in ReadArray(fields, SceneNames.Courses))
        {
            JsonFields? course = ReadFields(element, path, "a course");
            if (course is null)
            {
                continue;
            }

            JsonFields? bearing = ReadObject(course, SceneNames.BearingName);
            NorthSouth? from = bearing is null ? null : ReadEnum(bearing, SceneNames.From, SceneNames.Meridians, "meridian");
            long? angle = bearing is null ? null : ReadInteger(bearing, SceneNames.AngleName);
            EastWest? toward = bearing is null ? null : ReadEnum(bearing, SceneNames.Toward, SceneNames.Turns, "turn");
            if (bearing is not null)
            {
                RejectUnknownFields(bearing);
            }

            long? distance = ReadInteger(course, SceneNames.Distance);
            (bool setbackRead, Setback? setback) = ReadNullable(course, SceneNames.SetbackName, ReadSetback);
            RejectUnknownFields(course);
            if (angle is < 0 or > 324000)
            {
                Add(LoadProblemKind.InvalidValue, $"{path}/{SceneNames.BearingName}/{SceneNames.AngleName}", "A bearing's angle is from 0° to 90°: 0 to 324000 arcseconds.");
            }
            else if (distance is <= 0)
            {
                Add(LoadProblemKind.InvalidValue, $"{path}/{SceneNames.Distance}", "A course is longer than zero.");
            }
            else if (from is { } f && angle is { } a && toward is { } t && distance is { } d && setbackRead)
            {
                courses.Add(new Course(new Bearing(f, new Angle(a), t), new Length(d), setback));
            }
        }

        RejectUnknownFields(fields);
        if (problems.Count == before && courses.Count < 3)
        {
            Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{SceneNames.Courses}", "A lot's boundary has at least three courses.");
        }

        return problems.Count == before && start is { } s ? new Boundary(id, layer, s, courses.ToImmutable()) : null;
    }

    /// <summary>A course's setback: a distance longer than zero and what it is called.</summary>
    private Setback? ReadSetback(JsonFields fields)
    {
        long? distance = ReadInteger(fields, SceneNames.Distance);
        SetbackKind? kind = ReadEnum(fields, SceneNames.Kind, SceneNames.SetbackKinds, "setback kind");
        RejectUnknownFields(fields);
        if (distance is <= 0)
        {
            Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{SceneNames.Distance}", "A setback is longer than zero.");
            return null;
        }

        return distance is { } d && kind is { } k ? new Setback(new Length(d), k) : null;
    }

    private Entity? ReadNote(JsonFields fields, EntityId id, LayerId layer)
    {
        Point2? position = ReadPoint(fields, SceneNames.Position);
        string? text = ReadText(fields, SceneNames.NoteText);
        NoteSymbol? symbol = ReadEnum(fields, SceneNames.NoteSymbol, SceneNames.NoteSymbols, "note symbol");
        if (text is { Length: 0 } && symbol == NoteSymbol.None)
        {
            Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{SceneNames.NoteText}", "A note with no symbol must say something; this one's text is empty.");
            return null;
        }

        return position is { } at && text is not null && symbol is { } drawn ? new Note(id, layer, at, text, drawn) : null;
    }

    /// <summary>One of the spelled-out values of a table in <see cref="SceneNames"/>, refused naming the others.</summary>
    private T? ReadEnum<T>(JsonFields fields, string name, (T Value, string Text)[] table, string what)
        where T : struct, Enum
    {
        string? text = ReadText(fields, name);
        if (text is null)
        {
            return null;
        }

        if (!SceneNames.TryRead(table, text, out T value))
        {
            Add(
                LoadProblemKind.UnknownValue,
                $"{fields.Path}/{name}",
                $"\"{text}\" is not a {what}. The {what}s are: {SceneNames.List([.. table.Select(entry => entry.Text)])}.");
            return null;
        }

        return value;
    }

    private Entity? ReadSegment(JsonFields fields, EntityId id, LayerId layer)
    {
        EntityId? start = ReadEntityReference(fields, SceneNames.Start, typeof(Node));
        EntityId? end = ReadEntityReference(fields, SceneNames.End, typeof(Node));
        return start is { } from && end is { } to ? new Segment(id, layer, from, to) : null;
    }

    private Entity? ReadBox(JsonFields fields, EntityId id, LayerId layer)
    {
        Point3? anchor = ReadPoint3(fields, SceneNames.Anchor);
        long? width = ReadInteger(fields, SceneNames.Width);
        long? height = ReadInteger(fields, SceneNames.Height);
        long? depth = ReadInteger(fields, SceneNames.Depth);
        BoxFace? faceUp = ReadFaceUp(fields);
        long? rotation = ReadInteger(fields, SceneNames.Rotation);
        (bool partRead, Part? part) = ReadPart(fields);
        (bool wallRead, WallInputs? wall, EnteredBracing? enteredBracing) = ReadWallInputs(fields);
        (bool roomRead, RoomInputs? room) = ReadRoom(fields);
        (bool deckRead, DeckInputs? deck) = ReadNullable(fields, SceneNames.Deck, ReadDeck);
        (bool roofRead, RoofInputs? roof) = ReadNullable(fields, SceneNames.Roof, ReadRoof);
        (bool openingRead, OpeningFill? opening, EnteredHeader? entered) = ReadOpening(fields);
        (bool cutsRead, ImmutableList<Cut> cuts) = ReadCuts(fields);

        // A deck or a roof is a framed structure of its own, never also a part, wall, room or opening;
        // an opening is not also a wall (format version 13, deck-and-porch §7).
        foreach ((string name, bool present) in new[] { (SceneNames.Deck, deck is not null), (SceneNames.Roof, roof is not null) })
        {
            if (present && (part is not null || wall is not null || enteredBracing is not null || room is not null || opening is not null || entered is not null || (deck is not null && roof is not null)))
            {
                Add(
                    LoadProblemKind.InvalidValue,
                    $"{fields.Path}/{name}",
                    $"A box that is a {name} is nothing else: its \"part\", \"wall\", \"room\", \"opening\" and the other of \"deck\" and \"roof\" must be null.");
                deckRead = roofRead = false;
                break;
            }
        }

        if ((opening is not null || entered is not null) && (wall is not null || enteredBracing is not null))
        {
            Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{SceneNames.Opening}", "A box that is an opening is not also a wall: its \"wall\" must be null.");
            openingRead = false;
        }

        if (room is not null && (part is not null || wall is not null || enteredBracing is not null))
        {
            Add(
                LoadProblemKind.InvalidValue,
                $"{fields.Path}/{SceneNames.Room}",
                "A box that is a room is not also a part or a wall: its \"part\" and \"wall\" must be null.");
            roomRead = false;
        }

        width = RefuseNonPositive(fields, SceneNames.Width, width);
        height = RefuseNonPositive(fields, SceneNames.Height, height);
        depth = RefuseNonPositive(fields, SceneNames.Depth, depth);

        if (rotation is { } r && (r < 0 || r >= Angle.FullTurn))
        {
            Add(
                LoadProblemKind.InvalidValue,
                $"{fields.Path}/{SceneNames.Rotation}",
                $"A rotation is stored normalised, in arcseconds from 0 up to but not including "
                + $"{Angle.FullTurn.ToString(CultureInfo.InvariantCulture)} (360 degrees); this one is "
                + $"{r.ToString(CultureInfo.InvariantCulture)}.");
            rotation = null;
        }

        return anchor is { } corner && width is { } wide && height is { } tall && depth is { } deep
            && faceUp is { } up && rotation is { } turn && partRead && wallRead && roomRead && deckRead && roofRead && openingRead && cutsRead
            ? new Box(id, layer, corner, new Length(wide), new Length(tall), new Length(deep), up, new Angle(turn))
            {
                Part = part,
                WallInputs = wall,
                EnteredBracing = enteredBracing,
                Room = room,
                Deck = deck,
                Roof = roof,
                Opening = opening,
                EnteredHeader = entered,
                Cuts = cuts,
            }
            : null;
    }

    /// <summary>
    /// One of a box's three sizes, refused when it is zero or negative: a box has an extent along
    /// every one of its local axes (invariants 2 and 10).
    /// </summary>
    private long? RefuseNonPositive(JsonFields fields, string name, long? size, string owner = "box")
    {
        if (size is not { } units || units > 0)
        {
            return size;
        }

        Add(
            LoadProblemKind.InvalidValue,
            $"{fields.Path}/{name}",
            $"A {owner}'s {name} must be greater than zero; this one is {units.ToString(CultureInfo.InvariantCulture)} units.");
        return null;
    }

    /// <summary>
    /// Which of a box's six local faces points up (<c>docs/design/assembly-model.md</c> &#xA7;1.3):
    /// <c>top</c> for a box lying as drawn.
    /// </summary>
    private BoxFace? ReadFaceUp(JsonFields fields)
    {
        string? text = ReadText(fields, SceneNames.FaceUp);
        if (text is null)
        {
            return null;
        }

        if (!SceneNames.TryFace(text, out BoxFace face))
        {
            Add(
                LoadProblemKind.UnknownValue,
                $"{fields.Path}/{SceneNames.FaceUp}",
                $"\"{text}\" is not a face of a box. The faces are: {SceneNames.List(SceneNames.BoxFaces)}.");
            return null;
        }

        return face;
    }

    /// <summary>
    /// Reads a box's <c>cuts</c>, which is required and is empty for a plain rectangle
    /// (<c>docs/design/shaped-parts-model.md</c> §5).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only what the file alone can be wrong about is judged here: an unknown <c>kind</c>, a
    /// corner, edge or <c>bow</c> the format does not spell, a value that is not a positive
    /// integer, and the array's order. Invariants 5 to 9 — one cut per site, a curve's claim on
    /// its corners, whether a cut fits the blank it is on — belong to the geometry kernel's cut
    /// rules and are checked where every other sketch invariant is, by the
    /// <see cref="Sketch.Validate"/> this reader already runs; there is no second copy of them
    /// here to drift.
    /// </para>
    /// <para>
    /// <strong>The order is judged, not fixed.</strong> <see cref="Box.Cuts"/>'s initialiser sorts,
    /// so a file out of site order would load as a sketch that no longer equals it; it is refused
    /// instead, the same stance the format takes on an un-normalised rotation.
    /// </para>
    /// </remarks>
    /// <returns>
    /// Whether the field was read without a problem, and the cuts it held — which are empty both
    /// for a well-formed <c>"cuts": []</c> and for a refusal, so the flag is what tells them apart.
    /// </returns>
    private (bool Read, ImmutableList<Cut> Cuts) ReadCuts(JsonFields fields)
    {
        int before = problems.Count;
        ImmutableList<Cut>.Builder cuts = ImmutableList.CreateBuilder<Cut>();
        CutSite? previous = null;
        bool saidSo = false;

        foreach ((JsonElement element, string path) in ReadArray(fields, SceneNames.Cuts))
        {
            JsonFields? cut = ReadFields(element, path, "a cut");
            if (cut is null)
            {
                continue;
            }

            string? kind = ReadText(cut, SceneNames.Kind);
            Cut? read = kind switch
            {
                null => null,
                SceneNames.CornerCut => ReadCornerCut(cut),
                SceneNames.RoundedCorner => ReadRoundedCorner(cut),
                SceneNames.CurvedEdge => ReadCurvedEdge(cut),
                _ => UnknownCutKind(cut, kind),
            };

            RejectUnknownFields(cut);

            if (read is null)
            {
                continue;
            }

            // Strictly out of order is a refusal; a site repeated is not reported here, so that
            // it falls through to CutRules as the duplicate site it is (invariant 5).
            if (!saidSo && previous is { } last && last > read.Site)
            {
                Add(
                    LoadProblemKind.InvalidValue,
                    path,
                    $"A box's cuts are stored in site order — {SceneNames.List(SceneNames.Sites)} — so that a "
                    + "file has one spelling of one shape. This one's cut at the "
                    + $"{read.Site} follows its cut at the {last}. A file out of order is refused rather than "
                    + "quietly sorted, the way an un-normalised rotation is.");
                saidSo = true;
            }

            previous = read.Site;
            cuts.Add(read);
        }

        return problems.Count > before ? (false, ImmutableList<Cut>.Empty) : (true, cuts.ToImmutable());
    }

    private Cut? UnknownCutKind(JsonFields fields, string kind)
    {
        Add(
            LoadProblemKind.UnknownValue,
            $"{fields.Path}/{SceneNames.Kind}",
            $"\"{kind}\" is not a kind of cut this build knows. The kinds are: {SceneNames.List(SceneNames.CutKinds)}.");
        return null;
    }

    private Cut? ReadCornerCut(JsonFields fields)
    {
        BoxCorner? corner = ReadCutCorner(fields);
        Length? alongX = ReadCutValue(fields, SceneNames.AlongX);
        Length? alongY = ReadCutValue(fields, SceneNames.AlongY);

        return corner is { } which && alongX is { } across && alongY is { } up
            ? new CornerCut(which, across, up)
            : null;
    }

    private Cut? ReadRoundedCorner(JsonFields fields)
    {
        BoxCorner? corner = ReadCutCorner(fields);
        Length? radius = ReadCutValue(fields, SceneNames.CutRadius);

        return corner is { } which && radius is { } round ? new RoundedCorner(which, round) : null;
    }

    private Cut? ReadCurvedEdge(JsonFields fields)
    {
        BoxEdge? edge = ReadCutEdge(fields);
        Bow? bow = ReadBow(fields);
        Length? depth = ReadCutValue(fields, SceneNames.Depth);

        return edge is { } which && bow is { } way && depth is { } deep ? new CurvedEdge(which, way, deep) : null;
    }

    private BoxCorner? ReadCutCorner(JsonFields fields)
    {
        string? text = ReadText(fields, SceneNames.Corner);
        if (text is null)
        {
            return null;
        }

        if (!SceneNames.TryCorner(text, out BoxCorner corner))
        {
            Add(
                LoadProblemKind.UnknownValue,
                $"{fields.Path}/{SceneNames.Corner}",
                $"\"{text}\" is not a corner. The corners are: southWest, southEast, northEast, northWest.");
            return null;
        }

        return corner;
    }

    private BoxEdge? ReadCutEdge(JsonFields fields)
    {
        string? text = ReadText(fields, SceneNames.Edge);
        if (text is null)
        {
            return null;
        }

        if (!SceneNames.TryEdge(text, out BoxEdge edge))
        {
            Add(
                LoadProblemKind.UnknownValue,
                $"{fields.Path}/{SceneNames.Edge}",
                $"\"{text}\" is not an edge. The edges are: south, east, north, west.");
            return null;
        }

        return edge;
    }

    private Bow? ReadBow(JsonFields fields)
    {
        string? text = ReadText(fields, SceneNames.Bow);
        if (text is null)
        {
            return null;
        }

        if (!SceneNames.TryBow(text, out Bow bow))
        {
            Add(
                LoadProblemKind.UnknownValue,
                $"{fields.Path}/{SceneNames.Bow}",
                $"\"{text}\" is not a way for an edge to bow. The ways are: {SceneNames.List(SceneNames.Bows)}.");
            return null;
        }

        return bow;
    }

    /// <summary>
    /// One of a cut's stored lengths. Every one of them is how far the cut reaches into the blank,
    /// so zero and negative are refused here; whether it reaches too far is invariant 7's business.
    /// </summary>
    private Length? ReadCutValue(JsonFields fields, string name)
    {
        long? value = ReadInteger(fields, name);
        if (value is not { } units)
        {
            return null;
        }

        if (units <= 0)
        {
            Add(
                LoadProblemKind.InvalidValue,
                $"{fields.Path}/{name}",
                $"A cut's \"{name}\" is how far it reaches into the blank and must be greater than zero; "
                + $"this one is {units.ToString(CultureInfo.InvariantCulture)} units.");
            return null;
        }

        return new Length(units);
    }

    /// <summary>
    /// Reads a box's <c>part</c>, which is required and may be <see langword="null"/>: a wall and
    /// an opening are boxes that are not pieces anybody cuts.
    /// </summary>
    /// <returns>
    /// Whether the field was read without a problem, and the part it held, which is
    /// <see langword="null"/> both for a well-formed <c>"part": null</c> and for a refusal — the
    /// flag is what tells them apart.
    /// </returns>
    private (bool Read, Part? Part) ReadPart(JsonFields fields)
    {
        JsonElement? element = Take(fields, SceneNames.Part);
        if (element is not { } value)
        {
            return (false, null);
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return (true, null);
        }

        JsonFields? part = ReadFields(value, $"{fields.Path}/{SceneNames.Part}", $"\"{SceneNames.Part}\"");
        if (part is null)
        {
            return (false, null);
        }

        // The stock name is not checked against this build's materials library, deliberately: a
        // file is refused for being malformed, never for naming something this build has not heard
        // of (docs/design/parts-and-cut-list.md §2.2).
        (bool stockRead, string? stock) = ReadTextOrNull(part, SceneNames.Stock);
        (bool speciesRead, string? species) = ReadTextOrNull(part, SceneNames.Species);
        long? quantity = ReadInteger(part, SceneNames.Quantity);
        PlanAxes? planAxes = ReadPlanAxes(part);
        ImmutableList<HardwareItem>? hardware = ReadHardware(part);
        bool? rough = ReadBoolean(part, SceneNames.Rough);
        (bool grainRead, string? grainText) = ReadTextOrNull(part, SceneNames.Grain);
        (bool showRead, string? showText) = ReadTextOrNull(part, SceneNames.ShowFace);
        (bool drawerRead, DrawerMark? drawer) = ReadNullable(part, SceneNames.Drawer, ReadDrawer);
        RejectUnknownFields(part);

        // Grain and show face (format version 12, #140): each a name or null for unsaid.
        PartDimension? grain = null;
        if (grainText is not null)
        {
            if (SceneNames.TryPartDimension(grainText, out PartDimension along))
            {
                grain = along;
            }
            else
            {
                Add(LoadProblemKind.UnknownValue, $"{part.Path}/{SceneNames.Grain}", $"\"{grainText}\" is not one of a part's three dimensions. They are: {SceneNames.List(SceneNames.PartDimensions)}.");
                grainRead = false;
            }
        }

        BoxFace? showFace = null;
        if (showText is not null)
        {
            if (SceneNames.TryFace(showText, out BoxFace shows))
            {
                showFace = shows;
            }
            else
            {
                Add(LoadProblemKind.UnknownValue, $"{part.Path}/{SceneNames.ShowFace}", $"\"{showText}\" is not a face. The faces are: {SceneNames.List(SceneNames.BoxFaces)}.");
                showRead = false;
            }
        }

        if (quantity is { } count && count < 1)
        {
            Add(
                LoadProblemKind.InvalidValue,
                $"{part.Path}/{SceneNames.Quantity}",
                $"A part stands for at least one piece; this one says {count.ToString(CultureInfo.InvariantCulture)}.");
            quantity = null;
        }

        // A part's third dimension is its box's depth, which the box stores (format version 4,
        // assembly-model §1.2). A version-3 part's "outOfPlane" is therefore an unknown field here,
        // refused like any other, rather than a second copy of a number the box already holds.
        return stockRead && speciesRead && quantity is { } pieces && planAxes is { } axes && hardware is not null && rough is { } isRough && grainRead && showRead && drawerRead
            ? (true, new Part(stock, species, (int)pieces, axes) { Hardware = hardware, Rough = isRough, Grain = grain, ShowFace = showFace, Drawer = drawer })
            : (false, null);
    }

    /// <summary>A part's counted hardware (&#xA7;7.5): each item a name and a quantity of at least 1.</summary>
    private ImmutableList<HardwareItem>? ReadHardware(JsonFields part)
    {
        int before = problems.Count;
        ImmutableList<HardwareItem>.Builder items = ImmutableList.CreateBuilder<HardwareItem>();
        foreach ((JsonElement element, string path) in ReadArray(part, SceneNames.Hardware))
        {
            JsonFields? fields = ReadFields(element, path, "a hardware item");
            if (fields is null)
            {
                continue;
            }

            string? name = ReadText(fields, SceneNames.Name);
            long? quantity = ReadInteger(fields, SceneNames.Quantity);
            RejectUnknownFields(fields);

            if (name is not null && name.Length == 0)
            {
                Add(LoadProblemKind.InvalidValue, $"{path}/{SceneNames.Name}", "A hardware item has a name; this one is empty.");
            }
            else if (quantity is < 1)
            {
                Add(LoadProblemKind.InvalidValue, $"{path}/{SceneNames.Quantity}", $"A hardware item's quantity is at least 1; this one says {quantity}.");
            }
            else if (name is not null && quantity is { } count)
            {
                items.Add(new HardwareItem(name, (int)Math.Min(count, int.MaxValue)));
            }
        }

        return problems.Count == before ? items.ToImmutable() : null;
    }

    private ImmutableList<FastenerChoice> ReadFastenerChoices(JsonFields document)
    {
        ImmutableList<FastenerChoice>.Builder choices = ImmutableList.CreateBuilder<FastenerChoice>();
        HashSet<(FastenerKind, long?)> seen = [];
        foreach ((JsonElement element, string path) in ReadArray(document, SceneNames.FastenerChoices))
        {
            JsonFields? fields = ReadFields(element, path, "a fastener choice");
            if (fields is null)
            {
                continue;
            }

            string? kindText = ReadText(fields, SceneNames.Kind);
            (bool thicknessRead, long? thickness) = ReadIntegerOrNull(fields, SceneNames.Thickness);
            string? size = ReadText(fields, SceneNames.Size);
            (bool packRead, long? pack) = ReadIntegerOrNull(fields, SceneNames.PackSize);
            RejectUnknownFields(fields);

            if (kindText is null || !thicknessRead || size is null || !packRead)
            {
                continue;
            }

            if (!SceneNames.TryFastenerKind(kindText, out FastenerKind kind))
            {
                Add(LoadProblemKind.UnknownValue, $"{path}/{SceneNames.Kind}", $"\"{kindText}\" is not a fastener kind. They are: {SceneNames.List(SceneNames.FastenerKinds)}.");
            }
            else if (thickness is <= 0)
            {
                Add(LoadProblemKind.InvalidValue, $"{path}/{SceneNames.Thickness}", "A fastener choice's thickness is greater than zero, or null for a kind that does not depend on it.");
            }
            else if (pack is < 1)
            {
                Add(LoadProblemKind.InvalidValue, $"{path}/{SceneNames.PackSize}", "A pack size is at least 1, or null for no pack arithmetic.");
            }
            else if (!seen.Add((kind, thickness)))
            {
                Add(LoadProblemKind.DuplicateId, path, $"Two fastener choices are for the same kind ({kindText}) and thickness.");
            }
            else
            {
                choices.Add(new FastenerChoice(
                    kind,
                    thickness is { } units ? new Length(units) : null,
                    size,
                    pack is { } packSize ? (int)Math.Min(packSize, int.MaxValue) : null));
            }
        }

        return choices.ToImmutable();
    }

    /// <summary>
    /// The adopted code (format version 6): <c>null</c> before one is chosen, or the pack's id and
    /// revision, <c>locked</c> with its date or <c>following</c> with none.
    /// </summary>
    private (bool Read, CodeChoice? Code) ReadCode(JsonFields document)
    {
        JsonElement? element = Take(document, SceneNames.Code);
        if (element is not { } value)
        {
            return (false, null);
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return (true, null);
        }

        JsonFields? fields = ReadFields(value, $"/{SceneNames.Code}", $"\"{SceneNames.Code}\"");
        if (fields is null)
        {
            return (false, null);
        }

        int before = problems.Count;
        string? pack = ReadText(fields, SceneNames.CodePack);
        long? revision = ReadInteger(fields, SceneNames.CodeRevision);
        string? mode = ReadText(fields, SceneNames.CodeMode);
        (bool dateRead, DateOnly? lockedOn) = ReadDateOrNull(fields, SceneNames.CodeLockedOn);
        RejectUnknownFields(fields);
        if (problems.Count > before || pack is null || revision is null || mode is null || !dateRead)
        {
            return (false, null);
        }

        // The same spelling the rules engine's packs use for their ids (PackLoader): lower case,
        // country-state-designation.
        if (pack.Length == 0 || !pack.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '-') || pack[0] is '.' or '-')
        {
            Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{SceneNames.CodePack}", $"\"{pack}\" is not a code pack id (lower case, like us-ct-2022).");
            return (false, null);
        }

        if (revision < 1 || revision > int.MaxValue)
        {
            Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{SceneNames.CodeRevision}", "A code pack's revision is a whole number of at least 1.");
            return (false, null);
        }

        CodeMode? parsed = mode switch
        {
            SceneNames.CodeLocked => CodeMode.Locked,
            SceneNames.CodeFollowing => CodeMode.Following,
            _ => null,
        };
        if (parsed is not { } how)
        {
            Add(LoadProblemKind.UnknownValue, $"{fields.Path}/{SceneNames.CodeMode}", $"\"{mode}\" is not a code mode. They are: {SceneNames.CodeLocked}, {SceneNames.CodeFollowing}.");
            return (false, null);
        }

        if ((how == CodeMode.Locked) != lockedOn.HasValue)
        {
            Add(
                LoadProblemKind.InvalidValue,
                $"{fields.Path}/{SceneNames.CodeLockedOn}",
                "A locked code records the date it was locked, and a following one has none (null).");
            return (false, null);
        }

        return (true, new CodeChoice(pack, (int)revision, how, lockedOn));
    }

    /// <summary>The site values (format version 7): every field present, each a value or null for "not entered".</summary>
    /// <summary>A part's drawer mark (format version 14): how far it opens, longer than zero.</summary>
    private DrawerMark? ReadDrawer(JsonFields fields)
    {
        long? extension = ReadInteger(fields, SceneNames.Extension);
        RejectUnknownFields(fields);
        if (extension is not { } units)
        {
            return null;
        }

        if (units <= 0)
        {
            Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{SceneNames.Extension}", "A drawer opens some distance: its extension is longer than zero.");
            return null;
        }

        return new DrawerMark(new Length(units));
    }

    /// <summary>The design's furniture marks (format version 14): what the piece is, and whether it is anchored.</summary>
    private FurnitureMarks? ReadFurniture(JsonFields document)
    {
        JsonFields? fields = ReadObject(document, SceneNames.Furniture);
        if (fields is null)
        {
            return null;
        }

        FurnitureKind? kind = ReadEnum(fields, SceneNames.FurnitureKindName, SceneNames.FurnitureKinds, "furniture kind");
        bool? anchored = ReadBoolean(fields, SceneNames.Anchored);
        RejectUnknownFields(fields);
        return kind is { } k && anchored is { } a ? new FurnitureMarks(k, a) : null;
    }

    /// <summary>
    /// A survey underlay (format version 16, permit-set §5.4). On its own a scene cannot check that the
    /// image it names is there; the container loader does.
    /// </summary>
    private SurveyUnderlay? ReadUnderlay(JsonFields fields)
    {
        int before = problems.Count;
        string? asset = ReadText(fields, SceneNames.Asset);
        string? name = ReadText(fields, SceneNames.Name);
        Pixel? imageA = ReadPixel(fields, SceneNames.ImageA);
        Pixel? imageB = ReadPixel(fields, SceneNames.ImageB);
        Point2? worldA = ReadPoint(fields, SceneNames.WorldA);
        Point2? worldB = ReadPoint(fields, SceneNames.WorldB);
        long? distance = ReadInteger(fields, SceneNames.Distance);
        RejectUnknownFields(fields);
        if (problems.Count > before || asset is null || name is null || imageA is not { } a || imageB is not { } b || worldA is not { } wa || worldB is not { } wb || distance is not { } d)
        {
            return null;
        }

        SurveyUnderlay underlay = new(asset, a, b, wa, wb, new Length(d), name);
        if (SurveyUnderlayRules.Refusal(underlay) is { } why)
        {
            Add(LoadProblemKind.InvalidValue, fields.Path, $"The survey underlay is refused: {why}.");
            return null;
        }

        return underlay;
    }

    private Pixel? ReadPixel(JsonFields parent, string name)
    {
        JsonFields? fields = ReadObject(parent, name);
        if (fields is null)
        {
            return null;
        }

        long? x = ReadInteger(fields, SceneNames.X);
        long? y = ReadInteger(fields, SceneNames.Y);
        RejectUnknownFields(fields);
        return x is { } px && y is { } py ? new Pixel(px, py) : null;
    }

    private SiteValues? ReadSite(JsonFields document)
    {
        JsonFields? fields = ReadObject(document, SceneNames.Site);
        if (fields is null)
        {
            return null;
        }

        int before = problems.Count;
        (bool snowRead, long? snow) = ReadIntegerOrNull(fields, SceneNames.SiteGroundSnowLoad);
        (bool windRead, long? wind) = ReadIntegerOrNull(fields, SceneNames.SiteUltimateWindSpeed);
        (bool sdcRead, string? sdc) = ReadTextOrNull(fields, SceneNames.SiteSeismicDesignCategory);
        (bool frostRead, long? frost) = ReadIntegerOrNull(fields, SceneNames.SiteFrostDepth);
        (bool widthRead, long? width) = ReadIntegerOrNull(fields, SceneNames.SiteBuildingWidth);
        (bool liveRead, long? live) = ReadIntegerOrNull(fields, SceneNames.SiteRoofLiveLoad);
        (bool bearingRead, long? bearing) = ReadIntegerOrNull(fields, SceneNames.SiteSoilBearing);
        long? north = ReadInteger(fields, SceneNames.SiteNorth);
        (bool underlayRead, SurveyUnderlay? underlay) = ReadNullable(fields, SceneNames.Underlay, ReadUnderlay);
        (bool sourceRead, SiteSource? source) = ReadSiteSource(fields);
        RejectUnknownFields(fields);
        if (problems.Count > before || !snowRead || !windRead || !sdcRead || !frostRead || !widthRead || !liveRead || !bearingRead || !sourceRead)
        {
            return null;
        }

        void Refuse(string name, string why) => Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{name}", why);
        if (snow is < 0 or > int.MaxValue)
        {
            Refuse(SceneNames.SiteGroundSnowLoad, "A ground snow load is a whole number of psf, not negative, or null when not entered.");
        }

        if (wind is < 0 or > int.MaxValue)
        {
            Refuse(SceneNames.SiteUltimateWindSpeed, "A wind speed is a whole number of mph, not negative, or null when not entered.");
        }

        if (sdc is { Length: 0 })
        {
            Refuse(SceneNames.SiteSeismicDesignCategory, "A seismic design category is text, or null when not entered; this one is empty.");
        }

        if (live is < 0 or > int.MaxValue)
        {
            Refuse(SceneNames.SiteRoofLiveLoad, "A roof live load is a whole number of psf, not negative, or null when not entered.");
        }

        if (bearing is < 0 or > int.MaxValue)
        {
            Refuse(SceneNames.SiteSoilBearing, "A soil bearing value is a whole number of psf, not negative, or null when not entered.");
        }

        if (frost is < 0)
        {
            Refuse(SceneNames.SiteFrostDepth, "A frost depth is not negative, or null when not entered.");
        }

        if (width is <= 0)
        {
            Refuse(SceneNames.SiteBuildingWidth, "A building width is greater than zero, or null when not entered.");
        }

        return problems.Count > before
            ? null
            : new SiteValues(
                (int?)snow,
                (int?)wind,
                sdc,
                frost is { } f ? new Length(f) : null,
                width is { } w ? new Length(w) : null,
                (int?)live,
                source)
            {
                SoilBearingPsf = (int?)bearing,
                North = new Angle(north ?? 0),
                Underlay = underlayRead ? underlay : null,
            };
    }

    private (bool Read, SiteSource? Source) ReadSiteSource(JsonFields site)
    {
        JsonElement? element = Take(site, SceneNames.SiteSource);
        if (element is not { } value)
        {
            return (false, null);
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return (true, null);
        }

        JsonFields? fields = ReadFields(value, $"{site.Path}/{SceneNames.SiteSource}", $"\"{SceneNames.SiteSource}\"");
        if (fields is null)
        {
            return (false, null);
        }

        string? text = ReadText(fields, SceneNames.SiteSourceText);
        (bool onRead, DateOnly? on) = ReadDateOrNull(fields, SceneNames.SiteSourceOn);
        RejectUnknownFields(fields);
        return text is not null && onRead ? (true, new SiteSource(text, on)) : (false, null);
    }

    /// <summary>A box's wall inputs (format version 6): <c>null</c>, or what it supports and its stud spacing, not both null; version 18 adds the entered bracing check, which can be all a wall says.</summary>
    private (bool Read, WallInputs? Inputs, EnteredBracing? Entered) ReadWallInputs(JsonFields box)
    {
        JsonElement? element = Take(box, SceneNames.Wall);
        if (element is not { } value)
        {
            return (false, null, null);
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return (true, null, null);
        }

        JsonFields? fields = ReadFields(value, $"{box.Path}/{SceneNames.Wall}", $"\"{SceneNames.Wall}\"");
        if (fields is null)
        {
            return (false, null, null);
        }

        int before = problems.Count;
        (bool supportsRead, string? supports) = ReadTextOrNull(fields, SceneNames.WallSupports);
        (bool spacingRead, long? spacing) = ReadIntegerOrNull(fields, SceneNames.WallStudSpacing);
        (bool bracingRead, ImmutableArray<BracingAssignment> bracing) = ReadBracing(fields);
        (bool sideRead, WallSide? side) = ReadEnumOrNull(fields, SceneNames.WallSide, SceneNames.WallSides, "wall side");
        (bool bearingRead, bool? bearing) = ReadBooleanOrNull(fields, SceneNames.WallBearing);
        (bool headerRead, TypedHeader? header) = ReadTypedHeader(fields);
        (bool enteredRead, EnteredBracing? entered) = ReadNullable(fields, SceneNames.EnteredBracing, ReadEnteredBracing);
        RejectUnknownFields(fields);
        if (problems.Count > before || !supportsRead || !spacingRead || !bracingRead || !sideRead || !bearingRead || !headerRead || !enteredRead)
        {
            return (false, null, null);
        }

        if (supports is { Length: 0 })
        {
            Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{SceneNames.WallSupports}", "What a wall supports is a value from the code's table, or null when not chosen; this one is empty.");
            return (false, null, null);
        }

        if (spacing is <= 0)
        {
            Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{SceneNames.WallStudSpacing}", "A stud spacing is greater than zero, or null for the default.");
            return (false, null, null);
        }

        if (supports is null && spacing is null && bracing.IsEmpty && side is null && bearing is null && header is null && entered is null)
        {
            Add(LoadProblemKind.InvalidValue, fields.Path, "A wall with nothing entered is written \"wall\": null, not an object of nulls.");
            return (false, null, null);
        }

        WallInputs? inputs = new WallInputs(supports, spacing is { } s ? new Length(s) : null, bracing) { Side = side, Bearing = bearing, Header = header }.OrNull();
        return (true, inputs, entered);
    }

    /// <summary>A spelled-out value or <c>null</c>: whether it was read without a problem, and the value.</summary>
    private (bool Read, T? Value) ReadEnumOrNull<T>(JsonFields fields, string name, (T Value, string Text)[] table, string what)
        where T : struct, Enum
    {
        if (fields.IsNull(name))
        {
            fields.Take(name);
            return (true, null);
        }

        int before = problems.Count;
        T? value = ReadEnum(fields, name, table, what);
        return (problems.Count == before && value is not null, value);
    }

    /// <summary><c>true</c>, <c>false</c> or <c>null</c>: whether it was read without a problem, and the value.</summary>
    private (bool Read, bool? Value) ReadBooleanOrNull(JsonFields fields, string name)
    {
        if (fields.IsNull(name))
        {
            fields.Take(name);
            return (true, null);
        }

        int before = problems.Count;
        bool? value = ReadBoolean(fields, name);
        return (problems.Count == before && value is not null, value);
    }

    /// <summary>A not-bearing wall's typed header (format version 10): <c>null</c>, or plies 1–3 of a named lumber.</summary>
    private (bool Read, TypedHeader? Header) ReadTypedHeader(JsonFields wall)
    {
        if (wall.IsNull(SceneNames.WallHeader))
        {
            wall.Take(SceneNames.WallHeader);
            return (true, null);
        }

        JsonFields? fields = ReadObject(wall, SceneNames.WallHeader);
        if (fields is null)
        {
            return (false, null);
        }

        int before = problems.Count;
        long? plies = ReadInteger(fields, SceneNames.HeaderPlies);
        string? lumber = ReadText(fields, SceneNames.HeaderLumber);
        RejectUnknownFields(fields);
        if (plies is { } p && (p < 1 || p > 3))
        {
            Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{SceneNames.HeaderPlies}", $"A header has 1 to 3 plies; this one has {p.ToString(CultureInfo.InvariantCulture)}.");
        }

        if (lumber is { Length: 0 })
        {
            Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{SceneNames.HeaderLumber}", "A header's lumber is named, e.g. \"2x6\"; this one is empty.");
        }

        return problems.Count == before && plies is { } n && lumber is not null ? (true, new TypedHeader((int)n, lumber)) : (false, null);
    }

    /// <summary>A field that is an object or <c>null</c>: whether it read without a problem, and what it read.</summary>
    private (bool Read, T? Value) ReadNullable<T>(JsonFields box, string name, Func<JsonFields, T?> read)
        where T : class
    {
        JsonElement? element = Take(box, name);
        if (element is not { } value)
        {
            return (false, null);
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return (true, null);
        }

        JsonFields? fields = ReadFields(value, $"{box.Path}/{name}", $"\"{name}\"");
        if (fields is null)
        {
            return (false, null);
        }

        int before = problems.Count;
        T? read1 = read(fields);
        return problems.Count == before && read1 is not null ? (true, read1) : (false, null);
    }

    /// <summary>A length greater than zero, or a problem naming what it is.</summary>
    private Length? PositiveLength(JsonFields fields, string name, string what)
    {
        long? units = ReadInteger(fields, name);
        if (units is <= 0)
        {
            Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{name}", $"{what} is longer than zero.");
            return null;
        }

        return units is { } u ? new Length(u) : null;
    }

    /// <summary>A length of zero or more, or a problem naming what it is.</summary>
    private Length? NonNegativeLength(JsonFields fields, string name, string what)
    {
        long? units = ReadInteger(fields, name);
        if (units is < 0)
        {
            Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{name}", $"{what} is zero or more.");
            return null;
        }

        return units is { } u ? new Length(u) : null;
    }

    /// <summary>Text that is not empty (a lumber name), or a problem.</summary>
    private string? Named(JsonFields fields, string name, string what)
    {
        string? text = ReadText(fields, name);
        if (text is { Length: 0 })
        {
            Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{name}", $"{what} is named; this one is empty.");
            return null;
        }

        return text;
    }

    /// <summary>A whole number at least <paramref name="least"/>, or a problem.</summary>
    private int? AtLeast(JsonFields fields, string name, long least, string what)
    {
        long? number = ReadInteger(fields, name);
        if (number is { } n && (n < least || n > int.MaxValue))
        {
            Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{name}", $"{what} is at least {least}; this one says {n}.");
            return null;
        }

        return (int?)number;
    }

    private BeamSpec? ReadBeam(JsonFields parent)
    {
        JsonFields? fields = ReadObject(parent, SceneNames.Beam);
        if (fields is null)
        {
            return null;
        }

        long? plies = ReadInteger(fields, SceneNames.Plies);
        string? lumber = Named(fields, SceneNames.Lumber, "A beam's lumber");
        RejectUnknownFields(fields);
        if (plies is { } p && (p < 1 || p > 3))
        {
            Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{SceneNames.Plies}", $"A beam has 1 to 3 plies; this one says {p}.");
            return null;
        }

        return plies is { } count && lumber is not null ? new BeamSpec((int)count, lumber) : null;
    }

    /// <summary>A deck's inputs (format version 13, deck-and-porch §7).</summary>
    private DeckInputs? ReadDeck(JsonFields fields)
    {
        int before = problems.Count;
        string? direction = ReadText(fields, SceneNames.JoistDirection);
        Length? spacing = PositiveLength(fields, SceneNames.JoistSpacing, "A joist spacing");
        string? joist = Named(fields, SceneNames.Joist, "A joist");
        BeamSpec? beam = ReadBeam(fields);
        string? post = Named(fields, SceneNames.Post, "A post");
        int? posts = AtLeast(fields, SceneNames.PostCount, 2, "A deck's post count");
        Length? cantilever = NonNegativeLength(fields, SceneNames.Cantilever, "A cantilever");
        string? decking = Named(fields, SceneNames.Decking, "Decking");
        Length? gap = NonNegativeLength(fields, SceneNames.DeckingGap, "A decking gap");
        bool? blocking = ReadBoolean(fields, SceneNames.Blocking);
        (bool supportsRead, string? supports) = ReadTextOrNull(fields, SceneNames.Supports);
        (bool speciesRead, string? species) = ReadTextOrNull(fields, SceneNames.Species);
        (bool footingRead, long? footing) = ReadIntegerOrNull(fields, SceneNames.FootingDepth);
        ImmutableList<HardwareItem>? hardware = ReadHardware(fields);
        (bool guardRead, GuardInputs? guard) = ReadNullable(fields, SceneNames.Guard, ReadGuard);
        (bool stairRead, StairInputs? stair) = ReadNullable(fields, SceneNames.Stair, ReadStair);
        RejectUnknownFields(fields);

        if (direction is not null && direction != SceneNames.Spell(SceneNames.JoistDirections, JoistDirection.Out))
        {
            Add(
                LoadProblemKind.InvalidValue,
                $"{fields.Path}/{SceneNames.JoistDirection}",
                $"\"{direction}\" is not a joist direction napkin builds: only \"out\" (joists along the house need two beams; not in this version).");
        }

        if (footing is < 0)
        {
            Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{SceneNames.FootingDepth}", "A footing depth is zero or more, or null when not entered.");
        }

        return problems.Count > before || !supportsRead || !speciesRead || !footingRead || !guardRead || !stairRead
               || spacing is not { } s || joist is null || beam is null || post is null || posts is not { } n
               || cantilever is not { } c || decking is null || gap is not { } g || blocking is not { } b || hardware is null
            ? null
            : new DeckInputs(JoistDirection.Out, s, joist, beam, post, n, c, decking, g, b, supports, species, footing is { } f ? new Length(f) : null, guard, stair)
            {
                Hardware = hardware,
            };
    }

    private GuardInputs? ReadGuard(JsonFields fields)
    {
        Length? height = PositiveLength(fields, SceneNames.Height, "A guard's height");
        Length? spacing = PositiveLength(fields, SceneNames.GuardPostSpacing, "A guard's post spacing");
        Length? gap = NonNegativeLength(fields, SceneNames.BalusterGap, "A baluster gap");
        Length? clearance = NonNegativeLength(fields, SceneNames.BottomClearance, "A guard's bottom clearance");
        string? post = Named(fields, SceneNames.Post, "A guard post");
        string? rail = Named(fields, SceneNames.Rail, "A guard rail");
        string? cap = Named(fields, SceneNames.Cap, "A guard cap");
        string? baluster = Named(fields, SceneNames.Baluster, "A baluster");
        RejectUnknownFields(fields);
        return height is { } h && spacing is { } s && gap is { } g && clearance is { } c && post is not null && rail is not null && cap is not null && baluster is not null
            ? new GuardInputs(h, s, g, c, post, rail, cap, baluster)
            : null;
    }

    private StairInputs? ReadStair(JsonFields fields)
    {
        DeckEdge? edge = ReadEnum(fields, SceneNames.Edge, SceneNames.DeckEdges, "deck edge");
        Length? at = NonNegativeLength(fields, SceneNames.At, "Where a stair starts along its edge");
        Length? width = PositiveLength(fields, SceneNames.StairWidth, "A stair's width");
        Length? run = PositiveLength(fields, SceneNames.Run, "A stair's run");
        (bool risersRead, long? risers) = ReadIntegerOrNull(fields, SceneNames.Risers);
        int? stringers = AtLeast(fields, SceneNames.Stringers, 2, "A stair's stringer count");
        string? stringer = Named(fields, SceneNames.Stringer, "A stringer");
        int? boards = AtLeast(fields, SceneNames.TreadBoards, 1, "A tread's board count");
        RejectUnknownFields(fields);
        if (risers is < 2)
        {
            Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{SceneNames.Risers}", "A stair has at least 2 risers, or null for napkin to work them out.");
            return null;
        }

        return risersRead && edge is { } e && at is { } a && width is { } w && run is { } r && stringers is { } n && stringer is not null && boards is { } t
            ? new StairInputs(e, a, w, r, (int?)risers, n, stringer, t)
            : null;
    }

    /// <summary>A shed roof's inputs (format version 13, deck-and-porch §7).</summary>
    private RoofInputs? ReadRoof(JsonFields fields)
    {
        int before = problems.Count;
        Length? spacing = PositiveLength(fields, SceneNames.RafterSpacing, "A rafter spacing");
        string? rafter = Named(fields, SceneNames.Rafter, "A rafter");
        string? ledger = Named(fields, SceneNames.Ledger, "A ledger");
        Length? overhang = NonNegativeLength(fields, SceneNames.Overhang, "An overhang");
        bool? blocking = ReadBoolean(fields, SceneNames.Blocking);
        (bool sheathingRead, string? sheathing) = ReadTextOrNull(fields, SceneNames.Sheathing);
        Roofing? roofing = null;
        if (ReadObject(fields, SceneNames.Roofing) is { } covering)
        {
            string? name = Named(covering, SceneNames.Name, "Roofing");
            (bool coverageRead, long? coverage) = ReadIntegerOrNull(covering, SceneNames.Coverage);
            long? waste = ReadInteger(covering, SceneNames.Waste);
            RejectUnknownFields(covering);
            if (coverage is <= 0)
            {
                Add(LoadProblemKind.InvalidValue, $"{covering.Path}/{SceneNames.Coverage}", "A roofing coverage is more than zero square feet, or null when not typed.");
            }
            else if (waste is < 0)
            {
                Add(LoadProblemKind.InvalidValue, $"{covering.Path}/{SceneNames.Waste}", "A waste allowance is a whole percent, zero or more.");
            }
            else if (name is not null && coverageRead && waste is { } w)
            {
                roofing = new Roofing(name, (int?)coverage, (int)w);
            }
        }

        RoofLowEnd? low = null;
        if (ReadObject(fields, SceneNames.LowEnd) is { } end)
        {
            string? kind = ReadText(end, SceneNames.Kind);
            if (kind == SceneNames.LowEndWall)
            {
                low = ReadEntityReference(end, SceneNames.LowEndWall, typeof(Box)) is { } wall ? new WallLowEnd(wall) : null;
            }
            else if (kind == SceneNames.LowEndBeam)
            {
                BeamSpec? beam = ReadBeam(end);
                string? post = Named(end, SceneNames.Post, "A post");
                int? posts = AtLeast(end, SceneNames.PostCount, 2, "A roof beam's post count");
                low = beam is not null && post is not null && posts is { } n ? new BeamLowEnd(beam, post, n) : null;
            }
            else if (kind is not null)
            {
                Add(
                    LoadProblemKind.InvalidValue,
                    $"{end.Path}/{SceneNames.Kind}",
                    $"\"{kind}\" is not a roof's low end. The low ends are: {SceneNames.List(SceneNames.LowEndWall, SceneNames.LowEndBeam)}.");
            }

            RejectUnknownFields(end);
        }

        RejectUnknownFields(fields);
        return problems.Count > before || !sheathingRead || spacing is not { } s || rafter is null || ledger is null
               || overhang is not { } o || blocking is not { } b || roofing is null || low is null
            ? null
            : new RoofInputs(s, rafter, ledger, o, b, sheathing, roofing, low);
    }

    /// <summary>
    /// An opening's fill (format version 13) and its header row entered by hand (format version
    /// 17), both required and each a value or null; <c>"opening": null</c> when it has neither, and
    /// an object holding two nulls is refused, so there is one spelling of that.
    /// </summary>
    private (bool Read, OpeningFill? Fill, EnteredHeader? Entered) ReadOpening(JsonFields box)
    {
        JsonElement? element = Take(box, SceneNames.Opening);
        if (element is not { } value)
        {
            return (false, null, null);
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return (true, null, null);
        }

        JsonFields? fields = ReadFields(value, $"{box.Path}/{SceneNames.Opening}", $"\"{SceneNames.Opening}\"");
        if (fields is null)
        {
            return (false, null, null);
        }

        int before = problems.Count;
        (bool fillRead, OpeningFill? fill) = ReadEnumOrNull(fields, SceneNames.Fill, SceneNames.Fills, "fill");
        (bool enteredRead, EnteredHeader? entered) = ReadNullable(fields, SceneNames.EnteredHeader, ReadEnteredHeader);
        RejectUnknownFields(fields);
        if (problems.Count > before || !fillRead || !enteredRead)
        {
            return (false, null, null);
        }

        if (fill is null && entered is null)
        {
            Add(LoadProblemKind.InvalidValue, fields.Path, "An opening with no fill and no entered header row is written \"opening\": null.");
            return (false, null, null);
        }

        return (true, fill, entered);
    }

    /// <summary>
    /// A header row a person entered from their own copy of the code (format version 17,
    /// manual-code-values §7.1): every field required, the citation's three texts and the name
    /// never empty, each refusal naming its field. The lumber is not checked against the library.
    /// </summary>
    private EnteredHeader? ReadEnteredHeader(JsonFields fields)
    {
        int before = problems.Count;
        long? plies = ReadInteger(fields, SceneNames.Plies);
        string? lumber = ReadText(fields, SceneNames.Lumber);
        long? jacks = ReadInteger(fields, SceneNames.JackStuds);
        long? kings = ReadInteger(fields, SceneNames.KingStuds);
        EnteredCitation? citation = ReadObject(fields, SceneNames.EnteredCitation) is { } cited ? ReadEnteredCitation(cited) : null;
        string? by = ReadText(fields, SceneNames.EnteredBy);
        (bool onRead, DateOnly? on) = ReadDateOrNull(fields, SceneNames.EnteredOn);
        EnteredHeaderInputs? inputs = ReadObject(fields, SceneNames.EnteredFor) is { } entered ? ReadEnteredFor(entered) : null;
        RejectUnknownFields(fields);
        if (problems.Count > before || plies is null || lumber is null || jacks is null || kings is null || citation is null || by is null || !onRead || inputs is null)
        {
            return null;
        }

        void Refuse(string name, string why) => Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{name}", why);
        if (plies is < 1 or > int.MaxValue)
        {
            Refuse(SceneNames.Plies, "An entered header has at least one ply.");
        }

        if (jacks is < 0 or > int.MaxValue)
        {
            Refuse(SceneNames.JackStuds, "An entered row's jack stud count is a whole number, not negative.");
        }

        if (kings is < 0 or > int.MaxValue)
        {
            Refuse(SceneNames.KingStuds, "An entered row's king stud count is a whole number, not negative.");
        }

        if (lumber.Trim().Length == 0)
        {
            Refuse(SceneNames.Lumber, "An entered header names its lumber; this one is empty.");
        }

        if (by.Trim().Length == 0)
        {
            Refuse(SceneNames.EnteredBy, "An entered row says who entered it; this one is empty.");
        }

        if (on is null)
        {
            Refuse(SceneNames.EnteredOn, "An entered row has the date it was entered, written yyyy-MM-dd; this one is null.");
        }

        if (problems.Count > before)
        {
            return null;
        }

        EnteredHeader row = new((int)plies, lumber, (int)jacks, (int)kings, citation, by, on!.Value, inputs);

        // Every refusal above is the rules' own, named by field; this is the net under them, so the
        // loader and the updater can never disagree about what a row may be.
        if (EnteredHeaderRules.Refusal(row) is { } why)
        {
            Add(LoadProblemKind.InvalidValue, fields.Path, $"This entered header row is refused: {why}.");
            return null;
        }

        return row;
    }

    /// <summary>Where an entered row was read: the code, table and location, never empty, and notes or null.</summary>
    private EnteredCitation? ReadEnteredCitation(JsonFields fields)
    {
        int before = problems.Count;
        string? code = ReadText(fields, SceneNames.Code);
        string? table = ReadText(fields, SceneNames.CitationTable);
        string? location = ReadText(fields, SceneNames.CitationLocation);
        (bool notesRead, string? notes) = ReadTextOrNull(fields, SceneNames.CitationNotes);
        RejectUnknownFields(fields);
        if (problems.Count > before || code is null || table is null || location is null || !notesRead)
        {
            return null;
        }

        foreach ((string name, string text) in new[] { (SceneNames.Code, code), (SceneNames.CitationTable, table), (SceneNames.CitationLocation, location) })
        {
            if (text.Trim().Length == 0)
            {
                Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{name}", $"An entered row says where it was read: its \"{name}\" is empty.");
            }
        }

        if (notes is { Length: 0 })
        {
            Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{SceneNames.CitationNotes}", "An entered row's notes are text, or null when there are none; these are empty.");
        }

        return problems.Count > before ? null : new EnteredCitation(code, table, location, notes);
    }

    /// <summary>The inputs an entered row was entered for: the pack, the wall's side and supports, the span and the six site values, each a value or null.</summary>
    private EnteredHeaderInputs? ReadEnteredFor(JsonFields fields)
    {
        int before = problems.Count;
        string? pack = ReadText(fields, SceneNames.CodePack);
        WallSide? side = ReadEnum(fields, SceneNames.WallSide, SceneNames.WallSides, "wall side");
        string? supports = ReadText(fields, SceneNames.WallSupports);
        long? span = ReadInteger(fields, SceneNames.EnteredSpan);
        (bool snowRead, long? snow) = ReadIntegerOrNull(fields, SceneNames.SiteGroundSnowLoad);
        (bool windRead, long? wind) = ReadIntegerOrNull(fields, SceneNames.SiteUltimateWindSpeed);
        (bool sdcRead, string? sdc) = ReadTextOrNull(fields, SceneNames.SiteSeismicDesignCategory);
        (bool frostRead, long? frost) = ReadIntegerOrNull(fields, SceneNames.SiteFrostDepth);
        (bool widthRead, long? width) = ReadIntegerOrNull(fields, SceneNames.SiteBuildingWidth);
        (bool liveRead, long? live) = ReadIntegerOrNull(fields, SceneNames.SiteRoofLiveLoad);
        RejectUnknownFields(fields);
        if (problems.Count > before || pack is null || side is null || supports is null || span is null
            || !snowRead || !windRead || !sdcRead || !frostRead || !widthRead || !liveRead)
        {
            return null;
        }

        void Refuse(string name, string why) => Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{name}", why);
        if (!EnteredHeaderRules.IsPackId(pack))
        {
            Refuse(SceneNames.CodePack, $"\"{pack}\" is not a code pack id (lower case, like us-ct-2022).");
        }

        if (supports.Trim().Length == 0)
        {
            Refuse(SceneNames.WallSupports, "An entered row says what the wall supports; this one is empty.");
        }

        if (span <= 0)
        {
            Refuse(SceneNames.EnteredSpan, "An entered row's header span is longer than zero.");
        }

        foreach ((string name, long? value) in new[] { (SceneNames.SiteGroundSnowLoad, snow), (SceneNames.SiteUltimateWindSpeed, wind), (SceneNames.SiteRoofLiveLoad, live) })
        {
            if (value is < 0 or > int.MaxValue)
            {
                Refuse(name, "A load or a wind speed is a whole number, not negative, or null when it was not entered.");
            }
        }

        if (sdc is { Length: 0 })
        {
            Refuse(SceneNames.SiteSeismicDesignCategory, "A seismic design category is text, or null when it was not entered; this one is empty.");
        }

        if (frost is < 0)
        {
            Refuse(SceneNames.SiteFrostDepth, "A frost depth is not negative, or null when it was not entered.");
        }

        if (width is <= 0)
        {
            Refuse(SceneNames.SiteBuildingWidth, "A building width is longer than zero, or null when it was not entered.");
        }

        return problems.Count > before ? null : new EnteredHeaderInputs(
            pack,
            side.Value,
            supports,
            new Length(span.Value),
            (int?)snow,
            (int?)wind,
            sdc,
            frost is { } f ? new Length(f) : null,
            width is { } w ? new Length(w) : null,
            (int?)live);
    }

    /// <summary>
    /// A bracing check a person entered from their own copy of the code (format version 18,
    /// manual-code-values §3.5): every field required, each refusal naming its field.
    /// </summary>
    private EnteredBracing? ReadEnteredBracing(JsonFields fields)
    {
        int before = problems.Count;
        long? required = ReadInteger(fields, SceneNames.EnteredRequired);
        long? provided = ReadInteger(fields, SceneNames.EnteredProvided);
        EnteredCitation? citation = ReadObject(fields, SceneNames.EnteredCitation) is { } cited ? ReadEnteredCitation(cited) : null;
        string? by = ReadText(fields, SceneNames.EnteredBy);
        (bool onRead, DateOnly? on) = ReadDateOrNull(fields, SceneNames.EnteredOn);
        EnteredBracingInputs? inputs = ReadObject(fields, SceneNames.EnteredFor) is { } entered ? ReadEnteredBracingFor(entered) : null;
        RejectUnknownFields(fields);
        if (problems.Count > before || required is null || provided is null || citation is null || by is null || !onRead || inputs is null)
        {
            return null;
        }

        void Refuse(string name, string why) => Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{name}", why);
        if (required < 0)
        {
            Refuse(SceneNames.EnteredRequired, "An entered bracing check's required length is not negative.");
        }

        if (provided < 0)
        {
            Refuse(SceneNames.EnteredProvided, "An entered bracing check's provided length is not negative.");
        }

        if (by.Trim().Length == 0)
        {
            Refuse(SceneNames.EnteredBy, "An entered check says who entered it; this one is empty.");
        }

        if (on is null)
        {
            Refuse(SceneNames.EnteredOn, "An entered check has the date it was entered, written yyyy-MM-dd; this one is null.");
        }

        if (problems.Count > before)
        {
            return null;
        }

        EnteredBracing row = new(new Length(required.Value), new Length(provided.Value), citation, by, on!.Value, inputs);

        // The rules' own refusals are named by field above; this is the net under them.
        if (EnteredBracingRules.Refusal(row) is { } why)
        {
            Add(LoadProblemKind.InvalidValue, fields.Path, $"This entered bracing check is refused: {why}.");
            return null;
        }

        return row;
    }

    /// <summary>The inputs an entered bracing check was entered for: the pack, the wall's length and height, each segment's length and the six site values.</summary>
    private EnteredBracingInputs? ReadEnteredBracingFor(JsonFields fields)
    {
        int before = problems.Count;
        string? pack = ReadText(fields, SceneNames.CodePack);
        long? wallLength = ReadInteger(fields, SceneNames.EnteredWallLength);
        long? wallHeight = ReadInteger(fields, SceneNames.EnteredWallHeight);
        List<Length> segments = [];
        if (Take(fields, SceneNames.EnteredSegments) is not { } segmentsValue)
        {
            Add(LoadProblemKind.MissingField, $"{fields.Path}/{SceneNames.EnteredSegments}", $"The field \"{SceneNames.EnteredSegments}\" is required and is not there.");
        }
        else if (segmentsValue.ValueKind != JsonValueKind.Array)
        {
            Add(LoadProblemKind.Malformed, $"{fields.Path}/{SceneNames.EnteredSegments}", $"Expected \"{SceneNames.EnteredSegments}\" to be an array, and found {Describe(segmentsValue)}.");
        }
        else
        {
            int index = 0;
            foreach (JsonElement item in segmentsValue.EnumerateArray())
            {
                string path = $"{fields.Path}/{SceneNames.EnteredSegments}/{index.ToString(CultureInfo.InvariantCulture)}";
                index++;
                if (item.ValueKind == JsonValueKind.Number && item.TryGetInt64(out long units))
                {
                    segments.Add(new Length(units));
                }
                else
                {
                    Add(LoadProblemKind.Malformed, path, $"Expected a segment length as a whole number, and found {Describe(item)}.");
                }
            }
        }

        (bool snowRead, long? snow) = ReadIntegerOrNull(fields, SceneNames.SiteGroundSnowLoad);
        (bool windRead, long? wind) = ReadIntegerOrNull(fields, SceneNames.SiteUltimateWindSpeed);
        (bool sdcRead, string? sdc) = ReadTextOrNull(fields, SceneNames.SiteSeismicDesignCategory);
        (bool frostRead, long? frost) = ReadIntegerOrNull(fields, SceneNames.SiteFrostDepth);
        (bool widthRead, long? width) = ReadIntegerOrNull(fields, SceneNames.SiteBuildingWidth);
        (bool liveRead, long? live) = ReadIntegerOrNull(fields, SceneNames.SiteRoofLiveLoad);
        RejectUnknownFields(fields);
        if (problems.Count > before || pack is null || wallLength is null || wallHeight is null
            || !snowRead || !windRead || !sdcRead || !frostRead || !widthRead || !liveRead)
        {
            return null;
        }

        void Refuse(string name, string why) => Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{name}", why);
        if (!EnteredHeaderRules.IsPackId(pack))
        {
            Refuse(SceneNames.CodePack, $"\"{pack}\" is not a code pack id (lower case, like us-ct-2022).");
        }

        if (wallLength <= 0)
        {
            Refuse(SceneNames.EnteredWallLength, "An entered check's wall length is longer than zero.");
        }

        if (wallHeight <= 0)
        {
            Refuse(SceneNames.EnteredWallHeight, "An entered check's wall height is longer than zero.");
        }

        if (segments.Any(length => length <= Length.Zero))
        {
            Refuse(SceneNames.EnteredSegments, "An entered check's segment lengths are each longer than zero.");
        }

        foreach ((string name, long? value) in new[] { (SceneNames.SiteGroundSnowLoad, snow), (SceneNames.SiteUltimateWindSpeed, wind), (SceneNames.SiteRoofLiveLoad, live) })
        {
            if (value is < 0 or > int.MaxValue)
            {
                Refuse(name, "A load or a wind speed is a whole number, not negative, or null when it was not entered.");
            }
        }

        if (sdc is { Length: 0 })
        {
            Refuse(SceneNames.SiteSeismicDesignCategory, "A seismic design category is text, or null when it was not entered; this one is empty.");
        }

        if (frost is < 0)
        {
            Refuse(SceneNames.SiteFrostDepth, "A frost depth is not negative, or null when it was not entered.");
        }

        if (width is <= 0)
        {
            Refuse(SceneNames.SiteBuildingWidth, "A building width is longer than zero, or null when it was not entered.");
        }

        return problems.Count > before ? null : new EnteredBracingInputs(
            pack,
            new Length(wallLength.Value),
            new Length(wallHeight.Value),
            [.. segments],
            (int?)snow,
            (int?)wind,
            sdc,
            frost is { } f ? new Length(f) : null,
            width is { } w ? new Length(w) : null,
            (int?)live);
    }

    /// <summary>A room's finishes and measurements (format version 10), or <c>"room": null</c>.</summary>
    private (bool Read, RoomInputs? Room) ReadRoom(JsonFields box)
    {
        JsonElement? element = Take(box, SceneNames.Room);
        if (element is not { } value)
        {
            return (false, null);
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return (true, null);
        }

        JsonFields? fields = ReadFields(value, $"{box.Path}/{SceneNames.Room}", $"\"{SceneNames.Room}\"");
        if (fields is null)
        {
            return (false, null);
        }

        int before = problems.Count;
        RoomSurfaces? drywall = ReadEnum(fields, SceneNames.RoomDrywall, SceneNames.Surfaces, "drywall choice");
        (bool sheetRead, SheetSize? sheet) = ReadSheet(fields);
        InsulatedWalls? insulation = ReadEnum(fields, SceneNames.RoomInsulation, SceneNames.Insulated, "insulation choice");
        InsulationBy? by = ReadEnum(fields, SceneNames.RoomInsulationBy, SceneNames.InsulationWays, "way to take off insulation");
        long? insulationCoverage = ReadPositiveOrNull(fields, SceneNames.RoomInsulationCoverage, "A coverage is more than zero square feet, or null when not typed.");
        RoomSurfaces? paint = ReadEnum(fields, SceneNames.RoomPaint, SceneNames.Surfaces, "paint choice");
        long? coats = ReadPositiveOrNull(fields, SceneNames.RoomPaintCoats, "Paint takes at least one coat, or null when not typed.");
        long? paintCoverage = ReadPositiveOrNull(fields, SceneNames.RoomPaintCoverage, "A coverage is more than zero square feet, or null when not typed.");
        bool? flooring = ReadBoolean(fields, SceneNames.RoomFlooring);
        long? waste = ReadInteger(fields, SceneNames.RoomFlooringWaste);
        long? box2 = ReadPositiveOrNull(fields, SceneNames.RoomFlooringBox, "A coverage is more than zero square feet, or null when not typed.");
        bool? baseboard = ReadBoolean(fields, SceneNames.RoomBaseboard);
        long? stick = ReadPositiveOrNull(fields, SceneNames.RoomBaseboardStick, "A baseboard stick is longer than zero, or null when not typed.");
        MeasuredRoom? measured = ReadMeasured(fields);
        RejectUnknownFields(fields);

        if (waste is < 0)
        {
            Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{SceneNames.RoomFlooringWaste}", "A waste allowance is a whole percent, zero or more.");
        }

        if (problems.Count > before || !sheetRead || drywall is not { } d || insulation is not { } i || by is not { } b || paint is not { } pt
            || flooring is not { } f || waste is not { } w || baseboard is not { } bb || measured is null)
        {
            return (false, null);
        }

        return (true, new RoomInputs(
            d, sheet, i, b, (int?)insulationCoverage, pt, (int?)coats, (int?)paintCoverage, f, (int)w, (int?)box2, bb,
            stick is { } l ? new Length(l) : null, measured));
    }

    /// <summary>A whole number greater than zero, or <c>null</c>; a problem naming <paramref name="rule"/> otherwise.</summary>
    private long? ReadPositiveOrNull(JsonFields fields, string name, string rule)
    {
        (bool read, long? number) = ReadIntegerOrNull(fields, name);
        if (read && number is <= 0)
        {
            Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{name}", rule);
            return null;
        }

        return number;
    }

    private (bool Read, SheetSize? Sheet) ReadSheet(JsonFields room)
    {
        if (room.IsNull(SceneNames.RoomSheet))
        {
            room.Take(SceneNames.RoomSheet);
            return (true, null);
        }

        JsonFields? fields = ReadObject(room, SceneNames.RoomSheet);
        if (fields is null)
        {
            return (false, null);
        }

        long? width = ReadInteger(fields, SceneNames.SheetWidth);
        long? length = ReadInteger(fields, SceneNames.SheetLength);
        RejectUnknownFields(fields);
        foreach ((string name, long? size) in new[] { (SceneNames.SheetWidth, width), (SceneNames.SheetLength, length) })
        {
            if (size is <= 0)
            {
                Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{name}", "A sheet's side is longer than zero.");
                return (false, null);
            }
        }

        return width is { } w && length is { } l ? (true, new SheetSize(new Length(w), new Length(l))) : (false, null);
    }

    private MeasuredRoom? ReadMeasured(JsonFields room)
    {
        JsonFields? fields = ReadObject(room, SceneNames.RoomMeasured);
        if (fields is null)
        {
            return null;
        }

        int before = problems.Count;
        Length? Read(string name)
            => ReadPositiveOrNull(fields, name, "A measured length is longer than zero, or null when not measured.") is { } units ? new Length(units) : null;

        MeasuredRoom measured = new(
            Read(SceneNames.South), Read(SceneNames.North), Read(SceneNames.East), Read(SceneNames.West),
            Read(SceneNames.MeasuredDiagonal1), Read(SceneNames.MeasuredDiagonal2));
        RejectUnknownFields(fields);
        return problems.Count == before ? measured : null;
    }

    /// <summary>
    /// A wall's bracing assignments (format version 8): <c>null</c>, or a non-empty array of
    /// <c>{ "from": id or null, "to": id or null, "method": text }</c>, each segment once. The ids
    /// name the openings bounding a segment and are not references: one that names no opening is
    /// kept (docs/building.md says why).
    /// </summary>
    private (bool Read, ImmutableArray<BracingAssignment> Bracing) ReadBracing(JsonFields wall)
    {
        JsonElement? element = Take(wall, SceneNames.WallBracing);
        string path = $"{wall.Path}/{SceneNames.WallBracing}";
        if (element is not { } value)
        {
            return (false, []);
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return (true, []);
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            Add(LoadProblemKind.Malformed, path, $"Expected \"{SceneNames.WallBracing}\" to be an array or null, and found {Describe(value)}.");
            return (false, []);
        }

        if (value.GetArrayLength() == 0)
        {
            Add(LoadProblemKind.InvalidValue, path, "A wall with no bracing assigned is written \"bracing\": null, not an empty array.");
            return (false, []);
        }

        int before = problems.Count;
        List<BracingAssignment> read = [];
        int index = 0;
        foreach (JsonElement item in value.EnumerateArray())
        {
            string itemPath = $"{path}/{index.ToString(CultureInfo.InvariantCulture)}";
            index++;
            JsonFields? fields = ReadFields(item, itemPath, "a bracing assignment");
            if (fields is null)
            {
                continue;
            }

            (bool fromRead, EntityId? from) = ReadOptionalId(fields, SceneNames.BracingFrom);
            (bool toRead, EntityId? to) = ReadOptionalId(fields, SceneNames.BracingTo);
            (bool methodRead, string? method) = ReadTextOrNull(fields, SceneNames.BracingMethod);
            RejectUnknownFields(fields);
            if (!fromRead || !toRead || !methodRead)
            {
                continue;
            }

            if (string.IsNullOrEmpty(method))
            {
                Add(LoadProblemKind.InvalidValue, $"{itemPath}/{SceneNames.BracingMethod}", "A bracing assignment names its method; an unassigned segment is not written.");
                continue;
            }

            if (from is not null && from == to)
            {
                Add(LoadProblemKind.InvalidValue, itemPath, "A segment starts after one opening and ends before another; \"from\" and \"to\" are the same.");
                continue;
            }

            if (read.Any(a => a.From == from && a.To == to))
            {
                Add(LoadProblemKind.InvalidValue, itemPath, "This segment already has a bracing method assigned earlier in the list; each segment is written once.");
                continue;
            }

            read.Add(new BracingAssignment(from, to, method));
        }

        return problems.Count > before ? (false, []) : (true, [.. read]);
    }

    /// <summary>An id, or null; not a reference, so it is not required to name an entity in the file.</summary>
    private (bool Read, EntityId? Id) ReadOptionalId(JsonFields fields, string name)
    {
        JsonElement? element = Take(fields, name);
        if (element is not { } value)
        {
            return (false, null);
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return (true, null);
        }

        return AsId(value, $"{fields.Path}/{name}", name) is { } id ? (true, new EntityId(id)) : (false, null);
    }

    /// <summary>A date written <c>yyyy-MM-dd</c>, or null.</summary>
    private (bool Read, DateOnly? Date) ReadDateOrNull(JsonFields fields, string name)
    {
        (bool read, string? text) = ReadTextOrNull(fields, name);
        if (!read || text is null)
        {
            return (read, null);
        }

        if (!DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date))
        {
            Add(LoadProblemKind.InvalidValue, $"{fields.Path}/{name}", $"\"{text}\" is not a date written yyyy-MM-dd.");
            return (false, null);
        }

        return (true, date);
    }

    private ImmutableList<SupplyLine> ReadSupplies(JsonFields document)
    {
        ImmutableList<SupplyLine>.Builder lines = ImmutableList.CreateBuilder<SupplyLine>();
        foreach ((JsonElement element, string path) in ReadArray(document, SceneNames.Supplies))
        {
            JsonFields? fields = ReadFields(element, path, "a supplies line");
            if (fields is null)
            {
                continue;
            }

            string? item = ReadText(fields, SceneNames.Item);
            string? note = ReadText(fields, SceneNames.Note);
            RejectUnknownFields(fields);

            if (item is not null && item.Length == 0)
            {
                Add(LoadProblemKind.InvalidValue, $"{path}/{SceneNames.Item}", "A supplies line names an item; this one is empty.");
            }
            else if (item is not null && note is not null)
            {
                lines.Add(new SupplyLine(item, note));
            }
        }

        return lines.ToImmutable();
    }

    private PlanAxes? ReadPlanAxes(JsonFields part)
    {
        JsonFields? fields = ReadObject(part, SceneNames.PlanAxes);
        if (fields is null)
        {
            return null;
        }

        PartDimension? x = ReadPartDimension(fields, SceneNames.X);
        PartDimension? y = ReadPartDimension(fields, SceneNames.Y);
        RejectUnknownFields(fields);

        if (x is not { } across || y is not { } up)
        {
            return null;
        }

        if (across == up)
        {
            Add(
                LoadProblemKind.InvalidValue,
                fields.Path,
                $"A part's two plan axes must name different dimensions; both name \"{SceneNames.Of(across)}\". "
                + "The third dimension is the one neither axis claims, and there would be none.");
            return null;
        }

        return new PlanAxes(across, up);
    }

    private PartDimension? ReadPartDimension(JsonFields fields, string name)
    {
        string? text = ReadText(fields, name);
        if (text is null)
        {
            return null;
        }

        if (!SceneNames.TryPartDimension(text, out PartDimension dimension))
        {
            Add(
                LoadProblemKind.UnknownValue,
                $"{fields.Path}/{name}",
                $"\"{text}\" is not one of a part's three dimensions. They are: "
                + $"{SceneNames.List(SceneNames.PartDimensions)}.");
            return null;
        }

        return dimension;
    }

    private Entity? ReadDimension(JsonFields fields, EntityId id, LayerId layer)
    {
        Measurand? measures = ReadMeasurand(fields, SceneNames.Measures);
        RelationshipId? drives = ReadDrives(fields);
        DimensionPlacement? placement = ReadPlacement(fields);

        return measures is not null && placement is { } where
            ? new Dimension(id, layer, measures, drives, where)
            : null;
    }

    private RelationshipId? ReadDrives(JsonFields fields)
    {
        JsonElement? element = Take(fields, SceneNames.Drives);
        if (element is not { } value)
        {
            return null;
        }

        string path = $"{fields.Path}/{SceneNames.Drives}";
        if (value.ValueKind == JsonValueKind.Null)
        {
            // A reference dimension: it measures, and no relationship owns its number (design §3.3).
            return null;
        }

        Guid? id = AsId(value, path, SceneNames.Drives);
        if (id is not { } driving)
        {
            return null;
        }

        RelationshipId relationshipId = new(driving);
        driveChecks.Add(new DriveCheck(path, relationshipId));
        return relationshipId;
    }

    private DimensionPlacement? ReadPlacement(JsonFields fields)
    {
        JsonFields? placement = ReadObject(fields, SceneNames.Placement);
        if (placement is null)
        {
            return null;
        }

        long? offset = ReadInteger(placement, SceneNames.Offset);
        DimensionSide? side = ReadSide(placement);
        RejectUnknownFields(placement);

        return offset is { } distance && side is { } which
            ? new DimensionPlacement(new Length(distance), which)
            : null;
    }

    private DimensionSide? ReadSide(JsonFields placement)
    {
        string? text = ReadText(placement, SceneNames.Side);
        if (text is null)
        {
            return null;
        }

        if (!SceneNames.TrySide(text, out DimensionSide side))
        {
            Add(
                LoadProblemKind.UnknownValue,
                $"{placement.Path}/{SceneNames.Side}",
                $"\"{text}\" is not a side. The sides are: north, south, east, west.");
            return null;
        }

        return side;
    }

    private void ReadRelationships(JsonFields document)
    {
        foreach ((JsonElement element, string path) in ReadArray(document, SceneNames.Relationships))
        {
            JsonFields? fields = ReadFields(element, path, "a relationship");
            if (fields is null)
            {
                continue;
            }

            Guid? id = ReadId(fields, SceneNames.Id);
            string? kind = ReadText(fields, SceneNames.Kind);
            if (id is not { } value || kind is null)
            {
                RejectUnknownFields(fields);
                continue;
            }

            RelationshipId relationshipId = new(value);
            Relationship? relationship = ReadRelationship(fields, relationshipId, kind);
            RejectUnknownFields(fields);

            if (relationship is null)
            {
                continue;
            }

            if (!relationships.TryAdd(relationshipId, relationship))
            {
                Add(LoadProblemKind.DuplicateId, path, $"Two relationships share the id {value}.");
            }
        }
    }

    private Relationship? ReadRelationship(JsonFields fields, RelationshipId id, string kind)
    {
        switch (kind)
        {
            case SceneNames.Anchored:
            {
                EntityId? entity = ReadEntityReference(fields, SceneNames.Entity, expected: null);
                return entity is { } target ? new Anchored(id, target) : null;
            }

            case SceneNames.Coincident:
            {
                PlaceRef? a = ReadPlaceRef(fields, SceneNames.A);
                PlaceRef? b = ReadPlaceRef(fields, SceneNames.B);
                return a is not null && b is not null ? new Coincident(id, a, b) : null;
            }

            case SceneNames.Horizontal:
            {
                PlaceRef? edge = ReadLineRef(fields, SceneNames.Edge);
                return edge is not null ? new Horizontal(id, edge) : null;
            }

            case SceneNames.Vertical:
            {
                PlaceRef? edge = ReadLineRef(fields, SceneNames.Edge);
                return edge is not null ? new Vertical(id, edge) : null;
            }

            case SceneNames.Flush:
            {
                PlaceRef? a = ReadPlaceRef(fields, SceneNames.A);
                PlaceRef? b = ReadPlaceRef(fields, SceneNames.B);
                return a is not null && b is not null ? new Flush(id, a, b) : null;
            }

            case SceneNames.AxisDistance:
            {
                PlaceRef? from = ReadPlaceRef(fields, SceneNames.From);
                PlaceRef? to = ReadPlaceRef(fields, SceneNames.To);
                Axis? axis = ReadAxis(fields);
                long? distance = ReadInteger(fields, SceneNames.Distance);
                return from is not null && to is not null && axis is { } along && distance is { } units
                    ? new AxisDistance(id, from, to, along, new Length(units))
                    : null;
            }

            case SceneNames.ParamValue:
            {
                ParamRef? param = ReadParamRef(fields, SceneNames.Param);
                long? value = ReadInteger(fields, SceneNames.Value);
                return param is not null && value is { } units ? new ParamValue(id, param, new Length(units)) : null;
            }

            case SceneNames.EqualParam:
            {
                ParamRef? a = ReadParamRef(fields, SceneNames.A);
                ParamRef? b = ReadParamRef(fields, SceneNames.B);
                return a is not null && b is not null ? new EqualParam(id, a, b) : null;
            }

            case SceneNames.Centered:
            {
                PlaceRef? middle = ReadPlaceRef(fields, SceneNames.Middle);
                PlaceRef? a = ReadPlaceRef(fields, SceneNames.A);
                PlaceRef? b = ReadPlaceRef(fields, SceneNames.B);
                Axis? axis = ReadAxis(fields);
                return middle is not null && a is not null && b is not null && axis is { } along
                    ? new Centered(id, middle, a, b, along)
                    : null;
            }

            case SceneNames.Parallel:
            {
                PlaceRef? a = ReadLineRef(fields, SceneNames.A);
                PlaceRef? b = ReadLineRef(fields, SceneNames.B);
                return a is not null && b is not null ? new Geometry.Parallel(id, a, b) : null;
            }

            case SceneNames.Perpendicular:
            {
                PlaceRef? a = ReadLineRef(fields, SceneNames.A);
                PlaceRef? b = ReadLineRef(fields, SceneNames.B);
                return a is not null && b is not null ? new Perpendicular(id, a, b) : null;
            }

            case SceneNames.AngleBetween:
            {
                PlaceRef? a = ReadLineRef(fields, SceneNames.A);
                PlaceRef? b = ReadLineRef(fields, SceneNames.B);
                long? angle = ReadInteger(fields, SceneNames.Angle);
                return a is not null && b is not null && angle is { } arcseconds
                    ? new AngleBetween(id, a, b, new Angle(arcseconds))
                    : null;
            }

            case SceneNames.Distance:
            {
                PlaceRef? a = ReadPlaceRef(fields, SceneNames.A);
                PlaceRef? b = ReadPlaceRef(fields, SceneNames.B);
                long? value = ReadInteger(fields, SceneNames.Value);
                return a is not null && b is not null && value is { } units
                    ? new Distance(id, a, b, new Length(units))
                    : null;
            }

            case SceneNames.PointOnEdge:
            {
                PlaceRef? point = ReadPlaceRef(fields, SceneNames.Point);
                PlaceRef? edge = ReadLineRef(fields, SceneNames.Edge);
                return point is not null && edge is not null ? new PointOnEdge(id, point, edge) : null;
            }

            case SceneNames.Symmetric:
            {
                PlaceRef? a = ReadPlaceRef(fields, SceneNames.A);
                PlaceRef? b = ReadPlaceRef(fields, SceneNames.B);
                PlaceRef? mirror = ReadLineRef(fields, SceneNames.Mirror);
                return a is not null && b is not null && mirror is not null ? new Symmetric(id, a, b, mirror) : null;
            }

            case SceneNames.Tangent:
            {
                PlaceRef? a = ReadLineRef(fields, SceneNames.A);
                PlaceRef? b = ReadLineRef(fields, SceneNames.B);
                return a is not null && b is not null ? new Tangent(id, a, b) : null;
            }

            case SceneNames.Radius:
            {
                EntityId? arc = ReadEntityReference(fields, SceneNames.Arc, expected: null);
                long? value = ReadInteger(fields, SceneNames.Value);
                return arc is { } target && value is { } units ? new Radius(id, target, new Length(units)) : null;
            }

            case SceneNames.Joint:
                return ReadJoint(fields, id);

            default:
                Add(
                    LoadProblemKind.UnknownValue,
                    $"{fields.Path}/{SceneNames.Kind}",
                    $"\"{kind}\" is not a relationship kind this build knows. The kinds are: "
                    + $"{SceneNames.List(SceneNames.RelationshipKinds)}.");
                return null;
        }
    }

    /// <summary>
    /// A joint (joinery note &#xA7;4.4): a type, a feature reference to each part, a depth or null, a
    /// fastening and glue. The joint's own rules are <see cref="JointRules"/>, the same ones the
    /// editor is held to, so a file is refused for exactly what a request would be.
    /// </summary>
    private Relationship? ReadJoint(JsonFields fields, RelationshipId id)
    {
        int before = problems.Count;
        string? typeText = ReadText(fields, SceneNames.Type);
        PlaceRef? receiving = ReadJointFace(fields, SceneNames.Receiving);
        PlaceRef? inserted = ReadJointFace(fields, SceneNames.Inserted);
        (bool depthRead, long? depth) = ReadIntegerOrNull(fields, SceneNames.Depth);
        Fastening? fastening = ReadFastening(fields);
        bool? glue = ReadBoolean(fields, SceneNames.Glue);

        JointType type = default;
        if (typeText is not null && !SceneNames.TryJointType(typeText, out type))
        {
            Add(
                LoadProblemKind.UnknownValue,
                $"{fields.Path}/{SceneNames.Type}",
                $"\"{typeText}\" is not a joint type this build knows. The types are: {SceneNames.List(SceneNames.JointTypes)}.");
        }

        if (problems.Count > before || typeText is null || receiving is null || inserted is null
            || !depthRead || fastening is null || glue is not { } glued)
        {
            return null;
        }

        // A strut's end is always the inserted face (angled-parts §5, §7): a butt, no depth, pocket
        // holes drilled from one of its four long faces, which the file spells as a box's faces are.
        if (inserted is StrutEndFaceRef strutEnd)
        {
            if (type != JointType.Butt || depth is not null)
            {
                Add(LoadProblemKind.InvalidValue, fields.Path, $"A joint on a strut's end is a butt with no depth; this one is a {typeText}.");
                return null;
            }

            StrutFace? from = fastening.PocketFace switch
            {
                null => null,
                BoxFace.South => StrutFace.South,
                BoxFace.North => StrutFace.North,
                BoxFace.Bottom => StrutFace.Bottom,
                BoxFace.Top => StrutFace.Top,
                _ => Refuse<StrutFace>($"{fields.Path}/{SceneNames.Fastening}/{SceneNames.PocketFace}", "A strut's pocket holes are drilled from its south, north, bottom or top face."),
            };
            if (problems.Count > before)
            {
                return null;
            }

            StrutJoint onStrut = new(id, receiving, strutEnd, fastening with { PocketFace = null }, glued, from);
            foreach (string problem in StrutJoint.Errors(onStrut))
            {
                Add(LoadProblemKind.InvalidValue, fields.Path, problem);
            }

            return problems.Count > before ? null : onStrut;
        }

        if (receiving is not FeatureRef receivingFace || inserted is not FeatureRef insertedFace)
        {
            Add(LoadProblemKind.InvalidValue, fields.Path, "A strut's end is a joint's inserted face, never its receiving one, unless both are struts' ends.");
            return null;
        }

        Joint joint = new(id, receivingFace, insertedFace, type, depth is { } units ? new Length(units) : null, fastening, glued);
        foreach (string problem in JointRules.Errors(joint))
        {
            Add(LoadProblemKind.InvalidValue, fields.Path, problem);
        }

        return problems.Count > before ? null : joint;
    }

    private T? Refuse<T>(string path, string message)
        where T : struct
    {
        Add(LoadProblemKind.InvalidValue, path, message);
        return null;
    }

    /// <summary>One face of one part: a <c>feature</c> of a box, or a <c>strutEndFace</c> (format version 11).</summary>
    private PlaceRef? ReadJointFace(JsonFields parent, string name)
    {
        JsonFields? fields = ReadObject(parent, name);
        if (fields is null)
        {
            return null;
        }

        string? kind = ReadText(fields, SceneNames.Kind);
        PlaceRef? reference = null;
        if (kind is not null && kind != SceneNames.Feature && kind != SceneNames.StrutEndFaceKind)
        {
            Add(
                LoadProblemKind.UnknownValue,
                $"{fields.Path}/{SceneNames.Kind}",
                $"A joint's \"{name}\" is a face of a box, a \"{SceneNames.Feature}\" reference, or a strut's end, a \"{SceneNames.StrutEndFaceKind}\"; \"{kind}\" is not.");
        }
        else if (kind == SceneNames.StrutEndFaceKind)
        {
            reference = ReadStrutPlace(fields, kind);
        }
        else if (kind is not null)
        {
            reference = ReadFeatureRef(fields) as FeatureRef;
        }

        RejectUnknownFields(fields);
        return reference;
    }

    private Fastening? ReadFastening(JsonFields joint)
    {
        JsonFields? fields = ReadObject(joint, SceneNames.Fastening);
        if (fields is null)
        {
            return null;
        }

        int before = problems.Count;
        string? kindText = ReadText(fields, SceneNames.Kind);
        (bool countRead, long? count) = ReadIntegerOrNull(fields, SceneNames.Count);
        (bool faceRead, string? faceText) = ReadTextOrNull(fields, SceneNames.PocketFace);
        RejectUnknownFields(fields);

        FasteningKind kind = default;
        if (kindText is not null && !SceneNames.TryFasteningKind(kindText, out kind))
        {
            Add(
                LoadProblemKind.UnknownValue,
                $"{fields.Path}/{SceneNames.Kind}",
                $"\"{kindText}\" is not a fastening this build knows. They are: {SceneNames.List(SceneNames.FasteningKinds)}.");
        }

        BoxFace? pocket = null;
        if (faceText is not null)
        {
            if (SceneNames.TryFace(faceText, out BoxFace face))
            {
                pocket = face;
            }
            else
            {
                Add(
                    LoadProblemKind.UnknownValue,
                    $"{fields.Path}/{SceneNames.PocketFace}",
                    $"\"{faceText}\" is not a face. The faces are: {SceneNames.List(SceneNames.BoxFaces)}.");
            }
        }

        if (problems.Count > before || kindText is null || !countRead || !faceRead)
        {
            return null;
        }

        if (count is { } typed && (typed < 1 || typed > int.MaxValue))
        {
            Add(
                LoadProblemKind.InvalidValue,
                $"{fields.Path}/{SceneNames.Count}",
                $"\"{SceneNames.Fastening}.{SceneNames.Count}\" is a whole number of at least 1, or null for the recipe; this one says {typed.ToString(CultureInfo.InvariantCulture)}.");
            return null;
        }

        return new Fastening(kind, count is { } value ? (int)value : null, pocket);
    }

    private bool? ReadBoolean(JsonFields fields, string name)
    {
        JsonElement? element = Take(fields, name);
        if (element is not { } value)
        {
            return null;
        }

        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return value.GetBoolean();
        }

        Add(
            LoadProblemKind.Malformed,
            $"{fields.Path}/{name}",
            $"Expected \"{name}\" to be true or false, and found {Describe(value)}.");
        return null;
    }

    /// <summary>A whole number or <c>null</c>: whether it was read without a problem, and the number.</summary>
    private (bool Read, long? Number) ReadIntegerOrNull(JsonFields fields, string name)
    {
        if (fields.IsNull(name))
        {
            fields.Take(name);
            return (true, null);
        }

        int before = problems.Count;
        long? number = ReadInteger(fields, name);
        return (problems.Count == before && number is not null, number);
    }

    private void RefuseUnsupportedRelationships(Sketch sketch, IGeometryUpdater updater)
    {
        foreach (Relationship relationship in sketch.RelationshipsInOrder)
        {
            if (!updater.SupportedRelationships.Contains(relationship.GetType()))
            {
                Add(
                    LoadProblemKind.UnsupportedRelationship,
                    string.Empty,
                    $"The file holds a \"{NameOf(relationship)}\" relationship ({relationship.Id}), which this "
                    + "build of napkin cannot hold. It is reserved for the constraint solver, which is not in "
                    + "this build.");
            }
        }
    }

    // -----------------------------------------------------------------------------------------
    // References
    // -----------------------------------------------------------------------------------------

    /// <summary>
    /// A place — a node, a segment, a box's centre or a feature of a box — in a slot that takes
    /// any of them (<c>docs/design/assembly-model.md</c> &#xA7;2.2). Whether the places a
    /// relationship pairs can be compared at all is judged afterwards, by what each fixes, in
    /// <see cref="Sketch.Validate"/> (&#xA7;2.3, <see cref="PlaceRules"/>): the file's shape is this
    /// reader's business and the pairing is the kernel's.
    /// </summary>
    private PlaceRef? ReadPlaceRef(JsonFields parent, string name)
    {
        JsonFields? fields = ReadObject(parent, name);
        if (fields is null)
        {
            return null;
        }

        string? kind = ReadText(fields, SceneNames.Kind);
        PlaceRef? reference = kind switch
        {
            null => null,
            SceneNames.Node => ReadEntityReference(fields, SceneNames.Node, typeof(Node)) is { } node
                ? new NodeRef(node)
                : null,
            SceneNames.Segment => ReadSegmentRef(fields),
            SceneNames.Center => ReadEntityReference(fields, SceneNames.Box, typeof(Box)) is { } box
                ? new CenterRef(box)
                : null,
            SceneNames.Feature => ReadFeatureRef(fields),
            SceneNames.StrutEndKind or SceneNames.StrutFaceKind or SceneNames.StrutEndFaceKind => ReadStrutPlace(fields, kind),
            _ => UnknownPlaceKind(fields, kind, "a place", SceneNames.PlaceKinds),
        };

        RejectUnknownFields(fields);
        return reference;
    }

    /// <summary>
    /// A line — a segment, or a feature of a box — in the slots of the kinds that are about lines:
    /// <c>horizontal</c>, <c>vertical</c> and the solver's angular kinds. A node or a centre has no
    /// direction for them to be about.
    /// </summary>
    private PlaceRef? ReadLineRef(JsonFields parent, string name)
    {
        JsonFields? fields = ReadObject(parent, name);
        if (fields is null)
        {
            return null;
        }

        string? kind = ReadText(fields, SceneNames.Kind);
        PlaceRef? reference = kind switch
        {
            null => null,
            SceneNames.Segment => ReadSegmentRef(fields),
            SceneNames.Feature => ReadFeatureRef(fields),
            _ => UnknownPlaceKind(fields, kind, "a line", SceneNames.LineKinds),
        };

        RejectUnknownFields(fields);
        return reference;
    }

    /// <summary>
    /// A place on a strut (format version 11, angled-parts &#xA7;7): <c>strutEnd { strut, end }</c>,
    /// <c>strutFace { strut, face }</c> or <c>strutEndFace { strut, end }</c>. Which relationships
    /// may name one is the kernel's (<see cref="PlaceRules"/>).
    /// </summary>
    private PlaceRef? ReadStrutPlace(JsonFields fields, string kind)
    {
        EntityId? strut = ReadEntityReference(fields, SceneNames.StrutType, typeof(Strut));
        if (kind == SceneNames.StrutFaceKind)
        {
            StrutFace? face = ReadEnum(fields, SceneNames.Face, SceneNames.StrutFaces, "strut face");
            return strut is { } owner && face is { } which ? new StrutFaceRef(owner, which) : null;
        }

        StrutEnd? end = ReadEnum(fields, SceneNames.End, SceneNames.StrutEnds, "strut end");
        return strut is not { } id || end is not { } at ? null
            : kind == SceneNames.StrutEndKind ? new StrutEndRef(id, at)
            : new StrutEndFaceRef(id, at);
    }

    private PlaceRef? ReadSegmentRef(JsonFields fields)
        => ReadEntityReference(fields, SceneNames.Segment, typeof(Segment)) is { } segment ? new SegmentRef(segment) : null;

    /// <summary>
    /// A feature of a box: <c>{ "kind": "feature", "box": …, "faces": ["south", "west"] }</c> — one
    /// face, the edge where two meet, or the vertex where three meet (&#xA7;1.5).
    /// </summary>
    /// <remarks>
    /// The faces are held to invariant 12 here, where the file can be told exactly what is wrong
    /// with them: one to three faces the format spells, none repeated, no two opposite, and in
    /// <see cref="BoxFace"/> order. <strong>The order is judged, not fixed</strong>, as a box's cuts
    /// are: a feature is the set of its faces and has one spelling, so a file that spells it
    /// another way is refused rather than quietly re-ordered.
    /// </remarks>
    private PlaceRef? ReadFeatureRef(JsonFields fields)
    {
        EntityId? box = ReadEntityReference(fields, SceneNames.Box, typeof(Box));
        BoxFeature? feature = ReadFaces(fields);
        return box is { } target && feature is { } which ? new FeatureRef(target, which) : null;
    }

    private BoxFeature? ReadFaces(JsonFields fields)
    {
        string path = $"{fields.Path}/{SceneNames.Faces}";
        int before = problems.Count;
        List<BoxFace> faces = [];

        foreach ((JsonElement item, string itemPath) in ReadArray(fields, SceneNames.Faces))
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                Add(LoadProblemKind.Malformed, itemPath, $"Expected a face, as text, and found {Describe(item)}.");
                continue;
            }

            string text = item.GetString() ?? string.Empty;
            if (!SceneNames.TryFace(text, out BoxFace face))
            {
                Add(
                    LoadProblemKind.UnknownValue,
                    itemPath,
                    $"\"{text}\" is not a face of a box. The faces are: {SceneNames.List(SceneNames.BoxFaces)}.");
                continue;
            }

            faces.Add(face);
        }

        // A missing field, a field that is not an array, or a face that is not one of the six has
        // already been reported, and there is no set of faces to judge.
        if (problems.Count > before)
        {
            return null;
        }

        if (faces.Count is < 1 or > 3)
        {
            Add(
                LoadProblemKind.InvalidValue,
                path,
                $"A feature is one face, the edge where two faces meet, or the vertex where three meet; this one names "
                + $"{faces.Count.ToString(CultureInfo.InvariantCulture)}.");
            return null;
        }

        for (int i = 0; i < faces.Count; i++)
        {
            for (int j = i + 1; j < faces.Count; j++)
            {
                if (faces[i] == faces[j])
                {
                    Add(
                        LoadProblemKind.InvalidValue,
                        path,
                        $"A feature names each of its faces once; \"{SceneNames.Of(faces[i])}\" is named twice.");
                    return null;
                }

                if (Opposite(faces[i], faces[j]))
                {
                    Add(
                        LoadProblemKind.InvalidValue,
                        path,
                        $"\"{SceneNames.Of(faces[i])}\" and \"{SceneNames.Of(faces[j])}\" are opposite faces of a box and "
                        + "never meet, so no feature has both.");
                    return null;
                }
            }
        }

        for (int i = 1; i < faces.Count; i++)
        {
            if (faces[i - 1] > faces[i])
            {
                Add(
                    LoadProblemKind.InvalidValue,
                    path,
                    $"A feature's faces are written in the order {SceneNames.List(SceneNames.BoxFaces)}, so that a "
                    + $"file has one spelling of one feature; this one has \"{SceneNames.Of(faces[i])}\" after "
                    + $"\"{SceneNames.Of(faces[i - 1])}\". A file out of order is refused rather than quietly sorted.");
                return null;
            }
        }

        return faces.Count switch
        {
            1 => BoxFeature.Face(faces[0]),
            2 => BoxFeature.Edge(faces[0], faces[1]),
            _ => BoxFeature.Vertex(faces[0], faces[1], faces[2]),
        };
    }

    // Two faces on the same local axis: south and north, east and west, bottom and top. BoxFace
    // declares them in that pairing, south-east-north-west then bottom-top, so a side's opposite is
    // two further round and a cap's is the other cap.
    private static bool Opposite(BoxFace a, BoxFace b)
        => a != b && (a, b) switch
        {
            (<= BoxFace.West, <= BoxFace.West) => Math.Abs((int)a - (int)b) == 2,
            (>= BoxFace.Bottom, >= BoxFace.Bottom) => true,
            _ => false,
        };

    /// <summary>
    /// A reference kind this build does not read — and for the two format version 4 removed, what
    /// replaced them.
    /// </summary>
    private PlaceRef? UnknownPlaceKind(JsonFields fields, string kind, string what, string[] kinds)
    {
        if (kind is SceneNames.RemovedCorner or SceneNames.RemovedBoxEdge)
        {
            Add(
                LoadProblemKind.UnknownValue,
                $"{fields.Path}/{SceneNames.Kind}",
                $"\"{kind}\" is a reference kind of format version 3, which version 4 replaced: a box's corner or edge "
                + $"is now a \"{SceneNames.Feature}\" naming the faces that meet there — a corner of the blank as "
                + "[\"south\", \"west\"], and a plan edge as the side face [\"north\"].");
            return null;
        }

        return UnknownRefKind<PlaceRef>(fields, kind, what, kinds);
    }

    private ParamRef? ReadParamRef(JsonFields parent, string name)
    {
        JsonFields? fields = ReadObject(parent, name);
        if (fields is null)
        {
            return null;
        }

        ParamRef? reference = ReadParamRefBody(fields);
        RejectUnknownFields(fields);
        return reference;
    }

    private ParamRef? ReadParamRefBody(JsonFields fields)
    {
        string? kind = ReadText(fields, SceneNames.Kind);
        return kind switch
        {
            null => null,
            SceneNames.BoxWidth => ReadEntityReference(fields, SceneNames.Box, typeof(Box)) is { } width
                ? new BoxWidthRef(width)
                : null,
            SceneNames.BoxHeight => ReadEntityReference(fields, SceneNames.Box, typeof(Box)) is { } height
                ? new BoxHeightRef(height)
                : null,
            SceneNames.BoxDepth => ReadEntityReference(fields, SceneNames.Box, typeof(Box)) is { } depth
                ? new BoxDepthRef(depth)
                : null,
            SceneNames.SegmentLength => ReadEntityReference(fields, SceneNames.Segment, typeof(Segment)) is { } segment
                ? new SegmentLengthRef(segment)
                : null,
            SceneNames.StrutHeight => ReadEntityReference(fields, SceneNames.StrutType, typeof(Strut)) is { } strutHeight
                ? new StrutHeightRef(strutHeight)
                : null,
            SceneNames.StrutDepth => ReadEntityReference(fields, SceneNames.StrutType, typeof(Strut)) is { } strutDepth
                ? new StrutDepthRef(strutDepth)
                : null,
            _ => UnknownRefKind<ParamRef>(
                fields, kind, "a size", SceneNames.BoxWidth, SceneNames.BoxHeight, SceneNames.BoxDepth, SceneNames.SegmentLength,
                SceneNames.StrutHeight, SceneNames.StrutDepth),
        };
    }

    private Measurand? ReadMeasurand(JsonFields parent, string name)
    {
        JsonFields? fields = ReadObject(parent, name);
        if (fields is null)
        {
            return null;
        }

        Measurand? measurand;
        if (fields.Peek(SceneNames.Kind) == SceneNames.AxisMeasurand)
        {
            ReadText(fields, SceneNames.Kind);
            PlaceRef? from = ReadPlaceRef(fields, SceneNames.From);
            PlaceRef? to = ReadPlaceRef(fields, SceneNames.To);
            Axis? axis = ReadAxis(fields);
            measurand = from is not null && to is not null && axis is { } along
                ? new AxisMeasurand(from, to, along)
                : null;
        }
        else
        {
            // A size measured directly: the measurand is the size reference itself, as the design's
            // §6 example writes it.
            ParamRef? param = ReadParamRefBody(fields);
            measurand = param is not null ? new ParamMeasurand(param) : null;
        }

        RejectUnknownFields(fields);
        return measurand;
    }

    private T? UnknownRefKind<T>(JsonFields fields, string kind, string what, params string[] kinds)
        where T : class
    {
        Add(
            LoadProblemKind.UnknownValue,
            $"{fields.Path}/{SceneNames.Kind}",
            $"\"{kind}\" is not a way of referring to {what}. The ways are: {SceneNames.List(kinds)}.");
        return null;
    }

    private EntityId? ReadEntityReference(JsonFields fields, string name, Type? expected)
    {
        Guid? id = ReadId(fields, name);
        if (id is not { } value)
        {
            return null;
        }

        EntityId entityId = new(value);
        kindChecks.Add(new KindCheck($"{fields.Path}/{name}", entityId, expected));
        return entityId;
    }

    private void ResolveReferences()
    {
        foreach (KindCheck check in kindChecks)
        {
            if (!entities.TryGetValue(check.Id, out Entity? entity))
            {
                Add(
                    LoadProblemKind.DanglingReference,
                    check.Path,
                    $"Entity {check.Id.Value} is not in this file.");
                continue;
            }

            if (check.Expected is not null && !check.Expected.IsInstanceOfType(entity))
            {
                Add(
                    LoadProblemKind.WrongReferenceKind,
                    check.Path,
                    $"Entity {check.Id.Value} is a {entity.GetType().Name.ToLowerInvariant()}, and this reference "
                    + $"needs a {check.Expected.Name.ToLowerInvariant()}.");
            }
        }

        foreach (DriveCheck check in driveChecks)
        {
            if (!relationships.ContainsKey(check.Id))
            {
                Add(
                    LoadProblemKind.DanglingReference,
                    check.Path,
                    $"Relationship {check.Id.Value} is not in this file, so nothing owns this dimension's number.");
            }
        }
    }

    // -----------------------------------------------------------------------------------------
    // JSON primitives
    // -----------------------------------------------------------------------------------------

    private JsonFields? ReadFields(JsonElement element, string path, string what)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            Add(LoadProblemKind.Malformed, path, $"Expected {what} to be an object, and found {Describe(element)}.");
            return null;
        }

        JsonFields fields = new(path);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!fields.TryAdd(property))
            {
                Add(
                    LoadProblemKind.DuplicateField,
                    $"{path}/{property.Name}",
                    $"The field \"{property.Name}\" appears more than once.");
            }
        }

        return fields;
    }

    private void RejectUnknownFields(JsonFields fields)
    {
        foreach (string name in fields.Unused)
        {
            Add(
                LoadProblemKind.UnknownField,
                $"{fields.Path}/{name}",
                $"\"{name}\" is not a field this format defines. napkin reads its own format strictly: "
                + "with the format version pinned there is no legitimate reason for an unknown field.");
        }
    }

    private JsonElement? Take(JsonFields fields, string name)
    {
        if (fields.Take(name) is { } element)
        {
            return element;
        }

        Add(
            LoadProblemKind.MissingField,
            $"{fields.Path}/{name}",
            $"The field \"{name}\" is required and is not there.");
        return null;
    }

    private IEnumerable<(JsonElement Element, string Path)> ReadArray(JsonFields fields, string name)
    {
        JsonElement? element = Take(fields, name);
        if (element is not { } value)
        {
            yield break;
        }

        string path = $"{fields.Path}/{name}";
        if (value.ValueKind != JsonValueKind.Array)
        {
            Add(LoadProblemKind.Malformed, path, $"Expected \"{name}\" to be an array, and found {Describe(value)}.");
            yield break;
        }

        int index = 0;
        foreach (JsonElement item in value.EnumerateArray())
        {
            yield return (item, $"{path}/{index.ToString(CultureInfo.InvariantCulture)}");
            index++;
        }
    }

    private JsonFields? ReadObject(JsonFields fields, string name)
    {
        JsonElement? element = Take(fields, name);
        return element is { } value ? ReadFields(value, $"{fields.Path}/{name}", $"\"{name}\"") : null;
    }

    private Point2? ReadPoint(JsonFields parent, string name)
    {
        JsonFields? fields = ReadObject(parent, name);
        if (fields is null)
        {
            return null;
        }

        long? x = ReadInteger(fields, SceneNames.X);
        long? y = ReadInteger(fields, SceneNames.Y);
        RejectUnknownFields(fields);

        return x is { } across && y is { } up ? new Point2(new Length(across), new Length(up)) : null;
    }

    /// <summary>
    /// A point in space: a box's anchor (format version 4). A node stays a plan point, at the plan
    /// datum, so it keeps <see cref="ReadPoint"/> (<c>docs/design/assembly-model.md</c> &#xA7;1.4).
    /// </summary>
    private Point3? ReadPoint3(JsonFields parent, string name)
    {
        JsonFields? fields = ReadObject(parent, name);
        if (fields is null)
        {
            return null;
        }

        long? x = ReadInteger(fields, SceneNames.X);
        long? y = ReadInteger(fields, SceneNames.Y);
        long? z = ReadInteger(fields, SceneNames.Z);
        RejectUnknownFields(fields);

        return x is { } across && y is { } up && z is { } high
            ? new Point3(new Length(across), new Length(up), new Length(high))
            : null;
    }

    private Axis? ReadAxis(JsonFields fields)
    {
        string? text = ReadText(fields, SceneNames.Axis);
        if (text is null)
        {
            return null;
        }

        if (!SceneNames.TryAxis(text, out Axis axis))
        {
            Add(
                LoadProblemKind.UnknownValue,
                $"{fields.Path}/{SceneNames.Axis}",
                $"\"{text}\" is not an axis. The axes are: x, y, z.");
            return null;
        }

        return axis;
    }

    private long? ReadInteger(JsonFields fields, string name)
    {
        JsonElement? element = Take(fields, name);
        if (element is not { } value)
        {
            return null;
        }

        string path = $"{fields.Path}/{name}";
        if (value.ValueKind != JsonValueKind.Number)
        {
            Add(
                LoadProblemKind.Malformed,
                path,
                $"Expected \"{name}\" to be a whole number, and found {Describe(value)}.");
            return null;
        }

        string raw = value.GetRawText();
        if (raw.Contains('.', StringComparison.Ordinal)
            || raw.Contains('e', StringComparison.OrdinalIgnoreCase))
        {
            Add(
                LoadProblemKind.NotAnInteger,
                path,
                $"\"{name}\" is {raw}. Lengths and angles are whole numbers of the file's stored units "
                + $"({FormatStamp.InchGrid} and {FormatStamp.Arcsecond}); a decimal is never a length.");
            return null;
        }

        if (!value.TryGetInt64(out long number))
        {
            Add(
                LoadProblemKind.OutOfRange,
                path,
                $"\"{name}\" is {raw}, which does not fit in a 64-bit integer.");
            return null;
        }

        return number;
    }

    private string? ReadText(JsonFields fields, string name)
    {
        JsonElement? element = Take(fields, name);
        if (element is not { } value)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            Add(
                LoadProblemKind.Malformed,
                $"{fields.Path}/{name}",
                $"Expected \"{name}\" to be text, and found {Describe(value)}.");
            return null;
        }

        return value.GetString();
    }

    /// <summary>
    /// Reads a field the format defines as text <em>or</em> <see langword="null"/> — a part's
    /// stock name and its species, neither of which every part has.
    /// </summary>
    /// <returns>Whether the field was read without a problem, and the text it held.</returns>
    private (bool Read, string? Text) ReadTextOrNull(JsonFields fields, string name)
    {
        JsonElement? element = Take(fields, name);
        if (element is not { } value)
        {
            return (false, null);
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return (true, null);
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            Add(
                LoadProblemKind.Malformed,
                $"{fields.Path}/{name}",
                $"Expected \"{name}\" to be text or null, and found {Describe(value)}.");
            return (false, null);
        }

        return (true, value.GetString());
    }

    private Guid? ReadId(JsonFields fields, string name)
    {
        JsonElement? element = Take(fields, name);
        return element is { } value ? AsId(value, $"{fields.Path}/{name}", name) : null;
    }

    private Guid? AsId(JsonElement element, string path, string name)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            Add(
                LoadProblemKind.Malformed,
                path,
                $"Expected \"{name}\" to be an id in text, and found {Describe(element)}.");
            return null;
        }

        string text = element.GetString() ?? string.Empty;
        if (!Guid.TryParseExact(text, "D", out Guid id))
        {
            Add(
                LoadProblemKind.NotAnId,
                path,
                $"\"{text}\" is not an id. Ids are GUIDs written as 8-4-4-4-12 hexadecimal digits, "
                + "for example 0192f1a0-0000-4000-8000-000000000001.");
            return null;
        }

        return id;
    }

    private readonly record struct KindCheck(string Path, EntityId Id, Type? Expected);

    private readonly record struct DriveCheck(string Path, RelationshipId Id);

    /// <summary>
    /// One JSON object's fields, and which of them have been read. What is left over when the
    /// reader has taken everything it knows about is, by definition, an unknown field.
    /// </summary>
    private sealed class JsonFields(string path)
    {
        private readonly Dictionary<string, JsonElement> values = new(StringComparer.Ordinal);
        private readonly List<string> unused = [];

        internal string Path { get; } = path;

        internal IReadOnlyList<string> Unused => unused;

        internal bool TryAdd(JsonProperty property)
        {
            if (!values.TryAdd(property.Name, property.Value))
            {
                return false;
            }

            unused.Add(property.Name);
            return true;
        }

        internal JsonElement? Take(string name)
        {
            if (!values.TryGetValue(name, out JsonElement element))
            {
                return null;
            }

            unused.Remove(name);
            return element;
        }

        internal bool IsNull(string name)
            => values.TryGetValue(name, out JsonElement element) && element.ValueKind == JsonValueKind.Null;

        /// <summary>The text of a field without taking it, for a shape that dispatches on one.</summary>
        internal string? Peek(string name)
            => values.TryGetValue(name, out JsonElement element) && element.ValueKind == JsonValueKind.String
                ? element.GetString()
                : null;
    }
}
