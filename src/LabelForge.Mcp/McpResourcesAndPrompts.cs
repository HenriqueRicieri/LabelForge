using System.Text.Json.Nodes;

namespace LabelForge.Mcp;

/// <summary>Built-in MCP resources and prompt templates for LabelForge.</summary>
public static class McpCatalog
{
    public sealed record McpResource(string Uri, string Name, string Description, string MimeType, string Text);

    public sealed record McpPromptArg(string Name, string Description, bool Required);

    public sealed record McpPrompt(
        string Name,
        string Description,
        IReadOnlyList<McpPromptArg> Arguments,
        Func<JsonObject, string> BuildUserMessage);

    public static IReadOnlyList<McpResource> Resources { get; } =
    [
        new(
            "labelforge://guide/zpl-basics",
            "ZPL basics emitted by LabelForge",
            "Concise summary of the ZPL II commands LabelForge generates and their parameters.",
            "text/markdown",
            """
            # LabelForge ZPL Basics

            LabelForge generates deterministic, printer-safe ZPL II formats:

            - `^XA` / `^XZ`: Start and end of a label format.
            - `^CI28` (UTF-8, firmware x.14+) or `^CI0` + `^FH_` CP850 escapes (Legacy850 for older firmware).
            - `^PW<dots>` / `^LL<dots>` / `^LH0,0`: Print width, label length, and home origin in printer dots (`dots = mm * dpmm`, where 8 dpmm = 203 dpi, 12 = 300 dpi, 24 = 600 dpi).
            - `^FOx,y` (top-left origin) or `^FTx,y` (baseline origin), optional `^FR` for field reverse print.
            - Text: `^A<font><orient>,<h>,<w>` (`0` scalable, `A`-`H` bitmapped), optional `^FB<width>,<maxLines>,<spacing>,<align>,<indent>`, then `^FD...^FS`.
            - Linear barcodes (`^BY<module>,<ratio>`): `^BC` Code 128 / GS1-128 (`>;>8...`), `^B3` Code 39, `^BE` EAN-13 (12 digits; printer computes check digit 13), `^BU` UPC-A (11 digits), `^B2` Interleaved 2 of 5.
            - 2D codes: `^BQ<orient>,2,<mag>` QR Code (incl. GS1 Digital Link URIs), `^BX<orient>,<mod>,200,,,,_,<aspect>` Data Matrix (explicit `g=_` for GS1 FNC1 `_1`, `a=2` for rectangular on firmware x.16.5+), `^B7` PDF417.
            - Graphics & shapes: `^GB<w>,<h>,<t>,<B|W>,<round>` box/line, `^GE` ellipse, `^GD` diagonal line, `^GF` inline 1-bit raster, `~DG`/`^XG` shared downloaded graphics.
            - Job controls: `^PQ` quantity/cut group, `^MD` darkness delta, `^PR` speed, `^MM` media mode, `^MNN` continuous tracking, `^LT` label top offset, `^PM` mirror, `^LR` label reverse.
            """),
        new(
            "labelforge://guide/renderer-limits",
            "Offline preview renderer limits",
            "Known differences between LabelForge's offline preview (BinaryKits) and physical Zebra printers.",
            "text/markdown",
            """
            # Offline Preview Renderer Limits

            Do not try to work around these preview quirks by breaking valid ZPL:

            - **Scalable font 0**: Offline preview substitutes Roboto Condensed Regular; strokes draw slightly lighter than thermal ink.
            - **Mirror (`^PMY`) and invert (`^POI`)**: Honored by Zebra printers, not simulated by the offline preview.
            - **White ellipse (`^GE ...,W`)**: Printers erase underneath; offline preview draws nothing for white `^GE` (white `^GB` works).
            - **1-dot diagonal (`^GD` thickness 1)**: Printers draw it; offline preview requires thickness >= 2 to be visible.
            - **Interleaved 2 of 5 check digit (`^B2` e=Y)**: Printers append the Mod 10 digit; offline preview ignores `e=Y`.
            - **Rectangular Data Matrix (`^BX a=2`) and GS1 `_1` FNC1**: Printers encode rectangular symbols (firmware x.16.5+) and convert every `_1` to FNC1; offline preview renders square Data Matrix and converts only the leading `_1` (leaving mid-payload `_1` separators literal in the preview bitmap).
            - **Offline barcode decode check (`verify_barcodes`)**: Confirms digital bitmap readability and payload structure, not thermal print contrast or ISO/ANSI print grade.
            """),
        new(
            "labelforge://guide/markers",
            "Template markers and sample values",
            "How LabelForge preserves template markers in ZPL while substituting sample values for offline previews.",
            "text/markdown",
            """
            # Template Markers and Samples

            Labels often act as templates filled by an ERP or print service:

            - Default syntax: `##VARIABLE##`, `##VARIABLE@FUNCTION(args)##`, and directives `##@DIRECTIVE()##`.
            - Delimiters are configurable per document (`Markers.Open` / `Markers.Close`, e.g. `{{` / `}}`).
            - Exported and printed ZPL keeps external markers verbatim (never hex-escaping `_` inside marker names).
            - Because linear barcodes cannot encode literal `##...##`, preview rendering substitutes `SampleValues` (or numeric default `123456789012`).
            - Counters (`^SN` or host-expanded) and clocks (`^FC` or PC clock) are defined in `Document.Variables`.
            """),
    ];

    public static IReadOnlyList<McpPrompt> Prompts { get; } =
    [
        new(
            "design-label",
            "Design a Zebra label in a closed create/check/verify/fix loop.",
            [
                new("request", "What the label needs to contain, its size (mm), and target dpi.", true),
            ],
            args =>
            {
                string req = args["request"]?.ToString() ?? "Design a 100 x 50 mm shipping label at 203 dpi.";
                return $"Design this label using LabelForge tools: {req}\n\n"
                    + "Steps:\n"
                    + "1. Call get_schema (if needed) and create_label with appropriate dimensions, dpmm (8=203dpi, 12=300dpi), and elements.\n"
                    + "2. Inspect the returned preview PNG and every Preflight finding.\n"
                    + "3. Call verify_barcodes to confirm every barcode/2D code decodes cleanly.\n"
                    + "4. Iterate with edit_label until there are zero Error findings and barcodes decode cleanly.\n"
                    + "5. Summarize the final layout, dimensions, and any remaining warnings.";
            }),
        new(
            "explain-zpl",
            "Explain a raw ZPL label using deterministic command annotations and diagnostics.",
            [
                new("zpl", "Raw ZPL text to explain.", true),
            ],
            args =>
            {
                string zpl = args["zpl"]?.ToString() ?? string.Empty;
                return "Call annotate_zpl and check_zpl on the ZPL below, then explain what each section draws, "
                    + "which template markers it expects, and any potential printing or firmware issues:\n\n```zpl\n"
                    + zpl + "\n```";
            }),
        new(
            "review-label",
            "Audit an existing .lfl label for printability, quiet zones, readability, and barcode decodability.",
            [
                new("path", "Path to the .lfl file inside the allowed root.", true),
            ],
            args =>
            {
                string path = args["path"]?.ToString() ?? string.Empty;
                return $"Review the label at '{path}'. Run edit_label (with empty ops and elementOutlines=true) "
                    + "and verify_barcodes to inspect findings, quiet zones, small text, edge proximity, and barcode decodability.";
            }),
        new(
            "import-and-clean",
            "Import raw ZPL into an editable .lfl model and report any import losses or layout issues.",
            [
                new("zpl", "Raw ZPL to import.", true),
                new("dpmm", "Target print density (8, 12, or 24).", false),
            ],
            args =>
            {
                string zpl = args["zpl"]?.ToString() ?? string.Empty;
                string dpmm = args["dpmm"]?.ToString() ?? "8";
                return $"Import the following ZPL at {dpmm} dpmm using zpl_to_label, review import warnings and findings, "
                    + "and propose cleanups via edit_label:\n\n```zpl\n" + zpl + "\n```";
            }),
        new(
            "photo-to-label",
            "Rebuild a LabelForge label from a photograph or scan of a printed label, iterating visually until edges and barcodes match.",
            [
                new("imagePath", "Path to the reference photo/scan inside an allowed workspace root.", true),
                new("widthMm", "Physical label width in mm (optional if inferred).", false),
                new("heightMm", "Physical label height in mm (optional if inferred).", false),
                new("dpmm", "Target print density: 8 (203 dpi), 12 (300 dpi), or 24 (600 dpi). Defaults to 8.", false),
            ],
            args =>
            {
                string imagePath = args["imagePath"]?.ToString() ?? "label-photo.jpg";
                string w = args["widthMm"]?.ToString() ?? "100";
                string h = args["heightMm"]?.ToString() ?? "50";
                string dpmm = args["dpmm"]?.ToString() ?? "8";
                return $"Rebuild a clean editable Zebra label from the photo at '{imagePath}' ({w} x {h} mm at {dpmm} dpmm).\n\n"
                    + "Steps:\n"
                    + "1. Start with create_label at the target dimensions and dpmm (even a rough initial layout) and call compare_with_image with imagePath (add crop={x,y,width,height} if the photo includes background margins).\n"
                    + "2. Use the returned side-by-side PNG, 50% blend overlay PNG, photoBounds vs renderBounds, edgeDifferenceMm, and any offline-decoded photoBarcodes to position text, shapes, and barcodes accurately.\n"
                    + "3. Iterate with edit_label (or apply_ops when attached to the running app) and compare_with_image until ink-box edgeDifferenceMm <= 2.0 mm.\n"
                    + "4. Run verify_barcodes to confirm every barcode/2D symbol decodes back to the original payload, and resolve all Error findings.\n"
                    + "5. Fallback: if the label (or a logo/graphic region on it) is not worth rebuilding from vector elements, offer to embed the cropped photo directly as a dithered ImageElement ($type: 'image' with Atkinson, Stucki, Sierra, or Threshold dithering).";
            }),
    ];
}
