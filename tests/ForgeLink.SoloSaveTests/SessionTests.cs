using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;

namespace ForgeLink.Editor.SoloSave
{
    internal static partial class Program
    {
        private static string Document(string id, string value) =>
            "<scene name=\"" + id + "\"><terrain enabled=\"true\"/><entities><item name=\"" + value + "\"/></entities></scene>";

        static partial void RunCoreTests(string output)
        {
            string game = Path.Combine(output, "scene-" + Guid.NewGuid().ToString("N"));
            string data = Path.Combine(game, "Modules", "ForgeTools", "AutoSave");
            string path = Path.Combine(data, "Settings.xml");
            var defaults = Settings.Load(path);
            var legacy = Path.Combine(game, "Modules", "EditorChinese", "AutoSave", "Settings.xml");
            new Settings(true, 10, 3, true, true).Save(legacy);
            var imported = Settings.LoadOrMigrate(path, legacy);
            Assert(imported.Minutes == 10 && imported.Enabled && imported.Quiet && imported.Backup &&
                imported.IdleSeconds == 3 && File.Exists(path), "one-time migration of the 10 minute profile");
            new Settings(false, 21, 8, false, false).Save(path);
            var again = Settings.LoadOrMigrate(path, legacy);
            Assert(!again.Enabled && again.Minutes == 21 && !again.Backup && Settings.Load(legacy).Enabled,
                "migration does not overwrite personal changes or historical settings");
            Assert(SaveModes.Resolve(false,false,false,false,false,false,false)==SaveMode.Solo, "offline uses personal plan");
            Assert(SaveModes.Resolve(true,true,true,false,false,false,true)==SaveMode.RoomWaiting, "empty room waits");
            Assert(SaveModes.Resolve(true,true,true,true,false,false,true)==SaveMode.RoomHost && !again.Enabled,
                "confirmed host ignores disabled personal preference");
            Assert(SaveModes.Resolve(false,true,true,false,false,false,true)==SaveMode.Guest, "guest has no host timer");
            Assert(SaveModes.Resolve(false,false,false,false,true,false,false)==SaveMode.Transfer, "download replaces personal mode");
            Assert(SaveModes.Resolve(false,false,false,false,false,true,false)==SaveMode.Recovery, "reconnect keeps lock");
            Assert(SaveModes.Resolve(false,false,false,false,false,false,true)==SaveMode.Guest, "relay handshake keeps lock");
            Assert(defaults.Enabled && defaults.Backup && defaults.Quiet && defaults.Minutes == 10 && defaults.IdleSeconds == 3, "safe defaults");
            defaults.Save(path);
            new Settings(false, 23, 7, false, true).Save(path);
            Settings read = Settings.Load(path);
            Assert(!read.Enabled && read.Minutes == 23 && read.IdleSeconds == 7 && !read.Quiet && read.Backup, "settings persist across restarts");
            File.WriteAllText(path, "<AutoSave enabled=\"true\" minutes=\"0\" idleSeconds=\"3\" quiet=\"true\" backup=\"true\"/>");
            try { Settings.Load(path); throw new Exception("Accepted invalid interval"); }
            catch (ArgumentOutOfRangeException) { Assert(true, "zero-minute configuration rejected"); }
            const string raw = "$BASE/Modules/Maps/";
            const string map = "test_map";
            string module = Path.Combine(game, "Modules", "Maps");
            string scene = Path.Combine(module, "SceneObj", map), edit = Path.Combine(module, "SceneEditData", map);
            Directory.CreateDirectory(scene);
            Directory.CreateDirectory(edit);
            SceneFiles Target(string dir, string name) => SceneFiles.Resolve(game, data, dir, name, out _);
            Assert(Target(raw, map) == null && Target(raw, "__default_new_editor_scene_") == null, "new scene never auto-saved");
            File.WriteAllText(Path.Combine(scene, "scene.xscene"), Document(map, "initial"));
            File.WriteAllText(Path.Combine(scene, "terrain.bin"), "height");
            Assert(Target(raw, "../test_map") == null && Target(raw, "..") == null && Target(game, map) == null
                && Target("$BASE/Modules/Native", map) == null && Target(raw, "temp_mission_scene") == null, "unsafe destinations rejected");
            var files = Target(raw, map);
            Assert(files != null && files.ScenePath == Target(module, map).ScenePath, "editor and absolute module paths resolve identically");
            string temporary = Path.Combine(scene, ".forgelink-temporary");
            File.WriteAllText(temporary, "temporary test map");
            Assert(Target(raw, map) == null, "temporary room maps remain protected after disconnect");
            File.Delete(temporary);
            try { files.Prepare(files.Stamp(), true, CancellationToken.None); throw new Exception("Accepted missing terrain"); }
            catch (IOException) { Assert(true, "missing terrain edit data prevents save"); }
            File.WriteAllText(Path.Combine(edit, "terrain_ed.bin"), "editable");
            string flora = Path.Combine(scene, "flora.bin");
            File.WriteAllBytes(flora, new byte[] {70, 76, 82, 50, 0, 0, 0, 0});
            try { files.Prepare(files.Stamp(), false, CancellationToken.None); throw new Exception("Accepted uninitialized FLR2"); }
            catch (IOException) { Assert(true, "uninitialized FLR2 never overwrites a prior version"); }
            File.WriteAllBytes(flora, new byte[] {70, 76, 82, 50, 4, 0, 0, 0, 0, 0, 0, 0});
            string companion = Path.Combine(scene, "atmosphere.xml");
            File.WriteAllText(companion, "<atmosphere />");
            File.SetAttributes(companion, FileAttributes.ReadOnly);
            try
            {
                foreach (var makeZip in new[] { false, true })
                {
                    try
                    {
                        using (files.Prepare(files.Stamp(), makeZip, CancellationToken.None))
                            throw new Exception("Accepted read-only data");
                    }
                    catch (IOException e) when (e.Message.Contains("只读"))
                    {
                        Assert(!File.Exists(files.Backup), "read-only data blocks saving with backup " + (makeZip ? "on" : "off"));
                    }
                }
            }
            finally { File.SetAttributes(companion, FileAttributes.Normal); }
            var options = new Settings(true, 1, 3);
            var errors = new List<string>();
            int requests = 0;
            bool Write(bool quiet, out bool hidden)
            {
                hidden = quiet;
                ++requests;
                var time = File.GetLastWriteTimeUtc(files.ScenePath);
                File.WriteAllText(files.ScenePath, Document(map, "save" + requests));
                File.SetLastWriteTimeUtc(files.ScenePath, time.AddSeconds(1));
                return true;
            }
            AutoSaveSession Start(Settings settings) => new AutoSaveSession(files, settings, 0, 1, _ => { }, errors.Add);
            void Until(Action tick, Func<bool> done)
            {
                for (int i = 0; i < 600 && !done(); ++i) { tick(); Thread.Sleep(5); }
                if (!done()) throw new TimeoutException("Scene simulation: " + string.Join(" / ", errors));
            }
            using (var session = Start(options))
            {
                session.Tick(60000, 1, false, false, true, Write, true);
                Assert(requests == 0 && !File.Exists(files.Backup) && session.Status == "当前场景已就绪", "no activity does not churn files");
                session.Tick(60001, 1, true, true, true, Write, true);
                Until(() => session.Tick(62000, 1, false, true, true, Write, true), () => session.Status.StartsWith("等待操作"));
                session.Tick(64999, 1, false, false, true, Write, true);
                session.Tick(65000, 1, false, false, false, Write, true);
                Assert(requests == 0 && !File.Exists(files.Backup), "dragging, idle delay and save-disabled state postpone publication");
                session.Tick(65000, 1, false, false, true, Write, true, () => false);
                Assert(requests == 0 && !session.IsWriting && !File.Exists(files.Backup), "changed owner vetoes prepared backup and write");
                using (var lease = ForgeLink.Protocol.SceneWriteGate.TryEnter(module, map))
                {
                    session.Tick(65001, 1, false, false, true, Write, true);
                    Assert(requests == 0, "another scene writer blocks the save");
                }
                Until(() => session.Tick(65100, 1, false, false, true, Write, true), () => session.Status.StartsWith("上次自动保存"));
                Assert(requests == 1 && errors.Count == 0, "exactly one verified save after idle");
                using (var input = File.OpenRead(files.Backup))
                using (var zip = new ZipArchive(input, ZipArchiveMode.Read))
                using (var xml = new StreamReader(zip.GetEntry("SceneObj/test_map/scene.xscene").Open()))
                    Assert(xml.ReadToEnd() == Document(map, "initial") && zip.GetEntry("SceneEditData/test_map/terrain_ed.bin") != null,
                        "backup has previous document and editable terrain");
                session.Tick(66000, 2, false, false, true, Write, true);
                session.Tick(125099, 2, false, false, true, Write, true);
                Assert(requests == 1, "full interval applies after saving");
                Until(() => session.Tick(126000, 2, false, false, true, Write, true), () => requests == 2);
                Until(() => session.Tick(126001, 2, false, false, true, Write, true), () => session.Status.StartsWith("上次自动保存"));
                Assert(Directory.GetFiles(Path.GetDirectoryName(files.Backup)).Length == 1, "atomic single-version backup rotation");
            }

            using (var disabled = Start(new Settings(false, 1)))
                disabled.Tick(120000, 50, true, false, true, Write, true);
            using (var changed = Start(options))
            {
                changed.Tick(59999, 1, true, false, true, Write, true);
                changed.Tick(60000, 1, false, true, true, Write, true);
                Until(() => changed.Tick(60010, 1, false, true, true, Write, true), () => changed.Status.StartsWith("等待操作"));
                File.SetLastWriteTimeUtc(files.ScenePath, DateTime.UtcNow.AddSeconds(40));
                changed.Tick(65000, 1, false, false, true, Write, true);
                Assert(changed.Status.Contains("重新计时") && !changed.HasPendingEdits && requests == 2, "manual write cancels pending save and resets timer");
            }
            using (var quickEdit = Start(options))
            {
                File.SetLastWriteTimeUtc(files.ScenePath, DateTime.UtcNow.AddSeconds(-1));
                quickEdit.Tick(900, 1, true, false, true, Write, true);
                quickEdit.Tick(1500, 1, false, false, true, Write, true);
                Assert(quickEdit.HasPendingEdits && !quickEdit.NeedsSaveCheck(61499) && quickEdit.NeedsSaveCheck(61500),
                    "new edit directly after manual save survives the next file poll");
            }
            var switched = Start(options);
            switched.Tick(61000, 2, false, true, true, Write, true);
            switched.Dispose();
            switched.Tick(1000000, 4, false, false, true, Write, true);
            Assert(requests == 2, "disabled and disposed sessions cannot save");
            var archiveTime = File.GetLastWriteTimeUtc(files.Backup);
            using (var changedTerrain = Start(options))
            {
                changedTerrain.Tick(1000, 2, false, false, true, Write, false);
                Until(() => changedTerrain.Tick(63000, 2, false, false, true, Write, false),
                    () => changedTerrain.Status.Contains("地形已创建"));
                Assert(requests == 2 && File.GetLastWriteTimeUtc(files.Backup) == archiveTime,
                    "terrain creation or removal requires a manual save first");
                errors.Clear();
            }
            using (var direct = Start(new Settings(true, 1, 1, false, false)))
            {
                bool Normal(bool quiet, out bool hidden)
                {
                    if (quiet) throw new Exception("Unexpected quiet mode");
                    return Write(quiet, out hidden);
                }
                direct.Tick(5000, 1, true, false, false, Normal, true);
                Assert(direct.HasPendingEdits && !direct.NeedsSaveCheck(59999) && direct.NeedsSaveCheck(60000),
                    "editing an existing object schedules a save without needing a count change");
                Until(() => direct.Tick(60000, 1, false, false, direct.NeedsSaveCheck(60000), Normal, true),
                    () => direct.Status.StartsWith("上次自动保存"));
                Assert(requests == 3 && File.GetLastWriteTimeUtc(files.Backup) == archiveTime,
                    "normal progress without backups leaves existing ZIP untouched");
            }
            using (var invalid = Start(options))
            {
                bool Broken(bool quiet, out bool hidden)
                {
                    hidden = true; ++requests;
                    File.WriteAllText(files.ScenePath, "<scene name=\"test_map\"><broken>");
                    return true;
                }
                invalid.Tick(3000, 2, false, false, true, Broken, true);
                Until(() => invalid.Tick(65000, 2, false, false, true, Broken, true), () => errors.Count > 0);
                invalid.Tick(132000, 3, false, false, true, Broken, true);
                Assert(requests == 4 && invalid.Status.Contains("未确认"), "unverified writes protect the last good backup");
            }
        }
    }
}

