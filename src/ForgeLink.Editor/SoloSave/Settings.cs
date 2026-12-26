using System;
using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace ForgeLink.Editor.SoloSave
{
    internal sealed class Settings
    {
        internal const int MaxMinutes = 120, MaxIdle = 120;
        internal bool Enabled { get; }
        internal int Minutes { get; }
        internal int IdleSeconds { get; }
        internal bool Quiet { get; }
        internal bool Backup { get; }

        internal Settings(bool enabled = true, int minutes = 10, int idleSeconds = 3, bool quiet = true, bool backup = true)
        {
            if (minutes < 1 || minutes > MaxMinutes || idleSeconds < 1 || idleSeconds > MaxIdle)
                throw new ArgumentOutOfRangeException("保存时间");
            Enabled = enabled;
            Minutes = minutes;
            IdleSeconds = idleSeconds;
            Quiet = quiet;
            Backup = backup;
        }

        internal static Settings Load(string path)
        {
            if (!File.Exists(path)) return new Settings();
            using (var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 16384 }))
            {
                var root = XElement.Load(reader);
                if (root.Name != "AutoSave") throw new InvalidDataException("配置格式错误");
                return new Settings((bool)root.Attribute("enabled"), (int)root.Attribute("minutes"),
                    (int)root.Attribute("idleSeconds"), (bool)root.Attribute("quiet"), (bool)root.Attribute("backup"));
            }
        }

        internal static Settings LoadOrMigrate(string path, string previous)
        {
            if (File.Exists(path)) return Load(path);
            if (!File.Exists(previous)) return new Settings();
            // Only the validated preferences belong to the new module. Do not
            // carry someone else's maps, logs or backup archive into a release.
            Settings imported = Load(previous);
            imported.Save(path, false);
            return Load(path);
        }

        internal void Save(string path, bool replace = true)
        {
            var directory = Directory.CreateDirectory(Path.GetDirectoryName(path));
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0 ||
                File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("设置目录或文件是链接，未写入");
            var xml = new XElement("AutoSave", new XAttribute("enabled", Enabled), new XAttribute("minutes", Minutes),
                new XAttribute("idleSeconds", IdleSeconds), new XAttribute("quiet", Quiet), new XAttribute("backup", Backup));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                xml.Save(temp);
                if (!File.Exists(path)) File.Move(temp, path);
                else if (replace) File.Replace(temp, path, null);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
