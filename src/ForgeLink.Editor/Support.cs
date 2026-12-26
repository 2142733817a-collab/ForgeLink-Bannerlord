using System;
using System.IO;
using System.Reflection;
using Newtonsoft.Json;
using TaleWorlds.Library;
using FilePath = System.IO.Path;

namespace ForgeLink.Editor
{
    internal sealed class Config
    {
        public string Host = "127.0.0.1";
        public int Port = 27183;
        public string Scene = "";
        public string Key = "";
        public static string DirectoryName
        {
            get
            {
                // A product integration trial may redirect its own logs only
                // when the executable and the explicit marker both belong to
                // the isolated runtime. Normal installations use Documents.
                string root = Environment.GetEnvironmentVariable("FORGELINK_TRIAL_ROOT");
                if (!string.IsNullOrWhiteSpace(root))
                {
                    try
                    {
                        root = FilePath.GetFullPath(root).TrimEnd(FilePath.DirectorySeparatorChar);
                        string name = FilePath.GetFileName(root);
                        string actual = FilePath.GetFullPath(AppDomain.CurrentDomain.BaseDirectory).TrimEnd(FilePath.DirectorySeparatorChar);
                        string expected = FilePath.GetFullPath(FilePath.Combine(root, "bin", "Win64_Shipping_wEditor"));
                        if (System.Text.RegularExpressions.Regex.IsMatch(name, "^trial-[0-9a-f]{32}$") &&
                            string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase) &&
                            File.Exists(FilePath.Combine(root, "paint-product-paired-trial")))
                            return FilePath.Combine(root, "isolated-logs");
                    }
                    catch (Exception) { }
                }
                return ProfileDirectory(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
            }
        }
        // Share one profile with an existing installation without moving or copying private files.
        internal static string ProfileDirectory(string documents)
        {
            var parent = FilePath.Combine(documents, "Mount and Blade II Bannerlord");
            var current = FilePath.Combine(parent, "ForgeTools");
            var previous = FilePath.Combine(parent, "ForgeLink");
            return !Directory.Exists(current) && Directory.Exists(previous) ? previous : current;
        }
        public static Config Load()
        {
            Directory.CreateDirectory(DirectoryName);
            var path = FilePath.Combine(DirectoryName, "room.json");
            if (!File.Exists(path))
            {
                File.WriteAllText(path, JsonConvert.SerializeObject(new Config(), Formatting.Indented));
                throw new InvalidOperationException("连接前请填写 " + path);
            }
            var config = JsonConvert.DeserializeObject<Config>(File.ReadAllText(path));
            if (config == null || string.IsNullOrWhiteSpace(config.Host) || config.Port < 1 || config.Port > 65535 ||
                string.IsNullOrWhiteSpace(config.Scene) || config.Key == null || config.Key.Length < 12)
                throw new InvalidOperationException("房间设置无效，请检查 " + path);
            return config;
        }
    }
    internal static class Log
    {
        private static readonly object FileLock = new object();
        public static void FileOnly(string value)
        {
            try { lock (FileLock) { Directory.CreateDirectory(Config.DirectoryName); File.AppendAllText(FilePath.Combine(Config.DirectoryName, "editor.log"), DateTime.Now.ToString("s") + " " + value + Environment.NewLine); } }
            catch { }
        }
        public static void Write(string value)
        {
            FileOnly(value);
            try { RoomUI.Status(value); } catch { }
        }
    }
    internal static class RemoteGizmo
    {
        // Debug primitives are ephemeral; they must never be saved as scene objects.
        private const int Segments = 32;
        private static readonly Action<Vec3, Vec3, uint, bool, float> Line = BindLine();
        private static readonly Action<MatrixFrame, float, float> Frame = BindFrame();
        private static readonly float[] Cosines = new float[Segments + 1];
        private static readonly float[] Sines = new float[Segments + 1];
        private static bool warned;

        static RemoteGizmo()
        {
            for (int i = 0; i <= Segments; i++)
            {
                double angle = 2 * Math.PI * i / Segments;
                Cosines[i] = (float)Math.Cos(angle);
                Sines[i] = (float)Math.Sin(angle);
            }
        }

        private static Action<Vec3, Vec3, uint, bool, float> BindLine()
        {
            try
            {
                MethodInfo method = typeof(TaleWorlds.Library.Debug).GetMethod("RenderDebugLine", BindingFlags.Public | BindingFlags.Static,
                    null, new[] { typeof(Vec3), typeof(Vec3), typeof(uint), typeof(bool), typeof(float) }, null);
                return method == null ? null : (Action<Vec3, Vec3, uint, bool, float>)Delegate.CreateDelegate(typeof(Action<Vec3, Vec3, uint, bool, float>), method);
            }
            catch (Exception) { return null; }
        }

        private static Action<MatrixFrame, float, float> BindFrame()
        {
            try
            {
                MethodInfo method = typeof(TaleWorlds.Library.Debug).GetMethod("RenderDebugFrame", BindingFlags.Public | BindingFlags.Static,
                    null, new[] { typeof(MatrixFrame), typeof(float), typeof(float) }, null);
                return method == null ? null : (Action<MatrixFrame, float, float>)Delegate.CreateDelegate(typeof(Action<MatrixFrame, float, float>), method);
            }
            catch (Exception) { return null; }
        }

        public static void Draw(MatrixFrame frame)
        {
            if (Line == null || Frame == null) { if (!warned) { warned = true; Log.Write("Remote gizmo drawing API unavailable"); } return; }
            try
            {
                Frame(frame, 1.5f, 0f);
                for (int axis = 0; axis < 3; axis++)
                {
                    uint color = axis == 0 ? 0xffff5555u : axis == 1 ? 0xff55ff55u : 0xff5588ffu;
                    for (int i = 0; i < Segments; i++)
                    {
                        var a = Circle(frame.origin, axis, i);
                        var b = Circle(frame.origin, axis, i + 1);
                        // RenderDebugLine takes a position and a direction, not
                        // two world-space endpoints. Passing b directly stretches
                        // the ring by the object's distance from world origin.
                        Line(a, b - a, color, false, 0f);
                    }
                }
            }
            catch (Exception e) { if (!warned) { warned = true; Log.Write("Remote gizmo rendering failed: " + e.Message); } }
        }
        internal static void DrawBox(AiBounds box)
        {
            if (Line == null) return;
            try
            {
                var corners = new Vec3[8];
                for (int i = 0; i < corners.Length; i++)
                {
                    box.Corner(i, out double x, out double y, out double z);
                    corners[i] = new Vec3((float)x, (float)y, (float)z);
                }
                int[] edges = { 0,1, 1,2, 2,3, 3,0, 4,5, 5,6, 6,7, 7,4, 0,4, 1,5, 2,6, 3,7 };
                for (int i = 0; i < edges.Length; i += 2)
                    Line(corners[edges[i]], corners[edges[i + 1]] - corners[edges[i]], 0xff55ddffu, false, 0f);
            }
            catch (Exception ex) { if (!warned) { warned = true; Log.Write("AI 范围边框显示失败：" + ex.Message); } }
        }
        private static Vec3 Circle(Vec3 p, int axis, int index)
        {
            float a = Cosines[index], b = Sines[index];
            return axis == 0 ? new Vec3(p.x, p.y + a, p.z + b) :
                axis == 1 ? new Vec3(p.x + a, p.y, p.z + b) : new Vec3(p.x + a, p.y + b, p.z);
        }
    }
}
