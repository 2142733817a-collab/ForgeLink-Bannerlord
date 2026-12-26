using System;
using System.IO;
using System.Linq;
using ForgeLink.Protocol;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;

namespace ForgeLink.Editor
{
    internal static partial class Program
    {
        private static void VerifyMissionCycle()
        {
            Init(On, 1);
            const string temp = PrtScenePath.Preview;
            string token = Guid.NewGuid().ToString("B"), root = Path.GetDirectoryName(module);
            string native = Path.Combine(root, "Native"), preview = Path.Combine(native, "SceneObj", temp);
            Directory.CreateDirectory(preview);
            string previewXml = Path.Combine(preview, "scene.xscene");
            string body = On.Replace("下雪的村庄\"", scene + "\" unique_token=\"" + token + "\"");
            string copy = body.Replace(scene, temp);
            File.WriteAllText(xml, body);
            File.WriteAllText(previewXml, copy);
            Utilities.Indexed = "../../Modules/Lab/SceneObj/" + scene + "/scene.xscene";
            Utilities.Preview = "$BASE/Modules/Native/SceneObj/temp_mission_scene/scene.xscene";
            var legacy = MBEditor._editorScene = new Scene { Name = scene, Module = "$BASE/Modules/Lab/" };
            var map = PrtScenePath.Require(PrtScenePath.Visible());
            Check(map.Is(module, scene) && map.Token() == Guid.Parse(token), "Failed to bind first map");
            foreach (var path in new[] { "$BASE/Modules/Lab/", module, "Modules/Lab", @"..\..\Modules\Lab", xml, folder })
                Check(PrtScenePath.Direct(scene, path)?.Is(module, scene) == true, "Unsupported map path " + path);
            foreach (string invalid in new[] { temp, "_", "", ".", "..", "../Lab", "wrong:name", "__default_new_editor_scene_" })
                Check(PrtScenePath.Direct(invalid, module) == null, "Invalid scene accepted " + invalid);
            Check(PrtScenePath.Direct(temp, native) == null && PrtScenePath.FromIndex(scene, previewXml) == null,
                "Baking directly to the mission copy was allowed");
            PrtMissionLighting.Remember(map);
            var livePrt = Path.Combine(preview, "prt_data.bin");
            bool Prepared(string requested = temp, bool replay = false)
            {
                PrtMissionLighting.Prepare(requested, replay);
                bool ready = File.Exists(livePrt);
                if (ready) Check(File.ReadAllBytes(livePrt).SequenceEqual(File.ReadAllBytes(prt)), "Mission using a different PRT");
                PrtMissionLighting.Release();
                Check(!File.Exists(livePrt), "Failed to remove the temporary PRT");
                return ready;
            }
            Check(Prepared() && !Prepared(temp, true) && !Prepared("elsewhere"),
                "Editor mission selection or replay isolation failed");
            using (SceneWriteGate.TryEnter(module, scene))
                Check(!Prepared(), "Reused light while map was being saved");
            using (SceneWriteGate.TryEnter(native, temp))
                Check(!Prepared(), "Overlapped with another editor mission");
            File.WriteAllBytes(livePrt, Data(2));
            PrtMissionLighting.Prepare(temp, false);
            PrtMissionLighting.Release();
            Check(File.ReadAllBytes(livePrt).SequenceEqual(Data(2)), "Overwrote existing mission data");
            File.Delete(livePrt);
            PrtMissionLighting.Prepare(temp, false);
            File.WriteAllBytes(livePrt, Data(3));
            PrtMissionLighting.Release();
            Check(File.ReadAllBytes(livePrt).SequenceEqual(Data(3)), "Deleted another writer's lighting");
            File.Delete(livePrt);
            File.WriteAllText(previewXml, copy.Replace(token, Guid.NewGuid().ToString("B")));
            Check(!Prepared(), "Wrong scene token");
            File.WriteAllText(previewXml, copy.Replace("箱子", "新箱子"));
            Check(Prepared() && File.ReadAllText(previewXml) == copy.Replace("箱子", "新箱子"), "Discarded unsaved mission geometry");
            File.WriteAllText(previewXml, copy.Replace("value=\"true\"", "value=\"false\""));
            Check(!Prepared(), "Preview GI disabled");
            File.WriteAllText(previewXml, copy);
            var index = Utilities.Indexed;
            var other = Path.Combine(root, "Other", "SceneObj", scene);
            Directory.CreateDirectory(other);
            File.WriteAllText(Path.Combine(other, "scene.xscene"), body);
            Utilities.Indexed = other;
            Check(!Prepared(), "Switched to another module with the same scene name");
            legacy.Module = "$BASE/Modules/Native/";
            var view = MBEditor.View.Current = new Scene { Name = scene, Module = "$BASE/Modules/Lab/", Pointer = (UIntPtr)8 };
            bool denied = false;
            try { PrtScenePath.Require(PrtScenePath.Visible()); } catch (InvalidOperationException) { denied = true; }
            Check(denied, "Divergent view/index accepted");
            Utilities.Indexed = index;
            MBEditor.Playing = true;
            Check(PrtScenePath.Visible() == null, "Mission was editable");
            MBEditor.Playing = false;
            Check(PrtScenePath.Visible() == view && PrtScenePath.Require(view).Is(module, scene), "Stale Native editor object won over actual viewport");
            Check(!PrtReload.CanApplyBake(true, false, null) && !PrtReload.CanApplyBake(true, true, null) &&
                !PrtReload.CanApplyBake(false, true, PrtFiles.Digest(Data(1))), "Manual/undo reload skipped its confirmation");
            int saves = 0, opens = 0;
            MBTestRun.Save = () => {
                var before = File.GetLastWriteTimeUtc(xml);
                File.WriteAllText(xml, body);
                File.SetLastWriteTimeUtc(xml, before.AddSeconds(4));
                ++saves;
                return true;
            };
            MBTestRun.Open = () => { ++opens; view.Pointer = (UIntPtr)(8 + opens); return true; };
            PrtFiles previous = null;
            foreach (byte light in new byte[] { 2, 3, 3, 4 })
            {
                var job = WithProbes(light);
                Commit(job);
                if (job.Changed) previous = job;
                VerifySingleUndo(previous);
                Check(PrtReload.CanApplyBake(true, true, job.NewHash), "Fresh or cached result required extra confirmation");
                PrtReload.Apply(module, scene, view.Pointer, true, job.NewHash, () => false);
                Check(saves == opens && Prepared(), "Unable to enter a second mission");
                Check(File.ReadAllBytes(prt).SequenceEqual(Data(light)) && IsLocal(light), "Wrong current lighting after apply");
            }
            Check(saves == 4 && opens == 4, "Save/reopen was repeated or skipped");
            Undo();
            Check(File.ReadAllBytes(prt).SequenceEqual(Data(3)) && IsLocal(3), "Undo didn't restore previous lighting and probes");
            Check(!PrtFiles.CanUndo(previous.History), "Second undo unexpectedly available");
            File.WriteAllText(xml, body.Replace("value=\"true\"", "value=\"false\""));
            Check(!Prepared(), "Disabled map still applied");
            File.WriteAllText(xml, body);
            File.WriteAllBytes(prt, new byte[] { 0, 1, 2 });
            Check(!Prepared(), "Damaged lighting accepted");
            Check(File.ReadAllText(previewXml) == copy && Directory.GetFiles(preview).Length == 1, "Native preview modified");
            PrtMissionLighting.Remember(null);
            MBEditor.View.Current = null;
        }
    }
}
