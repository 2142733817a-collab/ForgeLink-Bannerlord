using System;
using System.IO;
using System.Collections.Generic;
using ForgeLink.Editor;
using ForgeLink.Protocol;
using TaleWorlds.Engine;
using Path = System.IO.Path;
using MatrixFrame = TaleWorlds.Library.MatrixFrame;
using Vec3 = TaleWorlds.Library.Vec3;

namespace ForgeLink.TerrainEditorTrial
{
    internal sealed partial class LanSurfaceTrial
    {
        private NavigationMeshData navResult;
        private readonly bool navigationProbe;
        private int navigationStep = 1, navigationPhase;
        private long navigationStart, navigationDue, nextNavigationLog;
        private bool sawLock, sawChange;
        private const int NavigationSteps = 5;

        // A quad and a triangle sharing one edge. Steps 2 and 5 retain all
        // counts but move a vertex and change a face ID. Step 3 deletes both.
        private static NavigationMeshData NavigationSample(int step)
        {
            if (step == 0 || step == 3) return NavigationMeshData.Empty();
            using (var buffer = new MemoryStream())
            using (var writer = new BinaryWriter(buffer))
            {
                writer.Write(NavigationMeshData.Magic);
                writer.Write(5);
                float x = step >= 4 ? 63 : 46;
                foreach (var v in new[] { new Vec3(x, 40, 29), new Vec3(x + 8, 40, 29), new Vec3(x + 8, 48, 29),
                    new Vec3(x, 48, 29), new Vec3(x + 12, 44, step == 2 || step == 5 ? 30.5f : 29f) })
                {
                    writer.Write(v.x); writer.Write(v.y); writer.Write(v.z);
                }
                writer.Write(6);
                void Edge(int a, int b)
                {
                    writer.Write(-1); writer.Write(a); writer.Write(b); writer.Write(-1L); writer.Write(0);
                }
                Edge(0, 1); Edge(1, 2); Edge(2, 3); Edge(3, 0); Edge(1, 4); Edge(4, 2);
                writer.Write(2);
                void Face(int[] indexes, int id)
                {
                    writer.Write(indexes.Length / 2);
                    foreach (int index in indexes) writer.Write(index);
                    writer.Write(2); writer.Write(0); writer.Write(id);
                    writer.Write(0f); writer.Write(-1); writer.Write((byte)0);
                }
                Face(new[] { 0, 1, 2, 3, 0, 1, 2, 3 }, 7 + step);
                Face(new[] { 1, 4, 2, 4, 5, 1 }, 3);
                writer.Write(32); writer.Write(new byte[256]);
                return NavigationMeshData.Parse(buffer.ToArray());
            }
        }
        private void VerifyNavigation(Scene scene, string tag, NavigationMeshData expectedMesh)
        {
            Guard(scene);
            var snapshot = NativePaintSurface.CaptureNavigation(scene);
            if (snapshot.Hash != expectedMesh.Hash || scene.GetNavMeshFaceCount() != expectedMesh.Faces)
                throw new InvalidDataException("Unexpected navigation at " + tag + ": " + snapshot.Hash + " expected " + expectedMesh.Hash);
            log("NAV " + tag + " faces=" + snapshot.Faces + " hash=" + snapshot.Hash);
        }
        private void EditNavigation(Scene scene, NavigationMeshData sample)
        {
            Guard(scene);
            // The actor uses the public Kit importer. A receiving editor only
            // observes its own scene, and never opens this test prefab.
            var directory = Path.Combine(root, "Modules", "ForgeLinkTerrainTrial", "NavMeshPrefabs");
            var file = Path.Combine(directory, "ft_nav_trial.bin");
            if (((File.GetAttributes(directory) | File.GetAttributes(file)) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Linked test navigation slot.");
            if (sample.Faces != 0)
                using (var stream = new BinaryWriter(new FileStream(file, FileMode.Truncate, FileAccess.Write, FileShare.None)))
                {
                    stream.Write(sample.Bytes.Length);
                    stream.Write(sample.Bytes);
                }
            scene.ClearNavMesh();
            if (sample.Faces != 0) scene.ImportNavigationMeshPrefabWithFrame("ft_nav_trial", MatrixFrame.Identity);
            VerifyNavigation(scene, "edit step=" + navigationStep, sample);
        }
        private bool ExchangeNavigation(Scene scene)
        {
            if (navigationStep > NavigationSteps) return true;
            Guard(scene);
            long now = time.ElapsedMilliseconds;
            if (navigationStart == 0) navigationStart = now;
            if (now - navigationStart > 40000)
                throw new TimeoutException("Navigation exchange step " + navigationStep + " timed out: " + Read<string>("NavigationProgress"));
            if (now >= nextNavigationLog)
            {
                nextNavigationLog = now + 4000;
                log("NAV wait step=" + navigationStep + " phase=" + navigationPhase + " status=" + Read<string>("NavigationProgress"));
            }
            var sync = session.GetField("navigation", Static).GetValue(null);
            if (sync == null) return false;
            var toolbar = (Dictionary<string, IntPtr>)Call("NativeToolbarGuard", "Resolve", Call("NativeMenu", "EditorWindow"),
                StaticValue<string>("NativeToolbarGuard", "LayoutPath"), true);
            IntPtr button = toolbar["navigation_mesh_mode_button"];
            IntPtr request = (IntPtr)Call("NativeToolbarGuard", "FindRequest", button);
            bool State(string name, IntPtr widget) => (bool)Call("NativeToolbarGuard", name, widget);
            bool visible = request != IntPtr.Zero && !State("Hidden", request);
            bool active = Read<bool>("NavigationEditing"), available = Read<bool>("NavigationAvailable");
            bool inTool = NativePaintSurface.IsNavigationToolActive();
            bool actor = SteamCheck || (navigationStep % 2 == 1) == SteamGuest;
            var sample = NavigationSample(navigationStep);
            if (actor)
            {
                if (navigationPhase == 0)
                {
                    if (!available) return false;
                    VerifyNavigation(scene, "before step=" + navigationStep, NavigationSample(navigationStep - 1));
                    if (navigationStep % 3 != 0 && visible && State("IsEnabled", request))
                    {
                        log("NAV request toolbar step=" + navigationStep);
                        Call("NativeToolbarGuard", "Click", request);
                    }
                    else
                    {
                        if (!Value<bool>(RoomModel, "CanToggleNavigation")) throw new Exception("Room request unavailable.");
                        log("NAV request panel step=" + navigationStep);
                        Execute(RoomModel, "ToggleNavigation");
                    }
                    navigationPhase = 1;
                    return false;
                }
                if (navigationPhase == 1)
                {
                    if (!active || !State("IsEnabled", button) || !inTool) return false;
                    if (visible || !Value<bool>(RoomModel, "CanToggleNavigation")) throw new Exception("Missing release control.");
                    EditNavigation(scene, sample);
                    navigationPhase = 2;
                    navigationDue = now + 2200;
                    return false;
                }
                if (navigationPhase == 2)
                {
                    if (!active || !inTool) throw new Exception("Lease lost before switching tools.");
                    if (now < navigationDue) return false;
                    if (navigationStep % 3 == 0) Execute(RoomModel, "ToggleNavigation");
                    else Call("NativeToolbarGuard", "Click", toolbar["select_mode_button"]);
                    log("NAV release step=" + navigationStep);
                    navigationPhase = 3;
                    return false;
                }
                if (active || inTool || Value<string>(sync, "LocalHash") != sample.Hash ||
                    Value<bool>(sync, "Owns")) return false;
            }
            else
            {
                if (active) throw new Exception("Listener entered editing mode.");
                if (Value<string>(sync, "Holder") != null)
                {
                    IntPtr action = (IntPtr)Call("NativeToolbarGuard", "DefaultAction", button);
                    if (!visible && !State("IsEnabled", button) && !inTool &&
                        (action == IntPtr.Zero || !State("IsActionEnabled", action)) && !Value<bool>(RoomModel, "CanToggleNavigation"))
                    {
                        if (!sawLock) log("NAV locked step=" + navigationStep + " toolbar=disabled panel=disabled");
                        sawLock = true;
                    }
                    else if (sawLock) throw new Exception("Listener unlocked before release.");
                    if (!sawChange && Value<string>(sync, "LocalHash") == sample.Hash)
                    {
                        VerifyNavigation(scene, "received step=" + navigationStep, sample);
                        sawChange = true;
                    }
                    return false;
                }
                if (!sawLock || !sawChange || !available) return false;
            }
            VerifyNavigation(scene, "handoff step=" + navigationStep, sample);
            sawLock = sawChange = false;
            navigationStep++;
            navigationPhase = 0;
            navigationStart = 0;
            if (navigationStep <= NavigationSteps) return false;
            navResult = sample;
            finish = now + 2300;
            log("NAV complete steps=" + NavigationSteps + " hash=" + navResult.Hash);
            return true;
        }
        private void LogNavigation(Scene scene, string tag)
        {
            int count = scene.GetNavMeshFaceCount();
            log("NAV " + tag + " count=" + count + " crc=" + scene.GetNavigationMeshCRC());
            var data = NativePaintSurface.CaptureNavigation(scene);
            log("NAV " + tag + " bytes=" + data.Bytes.Length + " hash=" + data.Hash);
            if ((tag == "saved" || tag == "reopened") && data.Hash != navResult.Hash)
                throw new InvalidDataException("Navigation changed on save or reopen.");
            for (int i = 0; i < Math.Min(count, 3); i++)
            {
                Vec3 point = Vec3.Zero;
                scene.GetNavMeshCenterPosition(i, ref point);
                log("NAV face=" + i + " id=" + scene.GetIdOfNavMeshFace(i) + " center=" + point +
                    " z=" + scene.GetNavMeshFaceFirstVertexZ(i));
            }
        }
        private void ProbeNavigation(Scene scene)
        {
            Guard(scene);
            if (role != "probe" || scene.GetNavMeshFaceCount() != 0) throw new InvalidOperationException("Expected blank navigation.");
            foreach (var module in new[] { "Native", "ForgeLinkTerrainTrial" })
            {
                var directory = Path.Combine(root, "Modules", module, "NavMeshPrefabs");
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("Linked test prefabs.");
            }
            LogNavigation(scene, "empty");
            var frame = MatrixFrame.Identity;
            frame.origin = new Vec3(30, 40, 29);
            scene.ImportNavigationMeshPrefabWithFrame("mangonel_a", frame);
            LogNavigation(scene, "one");
            frame.origin = new Vec3(100, 70, 30);
            scene.ImportNavigationMeshPrefabWithFrame("mangonel_a", frame);
            LogNavigation(scene, "two");
            if (scene.GetNavMeshFaceCount() != 2) throw new InvalidOperationException("Import failed.");
            var two = NativePaintSurface.CaptureNavigation(scene);
            scene.ClearNavMesh();
            LogNavigation(scene, "cleared");
            if (scene.GetNavMeshFaceCount() != 0) throw new InvalidOperationException("Clear failed.");
            scene.ImportNavigationMeshPrefabWithFrame("ft_nav_trial", MatrixFrame.Identity);
            LogNavigation(scene, "slot");
            var saved = Path.Combine(root, "Modules", "ForgeLinkTerrainTrial", "NavMeshPrefabs", "ft_nav_trial.bin");
            File.Copy(Path.Combine(root, "Modules", "Native", "NavMeshPrefabs", "siege_tower_5m_blocker_dnm.bin"), saved, true);
            scene.ClearNavMesh();
            scene.ImportNavigationMeshPrefabWithFrame("ft_nav_trial", frame);
            LogNavigation(scene, "reimport");
            navResult = NativePaintSurface.CaptureNavigation(scene);
            if (navResult.Faces != 5) throw new InvalidDataException("Test needs a known five-face reference.");
            File.WriteAllBytes(Path.Combine(root, "nav-expected.nmg"), navResult.Bytes);
            NativePaintSurface.ApplyNavigation(scene, navResult.Hash, two);
            LogNavigation(scene, "restored-two");
            var empty = NavigationMeshData.Empty();
            NativePaintSurface.ApplyNavigation(scene, two.Hash, empty);
            LogNavigation(scene, "deleted");
            NativePaintSurface.ApplyNavigation(scene, empty.Hash, navResult);
            LogNavigation(scene, "applied");
        }
    }
}
