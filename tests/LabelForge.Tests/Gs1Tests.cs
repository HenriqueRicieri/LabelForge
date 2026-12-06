using LabelForge.Core.Model;
using LabelForge.Core.Rendering;
using LabelForge.Core.Zpl;
using SkiaSharp;

namespace LabelForge.Tests;

/// <summary>
/// GS1-128: application identifiers packed into one Code 128 symbol, plus the two ZPL
/// escapes that make it printable at a sane width.
/// </summary>
public sealed class Gs1Tests
{
    /// <summary>
    /// The symbol count against the rendered ink, exactly, for every case.
    ///
    /// This is what the footprint rests on, and counting characters gets it badly wrong
    /// the moment a payload uses the subset escape: the first case here is 29 characters
    /// and 14 symbols. The old formula measured it at nearly twice its real width.
    /// </summary>
    [Theory]
    [InlineData(">;>801078912345678953102001234", 14)]
    [InlineData(">;>80107891234567895", 9)]
    [InlineData(">;0107891234567895", 8)]
    [InlineData(">;>8010789123456789531020012342199", 16)]
    [InlineData(">8010789123456789531020012342199", 31)]
    [InlineData("0107891234567895", 16)]
    [InlineData("ABC12345", 8)]
    public void SymbolCount_MatchesTheRenderedInk(string data, int expectedSymbols)
    {
        Assert.Equal(expectedSymbols, Code128Encoding.CountSymbols(data));

        var element = new BarcodeElement
        {
            X = 100, Y = 100, Symbology = BarcodeSymbology.Code128, Data = data,
            HeightDots = 80, ModuleWidthDots = 2, PrintInterpretationLine = false,
        };
        var document = new LabelDocument { WidthMm = 200, HeightMm = 60, Dpmm = 8 };
        document.Elements.Add(element);

        RenderResult result = new BinaryKitsRenderer()
            .Render(new ZplGenerator().Generate(document), 200, 60, 8);
        Assert.Empty(result.Errors);

        Assert.Equal(InkWidth(result), new ElementBoundsCalculator().GetBounds(element).Width);
        Assert.Equal(Code128Encoding.WidthModules(data) * 2, InkWidth(result));
    }

    /// <summary>A payload with no escapes is unchanged, so every label that never used
    /// them keeps the footprint it had.</summary>
    [Fact]
    public void PlainData_CountsOneSymbolPerCharacter() =>
        Assert.Equal(11, Code128Encoding.CountSymbols("ABC12345678"));

    [Fact]
    public void Build_PacksFixedLengthFieldsWithNoSeparator()
    {
        string data = Gs1Payload.Build(
            [new Gs1Field("01", "07891234567895"), new Gs1Field("3102", "001234")]);

        // Subset C for the digits, one FNC1 to open, and nothing between the two fields
        // because a scanner knows how long each is.
        Assert.Equal(">;>801078912345678953102001234", data);
    }

    /// <summary>The rule that matters: a variable-length value has to be terminated, or a
    /// scanner reads it and whatever follows as one wrong value.</summary>
    [Fact]
    public void Build_SeparatesAVariableLengthFieldFromWhatFollows()
    {
        string data = Gs1Payload.Build(
            [new Gs1Field("10", "LOTE42"), new Gs1Field("01", "07891234567895")]);

        Assert.Contains("LOTE42" + Gs1Payload.Fnc1, data, StringComparison.Ordinal);
        Assert.Equal(["10", "01"], Gs1Payload.Read(data).Fields.Select(f => f.Code));
    }

    /// <summary>A trailing separator would encode a symbol that buys nothing.</summary>
    [Fact]
    public void Build_LeavesNoSeparatorAtTheEnd()
    {
        string data = Gs1Payload.Build(
            [new Gs1Field("01", "07891234567895"), new Gs1Field("21", "ABC123")]);

        Assert.False(data.EndsWith(Gs1Payload.Fnc1, StringComparison.Ordinal));
    }

    /// <summary>Letters cannot be packed two to a symbol, so a payload that mixes them
    /// moves subsets rather than paying for everything in the wider one.</summary>
    [Fact]
    public void Build_LeavesSubsetCForLetters()
    {
        string data = Gs1Payload.Build(
            [new Gs1Field("01", "07891234567895"), new Gs1Field("21", "ABC")]);

        Assert.Contains(Gs1Payload.SubsetB, data, StringComparison.Ordinal);
        Assert.True(
            Code128Encoding.CountSymbols(data) < data.Length,
            "the digits should still be packed");
    }

    [Fact]
    public void Build_AndReadBack_AgreeOnTheFields()
    {
        Gs1Field[] fields =
        [
            new("01", "07891234567895"),
            new("3102", "001234"),
            new("10", "LOTE42"),
        ];

        Gs1Reading read = Gs1Payload.Read(Gs1Payload.Build(fields));

        Assert.Equal(fields.Select(f => f.Code), read.Fields.Select(f => f.Code));
        Assert.Equal(fields.Select(f => f.Value), read.Fields.Select(f => f.Value));
        Assert.Empty(read.Problems);
    }

    /// <summary>The bracketed form is what a person reads and what belongs under the bars
    /// when a GS1-128 prints its interpretation line.</summary>
    [Fact]
    public void Describe_ProducesTheBracketedForm() =>
        Assert.Equal(
            "(01)07891234567895(3102)001234",
            Gs1Payload.Describe(">;>801078912345678953102001234"));

    [Fact]
    public void Read_ReportsAFixedLengthValueOfTheWrongSize()
    {
        Gs1Reading read = Gs1Payload.Read(">;>801078912345");

        Assert.Contains(read.Problems, p => p.Contains("(01)", StringComparison.Ordinal));
    }

    /// <summary>An identifier outside the GS1 standard is reported, not refused:
    /// private or future identifiers still read and still print.</summary>
    [Fact]
    public void Read_ReportsAnIdentifierItDoesNotKnow()
    {
        // AI 89 is unallocated in the GS1 General Specifications (91-99 are company-internal).
        Gs1Reading read = Gs1Payload.Read(">;>88912345");

        Assert.NotEmpty(read.Fields);
        Assert.Contains(read.Problems, p => p.Contains("not an identifier", StringComparison.Ordinal));
    }

    [Fact]
    public void Catalog_PinsGeneratedGs1SyntaxDictionaryRelease()
    {
        Assert.Equal("2026-01-27", Gs1Catalog.SourceRelease);
        Assert.Contains("2026-01-27", Gs1Catalog.Specification, StringComparison.Ordinal);
        Assert.True(Gs1Catalog.All.Count >= 500, $"Expected generated full AI table, got {Gs1Catalog.All.Count}");
        Assert.NotNull(Gs1Catalog.Find("99"));
        Assert.Null(Gs1Catalog.Find("89"));
    }

    [Fact]
    public void Read_ValidatesCheckDigitDateAndPairAssociations()
    {
        // Bad GTIN check digit (should end in 5, not 9).
        Gs1Reading badCheck = Gs1Payload.Read(">;>80107891234567899");
        Assert.Contains(badCheck.Problems, p => p.Contains("check digit", StringComparison.OrdinalIgnoreCase));

        // Expiry date (17) allows DD=00 (yymmd0), rejects month 13 and day 32.
        Gs1Reading validMonthEnd = Gs1Payload.Read(">;>8010789123456789517260200");
        Assert.Empty(validMonthEnd.Problems);

        Gs1Reading badDate = Gs1Payload.Read(">;>8010789123456789517261301");
        Assert.Contains(badDate.Problems, p => p.Contains("invalid date", StringComparison.OrdinalIgnoreCase));

        // Mandatory association: (10) Batch/Lot requires (01)/(02)/(03)/(8006)/(8026).
        Gs1Reading missingReq = Gs1Payload.Read(">;>810LOTE42");
        Assert.Contains(missingReq.Problems, p => p.Contains("requires", StringComparison.OrdinalIgnoreCase));

        // Mutual exclusion: (01) GTIN and (02) Contained GTIN cannot be combined.
        Gs1Reading excluded = Gs1Payload.Read(">;>8010789123456789502078912345678953705");
        Assert.Contains(excluded.Problems, p => p.Contains("cannot be combined", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A template marker in place of a value is normal on a designed label and
    /// must not be reported as non-numeric.</summary>
    [Fact]
    public void Read_AcceptsAMarkerWhereAValueWillGo()
    {
        Gs1Reading read = Gs1Payload.Read(">;>801##EAN##");

        Assert.Equal("01", Assert.Single(read.Fields).Code);
        Assert.DoesNotContain(read.Problems, p => p.Contains("digits only", StringComparison.Ordinal));
    }

    [Fact]
    public void IsGs1_RecognisesAPayloadByItsOpeningSeparator()
    {
        Assert.True(Gs1Payload.IsGs1(">;>801078912345678895"));
        Assert.False(Gs1Payload.IsGs1("0107891234567895"));
    }

    /// <summary>The real label's payload, taken from the corpus, reads back as the four
    /// fields it was written to carry.</summary>
    [Fact]
    public void Read_HandlesTheShapeARealLabelUses()
    {
        Gs1Reading read = Gs1Payload.Read(">;>801##EAN##3102123456" + Gs1Payload.Fnc1 + "21##CODIGO_VOLUME##");

        Assert.Equal(["01", "3102", "21"], read.Fields.Select(f => f.Code));
    }

    /// <summary>
    /// The failure the assembler exists to prevent, seen from the reading side. Written
    /// without the separator after the batch number, the value runs on and swallows the
    /// two fields after it, so the payload reads back as one over-long field. Nothing
    /// about the barcode fails; it scans and returns the wrong thing.
    /// </summary>
    [Fact]
    public void Read_NamesAVariableFieldThatSwallowedWhatFollowed()
    {
        Gs1Reading read = Gs1Payload.Read(">;>810LOTE42>:01078912345678953102001234");

        Gs1Field only = Assert.Single(read.Fields);
        Assert.Equal("10", only.Code);
        Assert.Contains(read.Problems, p => p.Contains("separator after it is missing", StringComparison.Ordinal));
    }

    /// <summary>And the same fields assembled properly raise nothing, which is the
    /// difference the separator makes.</summary>
    [Fact]
    public void Build_ProducesThePayloadThatDoesNotSwallow()
    {
        string data = Gs1Payload.Build(
        [
            new Gs1Field("10", "LOTE42"),
            new Gs1Field("01", "07891234567895"),
            new Gs1Field("3102", "001234"),
        ]);

        Gs1Reading read = Gs1Payload.Read(data);

        Assert.Equal(["10", "01", "3102"], read.Fields.Select(f => f.Code));
        Assert.Empty(read.Problems);
    }

    [Fact]
    public void BuildDataMatrix_EmitsLeadingFnc1AndSeparatesVariableFields()
    {
        Gs1Field[] fields =
        [
            new("01", "07891234567895"),
            new("17", "261231"),
            new("10", "LOTE_42"),
            new("21", "SER99"),
        ];

        string payload = Gs1Payload.BuildDataMatrix(fields);

        Assert.Equal("_101078912345678951726123110LOTE__42_121SER99", payload);
        Gs1Reading read = Gs1Payload.ReadDataMatrix(payload);
        Assert.Equal(fields, read.Fields);
        Assert.Empty(read.Problems);
    }

    [Fact]
    public void Gs1DataMatrix_RoundTripsDesignerZplImportWithIdenticalFields()
    {
        Gs1Field[] fields =
        [
            new("01", "07891234567895"),
            new("17", "261231"),
            new("10", "LOTE42"),
            new("21", "SER99"),
        ];
        var doc = new LabelDocument { WidthMm = 80, HeightMm = 50, Dpmm = 8 };
        doc.Elements.Add(new DataMatrixElement
        {
            X = 40,
            Y = 40,
            ModuleSizeDots = 4,
            IsGs1 = true,
            Data = Gs1Payload.BuildDataMatrix(fields),
        });

        string zpl = new ZplGenerator().Generate(doc);
        Assert.Contains("^BXN,4,200,,,,_^FD_101078912345678951726123110LOTE42_121SER99^FS", zpl, StringComparison.Ordinal);
        Assert.DoesNotContain("^FH_", zpl, StringComparison.Ordinal);

        LabelForge.Core.Io.ZplDocumentImportResult imported = LabelForge.Core.Io.ZplDocumentImport.FromZpl(zpl, 8);
        DataMatrixElement dm = Assert.IsType<DataMatrixElement>(Assert.Single(imported.Document.Elements));
        Assert.True(dm.IsGs1);
        Assert.Equal(4, dm.ModuleSizeDots);

        Gs1Reading read = Gs1Payload.ReadDataMatrix(dm.Data);
        Assert.Equal(fields, read.Fields);
        Assert.Empty(read.Problems);
    }

    [Fact]
    public void Gs1DataMatrix_ImportsLegacyTildeEscapeAndNormalizesToUnderscore()
    {
        string zpl = "^XA^FO20,20^BXN,4,200,,,,~^FD~1010789123456789510LOT_A~121SER1^FS^XZ";

        LabelForge.Core.Io.ZplDocumentImportResult imported = LabelForge.Core.Io.ZplDocumentImport.FromZpl(zpl, 8);
        DataMatrixElement dm = Assert.IsType<DataMatrixElement>(Assert.Single(imported.Document.Elements));

        Assert.True(dm.IsGs1);
        Gs1Reading read = Gs1Payload.ReadDataMatrix(dm.Data);
        Assert.Equal(
            [new Gs1Field("01", "07891234567895"), new Gs1Field("10", "LOT_A"), new Gs1Field("21", "SER1")],
            read.Fields);
        Assert.Empty(read.Problems);
    }

    [Fact]
    public void Gs1DataMatrix_AcceptsBracketedInputAndPreservesTemplateMarkers()
    {
        var doc = new LabelDocument { WidthMm = 80, HeightMm = 50, Dpmm = 8 };
        doc.Elements.Add(new DataMatrixElement
        {
            X = 40,
            Y = 40,
            ModuleSizeDots = 4,
            IsGs1 = true,
            Data = "(01)07891234567895(17)261231(10)##LOTE_PROD##(21)SER99",
        });

        string zpl = new ZplGenerator().Generate(doc);
        Assert.Contains("^BXN,4,200,,,,_^FD_101078912345678951726123110##LOTE_PROD##_121SER99^FS", zpl, StringComparison.Ordinal);

        Gs1Reading read = Gs1Payload.ReadDataMatrix(doc.Elements.OfType<DataMatrixElement>().Single().Data);
        Assert.Equal(["01", "17", "10", "21"], read.Fields.Select(f => f.Code));
        Assert.Equal("##LOTE_PROD##", read.Fields[2].Value);
        Assert.Empty(read.Problems);
    }

    [Fact]
    public void Gs1DataMatrix_TriggersLabelChecksAndRendersInOfflinePreview()
    {
        var doc = new LabelDocument { WidthMm = 80, HeightMm = 50, Dpmm = 8 };
        var good = new DataMatrixElement
        {
            X = 40,
            Y = 40,
            ModuleSizeDots = 4,
            IsGs1 = true,
            Data = Gs1Payload.BuildDataMatrix([new Gs1Field("01", "07891234567895"), new Gs1Field("17", "261231")]),
        };
        doc.Elements.Add(good);

        string zpl = new ZplGenerator().Generate(doc);
        RenderResult rendered = new BinaryKitsRenderer().Render(zpl, 80, 50, 8);
        Assert.Empty(rendered.Errors);
        Assert.True(InkWidth(rendered) > 0, "Offline preview should draw the GS1 DataMatrix symbol");

        // Now break fixed-length (01) and verify LabelChecks flags it as gs1.structure.
        good.Data = "_1010789123";
        IReadOnlyList<LabelForge.Core.Checks.LabelFinding> findings = LabelForge.Core.Checks.LabelChecks.Run(doc);
        Assert.Contains(findings, f => f.Code == LabelForge.Core.Checks.FindingCodes.Gs1Structure && f.ElementIds.Contains(good.Id));
    }

    [Fact]
    public void RectangularDataMatrix_RoundTripsLflZplImportAndFirmwareCheck()
    {
        var doc = new LabelDocument { WidthMm = 80, HeightMm = 50, Dpmm = 8 };
        var plainRect = new DataMatrixElement
        {
            X = 20,
            Y = 20,
            ModuleSizeDots = 4,
            Data = "ABC12",
            AspectRatio = DataMatrixAspectRatio.Rectangular,
        };
        var gs1Rect = new DataMatrixElement
        {
            X = 20,
            Y = 80,
            ModuleSizeDots = 4,
            IsGs1 = true,
            AspectRatio = DataMatrixAspectRatio.Rectangular,
            Data = Gs1Payload.BuildDataMatrix([new Gs1Field("01", "07891234567895"), new Gs1Field("17", "261231")]),
        };
        doc.Elements.Add(plainRect);
        doc.Elements.Add(gs1Rect);

        // .lfl JSON round-trip
        string json = LabelForge.Core.Io.LabelDocumentJson.Serialize(doc);
        LabelDocument reloaded = LabelForge.Core.Io.LabelDocumentJson.Deserialize(json);
        Assert.All(reloaded.Elements.OfType<DataMatrixElement>(), dm => Assert.Equal(DataMatrixAspectRatio.Rectangular, dm.AspectRatio));

        // ZPL emission and import round-trip
        string zpl = new ZplGenerator().Generate(doc);
        Assert.Contains("^BXN,4,200,,,,,2^FDABC12^FS", zpl, StringComparison.Ordinal);
        Assert.Contains("^BXN,4,200,,,,_,2^FD_1010789123456789517261231^FS", zpl, StringComparison.Ordinal);

        LabelForge.Core.Io.ZplDocumentImportResult imported = LabelForge.Core.Io.ZplDocumentImport.FromZpl(zpl, 8);
        DataMatrixElement[] importedDms = imported.Document.Elements.OfType<DataMatrixElement>().ToArray();
        Assert.Equal(2, importedDms.Length);
        Assert.Equal(DataMatrixAspectRatio.Rectangular, importedDms[0].AspectRatio);
        Assert.False(importedDms[0].IsGs1);
        Assert.Equal(DataMatrixAspectRatio.Rectangular, importedDms[1].AspectRatio);
        Assert.True(importedDms[1].IsGs1);

        // Classic rectangular ECC 200 footprint math: 5 codewords ("ABC12") -> 8x18 modules * 4 dots = 72x32 dots.
        DotRect bounds = new ElementBoundsCalculator().GetBounds(plainRect);
        Assert.Equal(18 * 4, bounds.Width);
        Assert.Equal(8 * 4, bounds.Height);

        // Older firmware (< x.16.5) triggers firmware rule warning; newer firmware is silent.
        var oldPrinter = new LabelForge.Core.Printers.PrinterProfile("old", "OldZebra", 203, 8, 104, "V60.15.0Z");
        var newPrinter = new LabelForge.Core.Printers.PrinterProfile("new", "NewZebra", 203, 8, 104, "V60.16.5Z");
        Assert.Contains(
            LabelForge.Core.Checks.LabelChecks.Run(doc, new LabelForge.Core.Checks.LabelCheckOptions { PrinterProfile = oldPrinter }),
            f => f.Code == LabelForge.Core.Checks.FindingCodes.PrinterFirmware && f.Message.Contains("rectangular", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(
            LabelForge.Core.Checks.LabelChecks.Run(doc, new LabelForge.Core.Checks.LabelCheckOptions { PrinterProfile = newPrinter }),
            f => f.Code == LabelForge.Core.Checks.FindingCodes.PrinterFirmware);

        // Offline preview renders rectangular Data Matrix with exact 18x8 aspect (wider than tall).
        var singleRectDoc = new LabelDocument { WidthMm = 80, HeightMm = 50, Dpmm = 8 };
        singleRectDoc.Elements.Add(plainRect);
        RenderResult rectRendered = new BinaryKitsRenderer().Render(new ZplGenerator().Generate(singleRectDoc), 80, 50, 8);
        Assert.Empty(rectRendered.Errors);
        (int rectW, int rectH) = InkSize(rectRendered);
        Assert.Equal(18 * 4, rectW);
        Assert.Equal(8 * 4, rectH);

        // Multi-AI GS1 DataMatrix with variable-length AI 10 followed by AI 21 encodes true GS (0x1D) separator.
        var gs1Doc = new LabelDocument { WidthMm = 80, HeightMm = 50, Dpmm = 8 };
        gs1Doc.Elements.Add(new DataMatrixElement
        {
            X = 40,
            Y = 40,
            ModuleSizeDots = 5,
            IsGs1 = true,
            Data = "_1010789123456789510LOT99_121SER77",
        });
        LabelForge.Core.Checks.BarcodeDecodeReport decodeReport = LabelForge.Core.Checks.BarcodeDecodeCheck.Run(gs1Doc);
        Assert.True(decodeReport.AllPassed, decodeReport.Summary);
        string decoded = decodeReport.Items[0].DecodedPayload ?? string.Empty;
        Assert.Contains('\u001D', decoded);
        Assert.DoesNotContain("_1", decoded, StringComparison.Ordinal);

        // Full multi-element document renders cleanly without errors.
        RenderResult rendered = new BinaryKitsRenderer().Render(zpl, 80, 50, 8);
        Assert.Empty(rendered.Errors);
        Assert.True(InkWidth(rendered) > 0);
    }

    private static (int Width, int Height) InkSize(RenderResult result)
    {
        using SKBitmap? bitmap = SKBitmap.Decode(result.Png);
        Assert.NotNull(bitmap);

        int minX = int.MaxValue, maxX = -1, minY = int.MaxValue, maxY = -1;
        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                if (bitmap.GetPixel(x, y).Red < 128)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        return maxX < minX ? (0, 0) : (maxX - minX + 1, maxY - minY + 1);
    }

    private static int InkWidth(RenderResult result)
    {
        using SKBitmap? bitmap = SKBitmap.Decode(result.Png);
        Assert.NotNull(bitmap);

        int minX = int.MaxValue, maxX = -1;
        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                if (bitmap.GetPixel(x, y).Red < 128)
                {
                    minX = Math.Min(minX, x);
                    maxX = Math.Max(maxX, x);
                }
            }
        }

        return maxX < 0 ? 0 : maxX - minX + 1;
    }
}
