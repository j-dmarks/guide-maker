using System.Collections.Specialized;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GuideMaker.Models;

namespace GuideMaker.Capture;

/// <summary>
/// Screenshots that come from somewhere other than a recording: pasted (a snip from Windows+Shift+S, Print Screen,
/// "Copy image" in a browser, picture files copied in File Explorer), dropped, or chosen as files. Each one is saved
/// as a PNG in the guide's work folder, like a recorded screenshot.
/// </summary>
public static class PastedScreenshots
{
    private static readonly string[] PictureExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff"];

    public const string FileFilter = "Pictures (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff";

    public static bool IsPictureFile(string path) =>
        PictureExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>True if the data holds a picture, or picture files, to paste.</summary>
    public static bool HasPictures(IDataObject? data)
    {
        if (data is null) return false;
        try
        {
            return data.GetDataPresent("PNG") || data.GetDataPresent(DataFormats.Bitmap) || data.GetDataPresent(DataFormats.Dib)
                   || PictureFiles(data).Count > 0;
        }
        catch (COMException) { return false; } // the clipboard is busy
    }

    /// <summary>True if the data holds text (pasting it into a text box wins over pasting a picture).</summary>
    public static bool HasText(IDataObject? data)
    {
        try { return data?.GetDataPresent(DataFormats.UnicodeText) == true || data?.GetDataPresent(DataFormats.Text) == true; }
        catch (COMException) { return false; }
    }

    /// <summary>Picture files in the data (files copied in File Explorer, or dropped).</summary>
    public static List<string> PictureFiles(IDataObject data)
    {
        if (!data.GetDataPresent(DataFormats.FileDrop)) return [];
        var files = data.GetData(DataFormats.FileDrop) switch
        {
            string[] a => a,
            StringCollection c => c.Cast<string>().ToArray(),
            _ => []
        };
        return files.Where(f => IsPictureFile(f) && File.Exists(f)).ToList();
    }

    /// <summary>
    /// Saves the pictures in the data into the guide's work folder and returns their paths, in order. A copied
    /// screenshot gives one; copied picture files give one each. Throws if a picture can't be read.
    /// </summary>
    public static List<string> Save(IDataObject data, Guide guide)
    {
        var files = PictureFiles(data);
        if (files.Count > 0) return files.Select(f => SaveFile(f, guide)).ToList();

        // A PNG keeps the picture exactly (Snipping Tool, browsers). Otherwise Windows' bitmap formats.
        if (data.GetDataPresent("PNG") && data.GetData("PNG") is Stream png)
            return [SaveImage(Decode(png), guide, dropAlpha: false)];
        if (data.GetData(DataFormats.Bitmap) is BitmapSource bitmap)
            return [SaveImage(bitmap, guide, dropAlpha: true)];
        if (data.GetData(DataFormats.Dib) is Stream dib)
            return [SaveImage(FromDib(dib), guide, dropAlpha: true)];
        if (data.GetData(DataFormats.Bitmap) is System.Drawing.Bitmap gdi) // a DataObject filled in by code
            return [SaveImage(FromGdi(gdi), guide, dropAlpha: true)];
        throw new InvalidOperationException("There's no picture to paste.");
    }

    /// <summary>Copies a picture file into the guide's work folder as a PNG.</summary>
    public static string SaveFile(string file, Guide guide)
    {
        using var stream = File.OpenRead(file);
        return SaveImage(Decode(stream), guide, dropAlpha: false);
    }

    private static BitmapSource Decode(Stream stream)
    {
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        return decoder.Frames[0];
    }

    private static string SaveImage(BitmapSource image, Guide guide, bool dropAlpha)
    {
        // Windows' clipboard bitmaps often say "transparent" for every pixel of a screenshot: ignore their alpha.
        if (dropAlpha && image.Format != PixelFormats.Bgr24)
            image = new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0);
        // Pictures saved at another resolution (say 72 or 144 dpi) are kept at their pixel size, like screenshots.
        if (Math.Abs(image.DpiX - 96) > 0.5 || Math.Abs(image.DpiY - 96) > 0.5)
        {
            int stride = (image.PixelWidth * image.Format.BitsPerPixel + 7) / 8;
            var pixels = new byte[stride * image.PixelHeight];
            image.CopyPixels(pixels, stride, 0);
            image = BitmapSource.Create(image.PixelWidth, image.PixelHeight, 96, 96, image.Format, image.Palette, pixels, stride);
        }
        Directory.CreateDirectory(guide.WorkFolder);
        string path = guide.NewImagePath();
        using (var fs = File.Create(path))
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            encoder.Save(fs);
        }
        return path;
    }

    /// <summary>A CF_DIB clipboard bitmap (a BITMAPINFO header and the pixels) as a picture, via a .bmp file header.</summary>
    private static BitmapSource FromDib(Stream dib)
    {
        using var ms = new MemoryStream();
        dib.CopyTo(ms);
        byte[] bytes = ms.ToArray();
        int headerSize = BitConverter.ToInt32(bytes, 0);
        int bitCount = BitConverter.ToInt16(bytes, 14);
        int compression = BitConverter.ToInt32(bytes, 16);
        int colorsUsed = BitConverter.ToInt32(bytes, 32);
        int masks = compression == 3 && headerSize == 40 ? 12 : 0; // BI_BITFIELDS colour masks after a plain header
        int palette = bitCount <= 8 ? (colorsUsed == 0 ? 1 << bitCount : colorsUsed) * 4 : 0;
        int pixelOffset = 14 + headerSize + masks + palette;

        var bmp = new byte[14 + bytes.Length];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BitConverter.GetBytes(bmp.Length).CopyTo(bmp, 2);
        BitConverter.GetBytes(pixelOffset).CopyTo(bmp, 10);
        bytes.CopyTo(bmp, 14);
        return Decode(new MemoryStream(bmp));
    }

    private static BitmapSource FromGdi(System.Drawing.Bitmap gdi)
    {
        using var ms = new MemoryStream();
        gdi.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        ms.Position = 0;
        return Decode(ms);
    }
}
