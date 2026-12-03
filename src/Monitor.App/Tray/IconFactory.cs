using System.IO;
using System.Windows.Media.Imaging;

namespace PcHeatMonitor.App.Tray;

/// <summary>
/// Builds a classic Windows icon (.ico with PNG-compressed images) from WPF bitmaps. H.NotifyIcon's
/// <c>IconSource</c> rejects RenderTargetBitmap ("ImageSource type … is not supported") and its own
/// GeneratedIconSource throws in WPF, so the tray gets a System.Drawing.Icon through <c>TaskbarIcon.Icon</c>.
/// </summary>
public static class IconFactory
{
    public static System.Drawing.Icon ToIcon(IReadOnlyList<BitmapSource> images)
    {
        var pngs = images.Select(img =>
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(img));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return (img.PixelWidth, img.PixelHeight, Bytes: ms.ToArray());
        }).ToList();

        using var ico = new MemoryStream();
        using (var w = new BinaryWriter(ico, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write((short)0);              // reserved
            w.Write((short)1);              // type: icon
            w.Write((short)pngs.Count);
            var offset = 6 + 16 * pngs.Count;
            foreach (var (width, height, bytes) in pngs)
            {
                w.Write((byte)(width >= 256 ? 0 : width));
                w.Write((byte)(height >= 256 ? 0 : height));
                w.Write((byte)0);           // palette colours
                w.Write((byte)0);           // reserved
                w.Write((short)1);          // colour planes
                w.Write((short)32);         // bits per pixel
                w.Write(bytes.Length);
                w.Write(offset);
                offset += bytes.Length;
            }
            foreach (var p in pngs) w.Write(p.Bytes);
        }
        ico.Position = 0;
        return new System.Drawing.Icon(ico);
    }
}
