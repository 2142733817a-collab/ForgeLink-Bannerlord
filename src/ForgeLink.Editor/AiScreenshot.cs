using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TaleWorlds.Engine;
using Path = System.IO.Path;

namespace ForgeLink.Editor
{
    internal sealed class AiCapture
    {
        public string Path;
        public byte[] Preview;
        public string Description;
    }

    internal static class AiScreenshot
    {
        // The renderer writes after the editor tick, so only the request is
        // made on the GUI thread. Decoding and resizing happen in the worker.
        public static Task<AiCapture> CaptureAsync(string root) => CaptureCoreAsync(root, false);
        public static Task<AiCapture> CapturePreviewAsync(string root) => CaptureCoreAsync(root, true);

        // A render-target save is queued by the engine and can finish after
        // SaveToFile returns. Decode only after the file is readable.
        internal static Task<AiCapture> ReadGeneratedAsync(string path)
        {
            return Task.Run(async () => {
                DateTime deadline = DateTime.UtcNow.AddSeconds(15);
                while (DateTime.UtcNow < deadline)
                {
                    try
                    {
                        byte[] preview;
                        using (var image = Image.FromFile(path))
                        {
                            if (image.Width < 1 || image.Height < 1 || image.Width > 16384 || image.Height > 16384)
                                throw new InvalidDataException("独立观察图片尺寸无效。");
                            preview = MakePreview(image);
                        }
                        string output = Path.ChangeExtension(path, ".jpg");
                        File.WriteAllBytes(output, preview);
                        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                        return new AiCapture { Path = output, Preview = preview };
                    }
                    catch (Exception ex) when ((ex is IOException && !(ex is InvalidDataException)) || ex is OutOfMemoryException || ex is ArgumentException || ex is System.Runtime.InteropServices.ExternalException)
                    { await Task.Delay(200).ConfigureAwait(false); }
                }
                throw new IOException("独立观察图片未能生成。");
            });
        }

        private static Task<AiCapture> CaptureCoreAsync(string root, bool previewOnly)
        {
            Directory.CreateDirectory(root);
            string bmp = Path.Combine(root, "view-" + Guid.NewGuid().ToString("N") + ".bmp");
            Utilities.TakeScreenshot(bmp);
            return Task.Run(async () => {
                DateTime deadline = DateTime.UtcNow.AddSeconds(15);
                try
                {
                    while (DateTime.UtcNow < deadline)
                    {
                        try
                        {
                            using (var image = Image.FromFile(bmp))
                            {
                                if (image.Width < 1 || image.Height < 1 || image.Width > 16384 || image.Height > 16384)
                                    throw new InvalidDataException("编辑器截图尺寸无效。");
                                byte[] preview = MakePreview(image);
                                string output = Path.ChangeExtension(bmp, previewOnly ? ".jpg" : ".png");
                                if (previewOnly) File.WriteAllBytes(output, preview);
                                else image.Save(output, ImageFormat.Png);
                                return new AiCapture { Path = output, Preview = preview };
                            }
                        }
                        catch (Exception ex) when ((ex is IOException && !(ex is InvalidDataException)) || ex is OutOfMemoryException || ex is ArgumentException || ex is System.Runtime.InteropServices.ExternalException)
                        { await Task.Delay(200).ConfigureAwait(false); }
                    }
                    throw new IOException("编辑器未生成可读取的截图，请确认视口正在渲染。");
                }
                finally { try { if (File.Exists(bmp)) File.Delete(bmp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            });
        }

        private static byte[] MakePreview(Image image)
        {
            // Hidden or occluded editor viewports can return a black frame
            // with only the axis marker. Do not present it as scene evidence.
            using (var sample = new Bitmap(64, 64))
            using (var graphics = Graphics.FromImage(sample))
            {
                graphics.DrawImage(image, 0, 0, 64, 64);
                int visible = 0;
                for (int y = 0; y < 64; y++) for (int x = 0; x < 64; x++)
                {
                    var color = sample.GetPixel(x, y);
                    if (Math.Max(color.R, Math.Max(color.G, color.B)) > 16) visible++;
                }
                if (visible < 8) throw new InvalidDataException("视口截图几乎全黑，无法可靠观察场景；请让视口显示画面或调整亮度后重试。");
            }
            var codec = ImageCodecInfo.GetImageEncoders().FirstOrDefault(value => value.FormatID == ImageFormat.Jpeg.Guid);
            if (codec == null) throw new InvalidOperationException("JPEG 图片编码器不可用。");
            foreach (int maximum in new[] { 1280, 960, 720 })
            {
                double scale = Math.Min(1, (double)maximum / Math.Max(image.Width, image.Height));
                using (var bitmap = new Bitmap(Math.Max(1, (int)Math.Round(image.Width * scale)), Math.Max(1, (int)Math.Round(image.Height * scale))))
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.DrawImage(image, 0, 0, bitmap.Width, bitmap.Height);
                    using (var settings = new EncoderParameters(1))
                    using (var buffer = new MemoryStream())
                    {
                        settings.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 75L);
                        bitmap.Save(buffer, codec, settings);
                        if (buffer.Length <= 512 * 1024) return buffer.ToArray();
                    }
                }
            }
            throw new InvalidDataException("截图预览过大，无法发送。");
        }
    }
}
