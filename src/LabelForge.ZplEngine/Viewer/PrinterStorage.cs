using BinaryKits.Zpl.Label.ImageConverters;
using System.Collections.Concurrent;

namespace BinaryKits.Zpl.Viewer
{
    public class PrinterStorage : IPrinterStorage
    {
        private readonly ConcurrentDictionary<char, ConcurrentDictionary<string, byte[]>> cache;
        private readonly ConcurrentDictionary<(char Device, string Name), StoredGrfGraphic> grfCache;
        private readonly ConcurrentDictionary<(char Device, string Name), byte> downloadedGrfNames;

        public PrinterStorage()
        {
            this.cache = new ConcurrentDictionary<char, ConcurrentDictionary<string, byte[]>>();
            this.grfCache = new ConcurrentDictionary<(char Device, string Name), StoredGrfGraphic>();
            this.downloadedGrfNames = new ConcurrentDictionary<(char Device, string Name), byte>();
        }

        public void AddFile(char storageDevice, string fileName, byte[] data)
        {
            ConcurrentDictionary<string, byte[]> files = this.cache.GetOrAdd(
                storageDevice,
                static _ => new ConcurrentDictionary<string, byte[]>());
            files[fileName] = data;
            this.grfCache.TryRemove((storageDevice, fileName), out _);
        }

        internal void AddGrf(char storageDevice, string fileName, byte[] rawGrfData, int bytesPerRow)
        {
            this.grfCache[(storageDevice, fileName)] = new StoredGrfGraphic(rawGrfData, bytesPerRow);
            this.downloadedGrfNames[(storageDevice, fileName)] = 0;

            if (this.cache.TryGetValue(storageDevice, out ConcurrentDictionary<string, byte[]> files))
            {
                files.TryRemove(fileName, out _);
            }
        }

        internal bool TryGetGrf(char storageDevice, string fileName, out StoredGrfGraphic graphic)
        {
            return this.grfCache.TryGetValue((storageDevice, fileName), out graphic);
        }

        internal bool WasDownloadedByZpl(char storageDevice, string fileName)
        {
            return this.downloadedGrfNames.ContainsKey((storageDevice, fileName));
        }

        public byte[] GetFile(char storageDevice, string fileName)
        {
            if (this.cache.TryGetValue(storageDevice, out ConcurrentDictionary<string, byte[]> files) &&
                files.TryGetValue(fileName, out byte[] data) &&
                data != null)
            {
                return data;
            }

            if (this.grfCache.TryGetValue((storageDevice, fileName), out StoredGrfGraphic grf))
            {
                return new SkiaSharpImageConverter().ConvertImage(grf.RawData, grf.BytesPerRow);
            }

            return [];
        }
    }

    internal sealed class StoredGrfGraphic
    {
        public byte[] RawData { get; }
        public int BytesPerRow { get; }

        public StoredGrfGraphic(byte[] rawData, int bytesPerRow)
        {
            this.RawData = rawData;
            this.BytesPerRow = bytesPerRow;
        }
    }
}
