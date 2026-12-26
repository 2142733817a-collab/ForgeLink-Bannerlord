using System;
using System.IO;

namespace ForgeLink.TerrainScratchProbe
{
    internal static class ScratchLog
    {
        private static readonly string FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "Mount and Blade II Bannerlord", "ForgeLink", "terrain-scratch-probe.log");
        public static void Write(string message)
        {
            try { Directory.CreateDirectory(Path.GetDirectoryName(FileName)); File.AppendAllText(FileName, DateTime.Now.ToString("s") + " " + message + Environment.NewLine); }
            catch { }
        }
    }
}
