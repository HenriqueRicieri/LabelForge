using System.Collections.Generic;

namespace BinaryKits.Zpl.Label.Elements
{
    public class ZplImageLoad : ZplElementBase
    {
        public string ImageName { get; }

        public ZplImageLoad(string imageName)
        {
            this.ImageName = imageName;
        }

        public override IEnumerable<string> Render(ZplRenderOptions context)
        {
            return [$"^IL{this.ImageName}"];
        }
    }

    public class ZplImageDelete : ZplElementBase
    {
        public string ImageName { get; }

        public ZplImageDelete(string imageName)
        {
            this.ImageName = imageName;
        }

        public override IEnumerable<string> Render(ZplRenderOptions context)
        {
            return [$"^ID{this.ImageName}"];
        }
    }
}
