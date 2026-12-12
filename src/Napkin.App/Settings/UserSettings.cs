using Napkin.App.Viewing;

namespace Napkin.App.Settings;

/// <summary>
/// The views of a design: the six standard views (docs/design/standard-views.md §1, Top being the
/// plan) and the 3D view, in the order of the View menu and the number keys 1–7.
/// </summary>
public enum DesignView
{
    Top = 1,
    Bottom,
    Front,
    Back,
    Left,
    Right,
    Model,

    /// <summary>The Parts view (docs/design/parts-view.md): every distinct piece once, with its count.</summary>
    Parts,
}

/// <summary>How the Parts view draws each piece (docs/design/parts-view.md §3).</summary>
public enum PartsStyle
{
    /// <summary>Flat, dimensioned: the default.</summary>
    Flat,

    /// <summary>In 3D, isometric and orthographic.</summary>
    Isometric,
}

/// <summary>Which view a design opens in.</summary>
public enum OpenDesignsIn
{
    /// <summary>Whichever view the person was last in.</summary>
    LastUsed,
    Plan,
    Model,
}

/// <summary>Where the assistant's model runs (docs/design/llm-assistant.md &#xA7;7, docs/design/mlx-runtime.md &#xA7;4.2).</summary>
public enum AssistantProvider
{
    /// <summary>No model: the assistant says how to add one.</summary>
    None,

    /// <summary>A program on this machine — Ollama, or llama.cpp's llama-server — over loopback.</summary>
    LocalServer,

    /// <summary>Run inside napkin's own process by MLX, on an Apple silicon Mac (docs/design/mlx-runtime.md &#xA7;4).</summary>
    Mlx,
}

/// <summary>
/// The assistant's settings (docs/design/llm-assistant.md &#xA7;7, docs/design/mlx-runtime.md &#xA7;4.2).
/// The address is kept as typed and read through <c>LocalEndpoint</c> — loopback only — every time a
/// model is built from it, so a hand-edited file naming another machine gives no model, never a
/// connection.
/// </summary>
/// <param name="Provider">Where the model runs.</param>
/// <param name="Endpoint">The program's address, like <c>http://127.0.0.1:11434</c>; kept when the provider is None or Mlx, so choosing it again restores it.</param>
/// <param name="Model">The model's name as the program lists it.</param>
/// <param name="Temperature">The sampling temperature; napkin's default 0.2 (&#xA7;5.2). Under Mlx a proposal is decoded greedily under its schema regardless (mlx-runtime.md &#xA7;2).</param>
/// <param name="ModelFolder">The MLX model's folder, chosen or downloaded (mlx-runtime.md &#xA7;4.1, &#xA7;6.4); kept when the provider is None or LocalServer, so choosing Mlx again restores it.</param>
public sealed record AssistantSettings(AssistantProvider Provider, string? Endpoint, string? Model, double Temperature, string? ModelFolder)
{
    /// <summary>No model, the Ollama address filled in, napkin's default temperature.</summary>
    public static readonly AssistantSettings None = new(
        AssistantProvider.None,
        Napkin.Assistant.LocalServer.LocalEndpoint.OllamaDefault,
        null,
        Napkin.Assistant.LocalServer.LocalServerModel.DefaultTemperature,
        null);
}

/// <summary>Which theme the window wears: one of the two, or whichever the operating system is in.</summary>
public enum ThemeChoice
{
    FollowSystem,
    Light,
    Dark,
}

/// <summary>
/// The person's preferences, kept between runs. They belong to the person, not to a design, so they
/// are never written into a project file. Every setting has a default, and a file that says nothing
/// about one gets it.
/// </summary>
/// <summary>A price the person entered for what the shopping list buys (#141): never built in.</summary>
/// <param name="Material">The shopping row's material.</param>
/// <param name="StockLengthUnits">For boards, the length they are bought in, in 1/1024″; null for a sheet or a board foot.</param>
/// <param name="Amount">The price of one board, one sheet or one board foot.</param>
public sealed record SavedPrice(string Material, long? StockLengthUnits, decimal Amount);

public sealed record UserSettings
{
    /// <summary>The file format's version. A file with any other version is not read (beta policy: no converters).</summary>
    /// <remarks>
    /// 2: <see cref="DesignView"/> gained the six standard views, <c>Plan</c> becoming <c>Top</c>.
    /// 3: <see cref="Assistant"/>, where the assistant's model runs (docs/design/llm-assistant.md &#xA7;7).
    /// 4: <see cref="AssistantProvider"/> gained <see cref="AssistantProvider.Mlx"/> and <see cref="AssistantSettings"/>
    /// gained <see cref="AssistantSettings.ModelFolder"/> (docs/design/mlx-runtime.md &#xA7;4.2, &#xA7;12 decision 7).
    /// 5: <see cref="EnteredBy"/>, the name last typed on an entered header row (docs/design/manual-code-values.md &#xA7;8).
    /// </remarks>
    public const int CurrentVersion = 5;

    public int Version { get; init; } = CurrentVersion;

    /// <summary>How the 3D view projects the model.</summary>
    public CameraProjection Projection { get; init; } = ModelView.DefaultProjection;

    /// <summary>Whether the rulers on the plan and the scale bar on orthographic 3D show.</summary>
    public bool ShowRulers { get; init; }

    /// <summary>The theme: follow the system unless the person picked one.</summary>
    public ThemeChoice Theme { get; init; } = ThemeChoice.FollowSystem;

    /// <summary>Whether the grid lines are drawn, in the plan and on the 3D ground. Drawing only; see <see cref="SnapToGrid"/>.</summary>
    public bool ShowGrid { get; init; } = true;

    /// <summary>The sheet the drawing is on (#142): cosmetic, in the plan and the 3D view.</summary>
    public SketchPaper SketchPaper { get; init; } = SketchPaper.Napkin;

    /// <summary>The pencil the drawing's lines are in (#142): cosmetic.</summary>
    public SketchLine SketchLine { get; init; } = SketchLine.Carpenter;

    /// <summary>
    /// The blade's saw kerf, in the cut layout and the shopping list (#138). Stored exactly, as a
    /// length; zero is allowed. The default is a practice default, not a fact about the person's blade.
    /// </summary>
    public Napkin.Core.Geometry.Length SawKerf { get; init; } = Napkin.Modules.Furniture.CutLayout.DefaultKerf;

    /// <summary>
    /// The load a shelf's sag is estimated under, lb/sq ft (furniture-checks §3): KCMA's shelf test
    /// load until the person types another.
    /// </summary>
    public decimal ShelfLoadPsf { get; init; } = Napkin.Modules.Furniture.ShelfSag.KcmaLoadPsf;

    /// <summary>The long-term sag the person will accept, or null: no default, so no verdict until one is typed (§9.2).</summary>
    public Napkin.Core.Geometry.Length? ShelfSagLimit { get; init; }

    /// <summary>
    /// Whether the standard views (Bottom–Right) draw the edges a nearer part hides, as light dashes
    /// (docs/design/standard-views.md §2.3). On unless the person turns it off.
    /// </summary>
    public bool ShowHiddenEdges { get; init; } = true;

    /// <summary>Whether drags and tools land on the grid. Separate from whether it is drawn.</summary>
    public bool SnapToGrid { get; init; } = true;

    /// <summary>Which view a design opens in when it is opened (not the one on screen).</summary>
    public OpenDesignsIn OpenIn { get; init; } = OpenDesignsIn.LastUsed;

    /// <summary>Whether the sheet — Top, Front, Right and 3D at once — was showing (standard-views §11.1).</summary>
    public bool ShowSheet { get; init; }

    /// <summary>Whether the Parts view draws its pieces flat or in 3D (parts-view §3).</summary>
    public PartsStyle PartsStyle { get; init; } = PartsStyle.Flat;

    /// <summary>Whether the Parts view groups its pieces by stock, under title bands (parts-view §4.4).</summary>
    public bool GroupPartsByStock { get; init; }

    /// <summary>The view the person was last in; what <see cref="OpenDesignsIn.LastUsed"/> means.</summary>
    public DesignView LastView { get; init; } = DesignView.Top;

    /// <summary>The prices entered on the shopping list (#141), remembered between designs; none at first.</summary>
    public System.Collections.Immutable.ImmutableArray<SavedPrice> Prices { get; init; } = [];

    /// <summary>
    /// Where the assistant's model runs (docs/design/llm-assistant.md &#xA7;7): none until the person
    /// chooses a program on this machine in Assistant &#x2192; Where the model runs&#x2026;. No key is
    /// ever stored here.
    /// </summary>
    public AssistantSettings Assistant { get; init; } = AssistantSettings.None;

    /// <summary>
    /// The name last typed as who entered a header row by hand (manual-code-values &#xA7;8), offered again
    /// the next time; null until one is typed, when the form offers the operating system's user name.
    /// The name goes into the project file with the row, never from here by itself.
    /// </summary>
    public string? EnteredBy { get; init; }

    /// <summary>The view a newly opened design starts in: the plan is Top.</summary>
    public DesignView ViewForNewDesign() => OpenIn switch
    {
        OpenDesignsIn.Plan => DesignView.Top,
        OpenDesignsIn.Model => DesignView.Model,
        _ => LastView,
    };
}
