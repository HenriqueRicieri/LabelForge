using BinaryKits.Zpl.Viewer;
using System.Collections.Generic;

namespace BinaryKits.Zpl.Label.Elements
{
    /// <summary>
    /// ^XGd:o.x,mx,my
    /// </summary>
    public class ZplRecallGraphic : ZplPositionedElementBase
    {
        public char StorageDevice { get; private set; }
        public string ImageName { get; private set; }
        private string _extension { get; set; }
        public int MagnificationFactorX { get; private set; }
        public int MagnificationFactorY { get; private set; }
        internal StoredGrfGraphic SnapshotGrf { get; }
        internal byte[] SnapshotImageBytes { get; }
        internal bool SnapshotCaptured { get; }

        public ZplRecallGraphic(
            int positionX,
            int positionY,
            char storageDevice,
            string imageName,
            int magnificationFactorX = 1,
            int magnificationFactorY = 1,
            bool bottomToTop = false,
            bool useDefaultPosition = true)
            : base(positionX, positionY, bottomToTop, useDefaultPosition)
        {
            _extension = "GRF";

            StorageDevice = storageDevice;
            ImageName = imageName;
            MagnificationFactorX = magnificationFactorX;
            MagnificationFactorY = magnificationFactorY;
        }

        internal ZplRecallGraphic(
            int positionX,
            int positionY,
            char storageDevice,
            string imageName,
            int magnificationFactorX,
            int magnificationFactorY,
            bool bottomToTop,
            bool useDefaultPosition,
            StoredGrfGraphic snapshotGrf,
            byte[] snapshotImageBytes,
            bool snapshotCaptured)
            : this(positionX, positionY, storageDevice, imageName, magnificationFactorX, magnificationFactorY, bottomToTop, useDefaultPosition)
        {
            SnapshotGrf = snapshotGrf;
            SnapshotImageBytes = snapshotImageBytes;
            SnapshotCaptured = snapshotCaptured;
        }

        ///<inheritdoc/>
        public override IEnumerable<string> Render(ZplRenderOptions context)
        {
            var result = new List<string>();
            result.AddRange(RenderPosition(context));
            result.Add($"^XG{StorageDevice}:{ImageName}.{_extension},{MagnificationFactorX},{MagnificationFactorY}^FS");

            return result;
        }
    }
}
