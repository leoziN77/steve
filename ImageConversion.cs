using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Steve;

internal static class ImageConversion
{
    public static bool CanConvert(string file) => Path.GetExtension(file).ToLowerInvariant() is
        ".jpg" or ".jpeg" or ".png" or ".bmp" or ".gif" or ".tif" or ".tiff" or ".webp" or ".ico" or ".heic" or ".avif";

    public static void Convert(string source, string destination)
    {
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um nome diferente da imagem de origem.");

        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (input.Length > 128L * 1024 * 1024)
                    throw new IOException("Escolha uma imagem com até 128 MB.");
                var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
                BitmapSource image = decoder.Frames[0];
                var width = image.PixelWidth;
                var height = image.PixelHeight;
                if ((long)width * height > 24_000_000)
                    throw new IOException("Escolha uma imagem com até 24 megapixels.");

                BitmapEncoder encoder;
                if (Path.GetExtension(destination).Equals(".png", StringComparison.OrdinalIgnoreCase))
                    encoder = new PngBitmapEncoder();
                else
                {
                    image = OnWhite(image);
                    encoder = new JpegBitmapEncoder { QualityLevel = 92 };
                }
                encoder.Frames.Add(BitmapFrame.Create(image));
                using var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                encoder.Save(output);
            }
            File.Move(temporary, destination, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private static BitmapSource OnWhite(BitmapSource source)
    {
        var rectangle = new Rect(0, 0, source.PixelWidth, source.PixelHeight);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(System.Windows.Media.Brushes.White, null, rectangle);
            context.DrawImage(source, rectangle);
        }
        var bitmap = new RenderTargetBitmap(source.PixelWidth, source.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap;
    }
}
