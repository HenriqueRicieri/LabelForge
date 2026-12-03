using System.Globalization;
using LabelForge.Core.Printers;

namespace LabelForge.Core.Printing;

/// <summary>
/// Parsed response to Zebra's <c>~HI</c> (Host Identification) command (ZPL II Programming
/// Guide, p. 224): <c>&lt;STX&gt;MODEL,FIRMWARE,DPMM,MEMORY[,OPTIONS]&lt;ETX&gt;</c>.
/// </summary>
public sealed record PrinterIdentity(
    string Model,
    string Firmware,
    int Dpmm,
    string Memory,
    string Options = "")
{
    public int Dpi => Dpmm switch
    {
        6 => 152,
        8 => 203,
        12 => 300,
        24 => 600,
        _ => Dpmm * 25,
    };

    /// <summary>Converts the detected identity into a saveable <see cref="PrinterProfile"/>.</summary>
    public PrinterProfile ToProfile(double maxPrintWidthMm = 104)
    {
        string slug = string.Concat(Model.Where(char.IsLetterOrDigit)).ToLowerInvariant();
        if (slug.Length == 0)
        {
            slug = "zebra";
        }

        return new PrinterProfile(
            Id: $"user-{slug}-{Dpmm}",
            ModelName: Model,
            Dpi: Dpi,
            Dpmm: Dpmm,
            MaxPrintWidthMm: maxPrintWidthMm,
            Firmware: Firmware,
            FirmwareFallback: FirmwareGeneration.Unknown,
            IsUserDefined: true);
    }

    public static PrinterIdentity Parse(string reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        string trimmed = reply.Trim('\r', '\n', ' ');
        int stx = trimmed.IndexOf('\x02');
        int etx = trimmed.IndexOf('\x03');
        if (stx >= 0)
        {
            trimmed = etx > stx ? trimmed[(stx + 1)..etx] : trimmed[(stx + 1)..];
        }
        else if (etx >= 0)
        {
            trimmed = trimmed[..etx];
        }

        string[] parts = trimmed.Split(',');
        if (parts.Length < 4)
        {
            throw new InvalidDataException("The printer did not return a valid ~HI identification reply.");
        }

        string model = parts[0].Trim();
        string firmware = parts[1].Trim();
        if (model.Length == 0 || firmware.Length == 0 ||
            !int.TryParse(parts[2].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int dpmm) ||
            dpmm is not (6 or 8 or 12 or 24))
        {
            throw new InvalidDataException("The printer ~HI reply had an unrecognized model, firmware or density.");
        }

        string memory = parts[3].Trim();
        string options = parts.Length > 4 ? string.Join(",", parts.Skip(4)).Trim() : string.Empty;
        return new PrinterIdentity(model, firmware, dpmm, memory, options);
    }
}
