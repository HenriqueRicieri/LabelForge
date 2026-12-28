using System.Text.Json.Serialization;

namespace LabelForge.Core.Model;

/// <summary>One named test-data preset stored in a .lfl for previewing edge cases
/// (such as long text or heavy accents) without modifying saved template markers.</summary>
public sealed record SampleScenario(string Name, Dictionary<string, string> Values);

/// <summary>
/// The label being designed: physical size in millimeters, a target print density,
/// and the ordered elements placed on it. This is the single source of truth; the
/// canvas edits it and the ZPL generator reads it.
/// </summary>
public sealed class LabelDocument
{
    private double _heightMm = 150;

    /// <summary>Physical label width in millimeters.</summary>
    public double WidthMm { get; set; } = 100;

    /// <summary>
    /// Physical label height in millimeters.
    ///
    /// On <see cref="IsContinuous"/> stock this is not a stored size at all: a
    /// continuous roll has no die cut, so the label is exactly as long as what is on it
    /// and the value is measured from the content every time it is read. Everything
    /// downstream keeps working unchanged because there is still only one height, which
    /// is the point: the canvas, the generated ^LL and the PDF cannot end up disagreeing
    /// about how long the label is.
    ///
    /// The assigned value is kept underneath, so turning continuous stock off restores a
    /// real die-cut height rather than freezing whatever the content happened to measure.
    /// </summary>
    [JsonIgnore]
    public double HeightMm
    {
        get => IsContinuous ? ContinuousLength.Mm(this) : _heightMm;
        set => _heightMm = value;
    }

    /// <summary>
    /// What the .lfl and every undo snapshot store under "HeightMm": the assigned height,
    /// never the measured one. Writing the getter above would replace the die-cut height
    /// with the content's length on the first save or undo of a continuous label, and
    /// turning continuous off would then restore that instead.
    /// </summary>
    [JsonInclude]
    [JsonPropertyName("HeightMm")]
    private double StoredHeightMm
    {
        get => _heightMm;
        set => _heightMm = value;
    }

    /// <summary>
    /// True when the label is printed on continuous stock: a roll with no gaps, notches
    /// or die cuts, where the printer is told how far to advance rather than sensing it.
    ///
    /// This changes what the label is, not just how it is described. The height stops
    /// being a fixed size and becomes the content's own length, there is no bottom edge
    /// for an element to fall off, and the die-cut corner radius stops meaning anything
    /// because nothing is die cut.
    /// </summary>
    public bool IsContinuous { get; set; }

    /// <summary>
    /// Warn when a symbol's quiet zone is not clear. On by default: a barcode that needs
    /// a second pass to scan is a label that failed, and the crowding that causes it is
    /// invisible on a design where everything looks neatly packed.
    ///
    /// It only ever produces warnings. The quiet zone is blank stock, so nothing about
    /// this reaches the ZPL, and a label that deliberately crowds a symbol still prints
    /// exactly as drawn once the switch is off.
    /// </summary>
    public bool CheckQuietZones { get; set; } = true;

    /// <summary>Blank stock left after the last ink on continuous media, in millimeters.
    /// Without it the next label starts on the previous one's last row of dots, which is
    /// not a gap anyone can tear or cut along.</summary>
    public double ContinuousMarginMm { get; set; } = 3;

    /// <summary>Print density in dots per millimeter (8 = 203 dpi, 12 = 300, 24 = 600).</summary>
    public int Dpmm { get; set; } = 8;

    /// <summary>Text encoding emitted in generated ZPL (^CI28 UTF-8 by default, or ^CI0 with
    /// ^FH_ code page 850 escapes for pre-x.14 Zebra firmware). Omitted from .lfl JSON when
    /// default so existing files stay byte-identical.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public TextEncodingMode TextEncoding { get; set; } = TextEncodingMode.Utf8;

    /// <summary>
    /// How many of this label sit side by side across the web; 1 is an ordinary roll.
    ///
    /// This describes the stock, not the design. The label is still one label: it is
    /// drawn once, edited once and measured once, and a single label's ZPL is unchanged
    /// by it. What it changes is the run, which repeats the design across the web so one
    /// pull of the media produces this many labels. <see cref="AcrossLayout"/> holds the
    /// arithmetic and <see cref="Zpl.PrintJob"/> is what applies it.
    /// </summary>
    public int LabelsAcross { get; set; } = 1;

    /// <summary>Blank liner between one column and the next, in millimeters. Zero is a
    /// butt-cut web, which is real stock; the Zebra catalog's multi-across media all leave
    /// 2 or 3.18 mm.</summary>
    public double AcrossGapMm { get; set; }

    /// <summary>
    /// Die-cut corner radius in millimeters; 0 is a square-cornered label. Set from the
    /// media catalog or a saved preset, and editable by hand.
    ///
    /// This describes the physical stock, not the print. It shapes the canvas and the
    /// PDF so the design is checked against the label that actually exists, and it never
    /// reaches the ZPL, which has no notion of the label's outline.
    /// </summary>
    public double CornerRadiusMm { get; set; }

    private IList<Element> _elements = new List<Element>();
    private IDictionary<string, string> _sampleValues = new Dictionary<string, string>();
    private IDictionary<string, VariableDefinition> _variables =
        new Dictionary<string, VariableDefinition>();
    private List<SampleScenario>? _sampleScenarios;
    private IList<int> _verticalGuides = new List<int>();
    private IList<int> _horizontalGuides = new List<int>();

    public IList<Element> Elements { get => _elements; init => _elements = value; }

    /// <summary>Job-level print settings emitted with the label (quantity, darkness,
    /// speed). Part of the document so a label prints the same from any machine.</summary>
    public PrintSettings Print { get => _print; init => _print = value; }
    private PrintSettings _print = new();

    /// <summary>
    /// How this label's template markers are written. Defaults to `##NAME##`, which is
    /// what every label saved before this used, so nothing existing changes.
    ///
    /// It lives on the document rather than in the code because the delimiters belong to
    /// whichever system fills the markers in, and that is not always the same system.
    /// </summary>
    public MarkerSyntax Markers { get; set; } = MarkerSyntax.Default;

    /// <summary>
    /// Name of the field catalog this label is designed against, or empty for none.
    ///
    /// Only the name is stored. Catalogs are per machine, like the media presets, so a
    /// label that arrives on a machine without this one still opens and prints; it just
    /// loses completion and the unknown-marker check until the catalog is imported.
    /// </summary>
    public string FieldCatalog { get; set; } = string.Empty;

    /// <summary>Preview sample values per template variable name (##NAME## markers).
    /// Preview-only: exported and printed ZPL keeps the literal markers. Variables
    /// without an entry fall back to the default sample.</summary>
    public IDictionary<string, string> SampleValues
    {
        get => _sampleValues;
        init => _sampleValues = value;
    }

    /// <summary>How each template variable is filled, by variable name. Only variables
    /// that are not plain external markers need an entry, so a document without counters
    /// or clocks serializes exactly as it did before they existed.</summary>
    public IDictionary<string, VariableDefinition> Variables
    {
        get => _variables;
        init => _variables = value;
    }

    /// <summary>Named preview test-data presets (for example "Default", "Long text",
    /// "Accents") stored in the .lfl. Omitted from JSON when empty so existing files stay
    /// byte-identical.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IList<SampleScenario>? SampleScenarios
    {
        get => _sampleScenarios is { Count: > 0 } ? _sampleScenarios : null;
        init => _sampleScenarios = value is { Count: > 0 } ? new List<SampleScenario>(value) : null;
    }

    public List<SampleScenario> GetOrCreateSampleScenarios() =>
        _sampleScenarios ??= [];

    /// <summary>
    /// Design grid pitch in millimeters; 0 turns it off, which is how the print settings
    /// say the same thing.
    ///
    /// One number rather than a switch for showing it and another for snapping to it. The
    /// two are the same intention in practice, and a grid you can see but slide through,
    /// or snap to but not see, is a state worth nobody's time.
    ///
    /// A design aid like the guides: saved with the label, covered by undo, and never
    /// anywhere near the ZPL.
    /// </summary>
    public double GridPitchMm { get; set; }

    /// <summary>Vertical alignment guides: X positions in dots. Design aids only,
    /// never printed; they ride the undo/save pipeline like any document change.</summary>
    public IList<int> VerticalGuides { get => _verticalGuides; init => _verticalGuides = value; }

    /// <summary>Horizontal alignment guides: Y positions in dots.</summary>
    public IList<int> HorizontalGuides { get => _horizontalGuides; init => _horizontalGuides = value; }

    /// <summary>Isolate all mutable render inputs before dispatching background work.</summary>
    public LabelDocument CopyForRender()
    {
        var copy = ShallowCopy();
        copy._print = Print.Copy();
        for (int i = 0; i < copy.Elements.Count; i++)
            copy.Elements[i] = copy.Elements[i].CopyForRender();
        foreach (var (name, definition) in Variables)
            copy.Variables[name] = definition.Clone();
        return copy;
    }

    /// <summary>One CSV row's copy of a template the batch keeps to itself: its own print
    /// settings and text-bearing elements, which are what a row changes. Images, variables,
    /// samples and guides stay shared, so nothing given this copy may edit those.</summary>
    internal LabelDocument CopyForRow()
    {
        var copy = (LabelDocument)MemberwiseClone();
        copy._print = Print?.Copy()!;
        copy._elements = _elements.Select(e => e is ImageElement ? e : e.CopyForRender()).ToList();
        return copy;
    }

    /// <summary>Owns its collections but shares elements, variable definitions and print settings.</summary>
    public LabelDocument ShallowCopy()
    {
        var copy = (LabelDocument)MemberwiseClone();
        copy._elements = new List<Element>(_elements);
        copy._sampleValues = new Dictionary<string, string>(_sampleValues);
        copy._variables = new Dictionary<string, VariableDefinition>(_variables);
        copy._sampleScenarios = _sampleScenarios is null
            ? null
            : _sampleScenarios.Select(s => new SampleScenario(s.Name, new Dictionary<string, string>(s.Values))).ToList();
        copy._verticalGuides = new List<int>(_verticalGuides);
        copy._horizontalGuides = new List<int>(_horizontalGuides);
        return copy;
    }

    [JsonIgnore]
    public int WidthDots => Units.MmToDots(WidthMm, Dpmm);

    [JsonIgnore]
    public int HeightDots => Units.MmToDots(HeightMm, Dpmm);

    /// <summary>The radius that can actually be drawn. Past half the shorter side the
    /// corners would overlap, which is not a shape any die cuts, so the clamp lives here
    /// and every drawing surface reads it rather than repeating the rule. Continuous
    /// stock has no radius at all: it is cut straight across, whatever a preset that was
    /// saved from die-cut stock happens to still carry.</summary>
    [JsonIgnore]
    public double EffectiveCornerRadiusMm => IsContinuous
        ? 0
        : Math.Clamp(CornerRadiusMm, 0, Math.Min(WidthMm, HeightMm) / 2);

    [JsonIgnore]
    public int CornerRadiusDots => Units.MmToDots(EffectiveCornerRadiusMm, Dpmm);

    /// <summary>The printed width of one pull of the media: every column and the gaps
    /// between them. Equal to <see cref="WidthMm"/> on ordinary stock, which is why it is
    /// what the printhead check measures against rather than the label's own width.</summary>
    [JsonIgnore]
    public double WebWidthMm => AcrossLayout.WebWidthMm(this);
}
