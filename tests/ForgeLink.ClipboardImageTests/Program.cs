using System;
using System.Collections.Specialized;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;
using ForgeLink.Editor;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 1) return 2;
        string root = Path.GetFullPath(args[0]); Directory.CreateDirectory(root);
        try
        {
            using (var bitmap = new Bitmap(64, 48))
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(Color.CornflowerBlue);
                var imageData = new DataObject(); imageData.SetData(DataFormats.Bitmap, true, new Bitmap(bitmap));
                string pasted = AiClipboardImage.ReadData(imageData, root);
                if (!AiImages.DataUrl(pasted).StartsWith("data:image/png;base64,", StringComparison.Ordinal))
                    throw new InvalidOperationException("A clipboard bitmap was not saved as a usable PNG.");
                using (var restored = Image.FromFile(pasted))
                    if (restored.Width != 64 || restored.Height != 48) throw new InvalidOperationException("Pasted image dimensions changed.");

                var files = new StringCollection { pasted }; var fileData = new DataObject(); fileData.SetFileDropList(files);
                if (AiClipboardImage.ReadData(fileData, root) != pasted)
                    throw new InvalidOperationException("A copied image file did not resolve to its original path.");

                using (var stream = new MemoryStream())
                {
                    bitmap.Save(stream, ImageFormat.Png); stream.Position = 0;
                    var data = new DataObject(); data.SetData("PNG", false, stream);
                    string png = AiClipboardImage.ReadData(data, root);
                    if (!AiImages.DataUrl(png).StartsWith("data:image/png;base64,", StringComparison.Ordinal))
                        throw new InvalidOperationException("A PNG-only clipboard did not produce a usable image.");
                }
            }
            var textData = new DataObject(); textData.SetText("普通文字");
            if (AiClipboardImage.ReadData(textData, root) != null) throw new InvalidOperationException("Plain text was mistaken for an image.");
            using (var noisy = new Bitmap(512, 512))
            {
                var random = new Random(1234);
                for (int y = 0; y < noisy.Height; y++) for (int x = 0; x < noisy.Width; x++)
                    noisy.SetPixel(x, y, Color.FromArgb(random.Next(256), random.Next(256), random.Next(256)));
                string compressed = AiClipboardImage.SaveImage(noisy, root, 400000);
                if (!compressed.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || new FileInfo(compressed).Length > 400000 ||
                    !AiImages.DataUrl(compressed).StartsWith("data:image/jpeg;base64,", StringComparison.Ordinal))
                    throw new InvalidOperationException("An oversized PNG was not converted into a usable bounded JPEG.");
            }
            File.WriteAllText(Path.Combine(root, "result.txt"), "PASS: in-memory bitmap, PNG, image-file and text data; image encoding and JPEG fallback");
            return 0;
        }
        catch (Exception ex) { File.WriteAllText(Path.Combine(root, "error.txt"), ex.ToString()); return 1; }
    }
}
