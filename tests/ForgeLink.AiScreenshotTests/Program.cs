using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ForgeLink.Editor;

internal static class Program
{
    private static async Task Main()
    {
        string root = Path.Combine(Path.GetTempPath(), "ForgeLinkAiScreen_" + Guid.NewGuid().ToString("N"));
        try
        {
            bool rejected = false;
            TaleWorlds.Engine.Utilities.AlmostBlack = true;
            try { await AiScreenshot.CaptureAsync(root); } catch (InvalidDataException) { rejected = true; }
            if (!rejected) throw new Exception("A black frame with a small axis must not be presented as a useful view.");
            TaleWorlds.Engine.Utilities.AlmostBlack = false;
            var capture = await AiScreenshot.CaptureAsync(root);
            if (!File.Exists(capture.Path) || capture.Preview.Length < 4 || capture.Preview[0] != 0xff || capture.Preview[1] != 0xd8)
                throw new Exception("A visible frame must produce a saved PNG and JPEG preview.");
            var observed = await AiScreenshot.CapturePreviewAsync(root);
            if (!File.Exists(observed.Path) || Path.GetExtension(observed.Path) != ".jpg" ||
                !File.ReadAllBytes(observed.Path).SequenceEqual(observed.Preview))
                throw new Exception("Recorded frames must persist the bounded JPEG preview at their local path.");
            string generatedPath = Path.Combine(root, "independent.png");
            var pending = AiScreenshot.ReadGeneratedAsync(generatedPath);
            await Task.Delay(250);
            TaleWorlds.Engine.Utilities.TakeScreenshot(generatedPath);
            var independent = await pending;
            if (Path.GetExtension(independent.Path) != ".jpg" || !File.Exists(independent.Path) || File.Exists(generatedPath) ||
                !File.ReadAllBytes(independent.Path).SequenceEqual(independent.Preview))
                throw new Exception("An asynchronous render-target save must be read and stored as a compact JPEG.");
            Console.WriteLine("PASS: nearly black viewports are rejected and visible screenshots produce a JPEG preview");
        }
        finally
        {
            string full = Path.GetFullPath(root), parent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
            if (Directory.Exists(full) && string.Equals(Path.GetDirectoryName(full), parent, StringComparison.OrdinalIgnoreCase) &&
                Path.GetFileName(full).StartsWith("ForgeLinkAiScreen_", StringComparison.Ordinal)) Directory.Delete(full, true);
        }
    }
}
namespace TaleWorlds.Engine
{
    internal static class Utilities
    {
        public static bool AlmostBlack;
        public static void TakeScreenshot(string path)
        {
            using (var image = new Bitmap(640, 360))
            using (var graphics = Graphics.FromImage(image))
            {
                graphics.Clear(AlmostBlack ? Color.Black : Color.CornflowerBlue);
                graphics.FillRectangle(Brushes.White, 4, 344, 2, 10);
                image.Save(path, ImageFormat.Bmp);
            }
        }
    }
}
