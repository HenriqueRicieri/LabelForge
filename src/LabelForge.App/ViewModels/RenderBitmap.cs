using System.IO;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LabelForge.Core.Rendering;

namespace LabelForge.App.ViewModels;

internal static class RenderBitmap
{
    /// <summary>
    /// A render turned into something the canvas or the Viewer can draw, on whatever thread asked. The
    /// pixel buffer is copied into the bitmap here, so the array is free the moment this
    /// returns and nothing later holds a pinned reference to it.
    ///
    /// 96 dpi is not arbitrary: the canvas sizes the underlay from <c>Bitmap.Size</c>,
    /// which is device-independent pixels, and the label is counted in printer dots. They
    /// are the same number only at 96, which is what decoding the PNG used to produce.
    /// The harness prints both sizes so the day that stops being true is visible.
    ///
    /// Null when the render produced no picture, which the caller shows as an empty canvas
    /// beside whatever the engine said went wrong.
    /// </summary>
    public static Bitmap? From(RenderResult result)
    {
        if (!result.HasImage)
        {
            return null;
        }

        if (result.Pixels is null)
        {
            using var stream = new MemoryStream(result.Png);
            return new Bitmap(stream);
        }

        GCHandle handle = GCHandle.Alloc(result.Pixels, GCHandleType.Pinned);
        try
        {
            return new Bitmap(
                PixelFormat.Bgra8888,
                AlphaFormat.Premul,
                handle.AddrOfPinnedObject(),
                new PixelSize(result.PixelWidth, result.PixelHeight),
                new Vector(96, 96),
                result.Stride);
        }
        finally
        {
            handle.Free();
        }
    }
}
