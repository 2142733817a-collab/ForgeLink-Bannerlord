using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ForgeLink.Editor
{
    // Called only for a paste gesture in the focused chat input. Clipboard
    // decoding and image encoding run on a separate STA worker.
    internal static class AiClipboardImage
    {
        private const long MaxBytes = 10L * 1024 * 1024;
        private static readonly uint PngFormat = RegisterClipboardFormat("PNG");
        [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string format);
        [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();

        internal static uint Sequence => GetClipboardSequenceNumber();
        internal static bool HasCandidate => IsClipboardFormatAvailable(2) || IsClipboardFormatAvailable(8) ||
            IsClipboardFormatAvailable(17) || IsClipboardFormatAvailable(15) ||
            (PngFormat != 0 && IsClipboardFormatAvailable(PngFormat));

        internal static string ReadImage(string directory, uint sequence)
        {
            CheckSequence(sequence);
            var data = Clipboard.GetDataObject();
            CheckSequence(sequence);
            string result = ReadData(data, directory);
            CheckSequence(sequence);
            return result;
        }

        internal static string ReadData(IDataObject data, string directory)
        {
            if (data == null) return null;
            if (data.GetDataPresent(DataFormats.Bitmap, true))
            {
                using (var image = data.GetData(DataFormats.Bitmap, true) as Image)
                {
                    if (image != null) return SaveImage(image, directory);
                }
            }
            if (data.GetDataPresent("PNG", false))
            {
                object png = data.GetData("PNG", false);
                using (var stream = png is byte[] bytes ? new MemoryStream(bytes, false) : png as Stream)
                {
                    if (stream != null)
                    {
                        if (stream.CanSeek) stream.Position = 0;
                        using (var image = Image.FromStream(stream, false, true)) return SaveImage(image, directory);
                    }
                }
            }
            if (data.GetDataPresent(DataFormats.FileDrop, true))
            {
                var files = (data.GetData(DataFormats.FileDrop, true) as string[] ?? Array.Empty<string>()).Where(IsImageFile).ToArray();
                if (files.Length > 1) throw new InvalidDataException("一次只能粘贴一张图片，请选择其中一张。");
                if (files.Length == 1) { AiImages.DataUrl(files[0]); return files[0]; }
            }
            return null;
        }

        private static bool IsImageFile(string path)
        {
            string ext = Path.GetExtension(path ?? "").ToLowerInvariant();
            return ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".webp";
        }

        private static void CheckSequence(uint expected)
        {
            if (expected != 0 && Sequence != expected) throw new IOException("剪贴板内容已改变，请重新粘贴图片。");
        }

        internal static string SaveImage(Image image, string directory, long maxBytes = MaxBytes)
        {
            if (image == null || image.Width < 1 || image.Height < 1 || image.Width > 16384 || image.Height > 16384 ||
                (long)image.Width * image.Height > 64000000 || maxBytes < 1 || maxBytes > MaxBytes)
                throw new InvalidDataException("粘贴的图片尺寸过大或无效。");
            Directory.CreateDirectory(directory);
            string stem = Path.Combine(directory, "pasted-" + Guid.NewGuid().ToString("N"));
            string png = stem + ".png", jpg = stem + ".jpg", saved = null;
            try
            {
                image.Save(png, ImageFormat.Png);
                if (new FileInfo(png).Length <= maxBytes) { saved = png; return saved; }
                var codec = ImageCodecInfo.GetImageEncoders().FirstOrDefault(value => value.FormatID == ImageFormat.Jpeg.Guid);
                if (codec == null) throw new InvalidOperationException("JPEG 图片编码器不可用。");
                using (var bitmap = new Bitmap(image.Width, image.Height, PixelFormat.Format24bppRgb))
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.Clear(Color.White); graphics.DrawImage(image, 0, 0, image.Width, image.Height);
                    foreach (long quality in new[] { 90L, 75L, 60L })
                    {
                        using (var parameters = new EncoderParameters(1))
                        {
                            parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                            bitmap.Save(jpg, codec, parameters);
                        }
                        if (new FileInfo(jpg).Length <= maxBytes) { saved = jpg; return saved; }
                    }
                }
                throw new InvalidDataException("粘贴的图片超过 10 MB，请缩小图片后重试。");
            }
            finally
            {
                if (saved != png) TryDelete(png);
                if (saved != jpg) TryDelete(jpg);
            }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
