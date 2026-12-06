using BinaryKits.Zpl.Label.Elements;

using System;
using System.IO;

namespace BinaryKits.Zpl.Viewer.CommandAnalyzers
{
    internal static class StoredImageName
    {
        public static string Normalize(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }

            string trimmed = raw.Trim();
            char device = 'R';
            string name = trimmed;
            int colon = trimmed.IndexOf(':');
            if (colon == 1 && char.IsLetter(trimmed[0]))
            {
                device = char.ToUpperInvariant(trimmed[0]);
                name = trimmed.Substring(2);
            }

            string stem = Path.GetFileNameWithoutExtension(name).ToUpperInvariant();
            return $"{device}:{stem}";
        }
    }

    public class ImageSaveZplCommandAnalyzer : ZplCommandAnalyzerBase
    {
        public ImageSaveZplCommandAnalyzer(VirtualPrinter virtualPrinter) : base("^IS", virtualPrinter) { }

        public override ZplElementBase Analyze(string zplCommand)
        {
            string[] zplDataParts = this.SplitCommand(zplCommand);
            if (zplDataParts.Length > 0)
            {
                string name = StoredImageName.Normalize(zplDataParts[0]);
                if (name.Length > 0)
                {
                    this.VirtualPrinter.SetNextImageSaveName(name);
                }
            }

            return null;
        }
    }

    public class ImageLoadZplCommandAnalyzer : ZplCommandAnalyzerBase
    {
        public ImageLoadZplCommandAnalyzer(VirtualPrinter virtualPrinter) : base("^IL", virtualPrinter) { }

        public override ZplElementBase Analyze(string zplCommand)
        {
            string[] zplDataParts = this.SplitCommand(zplCommand);
            if (zplDataParts.Length > 0)
            {
                string name = StoredImageName.Normalize(zplDataParts[0]);
                if (name.Length > 0)
                {
                    return new ZplImageLoad(name);
                }
            }

            return null;
        }
    }

    public class ImageDeleteZplCommandAnalyzer : ZplCommandAnalyzerBase
    {
        public ImageDeleteZplCommandAnalyzer(VirtualPrinter virtualPrinter) : base("^ID", virtualPrinter) { }

        public override ZplElementBase Analyze(string zplCommand)
        {
            string[] zplDataParts = this.SplitCommand(zplCommand);
            if (zplDataParts.Length > 0)
            {
                string name = StoredImageName.Normalize(zplDataParts[0]);
                if (name.Length > 0)
                {
                    return new ZplImageDelete(name);
                }
            }

            return null;
        }
    }
}
