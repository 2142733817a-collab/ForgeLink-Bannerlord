using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using TaleWorlds.Engine;
using Path = System.IO.Path;

namespace ForgeLink.TerrainEditorTrial
{
    // Test-only integration driver. The installed RoomViewModel, HostedRoom, SteamRelay,
    // MapBootstrap, Session and DepartureCheckpoint execute in the actual editors.
    // The only shared input outside Steam is the same one-time room code a user pastes.
    internal sealed partial class LanSurfaceTrial
    {
        internal bool SteamRoom { get; }
        internal bool SteamCheck { get; }
        internal bool SteamGuest => role == "guest";
        internal bool SteamDone { get; private set; }
        private string downloaded;
        private bool steamConnected, disconnectRequested, steamLive, observedDeparture, listenReported;
        private long steamStart, phaseTime, disconnectStarted;
        private int steamStep;
        private string Invite => Path.Combine(root, "steam.invite");
        private Type ProductType(string name) => product.GetType("ForgeLink.Editor." + name, true);
        private T StaticValue<T>(string type, string name) => (T)ProductType(type).GetProperty(name, Static).GetValue(null);
        private object RoomModel => ProductType("RoomUI").GetField("model", Static).GetValue(null);
        private const BindingFlags Member = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static T Value<T>(object item, string name) => (T)item.GetType().GetProperty(name, Member).GetValue(item);
        private static void Execute(object model, string action) => model.GetType().GetMethod(action, Member).Invoke(model, null);
        private string Status()
        {
            var model = RoomModel;
            var status = model == null ? "No room model" : Value<string>(model, "Status") ?? "";
            return Regex.Replace(status, @"FL4-\S+|\b[0-9]{16,20}\b", "[private]");
        }
        private void CloseSteamHost()
        {
            Call("Session", "Stop", "Isolated Steam terrain verification finished");
            Call("HostedRoom", "Stop");
            Call("SteamRelay", "Stop");
            Call("NativeToolbarGuard", "Release");
            if (Read<bool>("IsActive") || StaticValue<bool>("SteamRelay", "Active") || StaticValue<bool>("HostedRoom", "IsRunning"))
                throw new InvalidOperationException("Test room did not close.");
            if (File.Exists(Invite)) File.Delete(Invite);
            SteamDone = true;
        }
        private bool StartOwner(object model, Scene scene)
        {
            Guard(scene);
            if (steamStep == 0)
            {
                Execute(model, "ExecuteHost");
                if (!StaticValue<bool>("HostedRoom", "IsRunning"))
                    throw new InvalidOperationException("Steam host start failed: " + Status());
                log("STEAM ExecuteHost accepted in installed editor");
                steamStep = 1; steamStart = time.ElapsedMilliseconds;
                return false;
            }
            if (!StaticValue<bool>("HostedRoom", "IsRunning"))
                throw new InvalidOperationException("Hosted room stopped: " + Status());
            if (!Read<bool>("IsReady") || !Read<bool>("HeightReady") || !Read<bool>("PaintReady") ||
                !StaticValue<bool>("SteamRelay", "Active"))
            {
                if (time.ElapsedMilliseconds - steamStart > 30000)
                    throw new InvalidOperationException("Steam listener or terrain initialization timeout: " + Status());
                return false;
            }
            if (SteamCheck)
            {
                if (navigationProbe && !ExchangeNavigation(scene)) return false;
                CloseSteamHost();
                return true;
            }
            if (!listenReported)
            {
                listenReported = true;
                log("STEAM listener active, owner session and both terrain channels ready");
                var code = Value<string>(model, "RoomCode");
                Call("SteamRoomCode", "Parse", code);
                using (var file = new FileStream(Invite + ".part", FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var bytes = Encoding.ASCII.GetBytes(code);
                    file.Write(bytes, 0, bytes.Length);
                }
                File.Move(Invite + ".part", Invite);
            }
            return Read<bool>("HasJoinedGuests") && StaticValue<bool>("SteamRelay", "HasHostPeers");
        }
        private bool StartGuest(object model, Scene scene)
        {
            if (steamStep == 0)
            {
                Guard(scene);
                var invite = new FileInfo(Invite);
                if (!invite.Exists) return false;
                if (invite.Length < 40 || invite.Length > 128 || (invite.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Unexpected one-time invitation file.");
                var code = File.ReadAllText(Invite, Encoding.ASCII);
                File.Delete(Invite);
                Call("SteamRoomCode", "Parse", code);
                model.GetType().GetProperty("RoomCode", Member).SetValue(model, code);
                Execute(model, "ExecuteJoin");
                if (!StaticValue<bool>("MapBootstrap", "Busy")) throw new InvalidOperationException("Steam join failed: " + Status());
                steamStep = 1; steamStart = time.ElapsedMilliseconds;
                log("STEAM ExecuteJoin accepted, waiting for actual map transfer");
                return false;
            }
            if (steamStep == 1)
            {
                Guard(scene);
                if (!StaticValue<bool>("MapBootstrap", "CanOpenDownloaded"))
                {
                    if (!StaticValue<bool>("MapBootstrap", "Busy")) throw new InvalidOperationException("Steam map download failed: " + Status());
                    return false;
                }
                var map = ProductType("MapBootstrap").GetField("published", Static).GetValue(null);
                string local = (string)map.GetType().GetField("LocalScene").GetValue(map);
                if ((string)map.GetType().GetField("RoomScene").GetValue(map) != Name ||
                    !Regex.IsMatch(local, @"\Aforgelink_[a-f0-9]{32}\z"))
                    throw new InvalidDataException("Downloaded map does not identify the isolated room.");
                string module = Path.Combine(root, "Modules", "ForgeTools");
                string file = Path.Combine(module, "SceneObj", local, "scene.xscene");
                if (!string.Equals(Path.GetFullPath((string)map.GetType().GetField("SceneFile").GetValue(map)), file, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Downloaded map is outside the temporary module.");
                foreach (var dir in new[] { module, Path.GetDirectoryName(file), Path.Combine(module, "SceneEditData", local) })
                    if (!Directory.Exists(dir) || (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException("Downloaded map directory is missing or linked.");
                using (var input = File.OpenRead(file))
                    if (ForgeLink.Protocol.TerrainPaintSchema.Fingerprint(input) != schema)
                        throw new InvalidDataException("Downloaded layer definitions differ from the generated fixture.");
                var bin = Path.Combine(module, "SceneEditData", local, "terrain_ed.bin");
                using (var input = File.OpenRead(bin))
                    if (ForgeLink.Protocol.TerrainPaintSaved.Read(input, originalHeight).Fingerprint() != originalHeight.Fingerprint())
                        throw new InvalidDataException("Downloaded height baseline differs.");
                using (var input = File.OpenRead(bin))
                    if (ForgeLink.Protocol.TerrainPaintSaved.Read(input, initial).Fingerprint() != initial.Fingerprint())
                        throw new InvalidDataException("Downloaded material baseline differs.");
                if (!File.ReadAllBytes(Path.Combine(module, "SceneObj", local, "flora.bin")).SequenceEqual(flora))
                    throw new InvalidDataException("Downloaded vegetation differs from the test fixture.");
                log("STEAM download verified, height, materials and flora match");
                Execute(model, "ExecuteOpenDownloaded");
                if (StaticValue<bool>("MapBootstrap", "CanOpenDownloaded") && !(bool)Call("MapBootstrap", "RegisteredPathMatches", map))
                {
                    // Only in this isolated trial, register the just-verified synthetic
                    // map if this Kit normally needs a restart to discover new names.
                    Utilities.PairSceneNameToModuleName(local, "ForgeTools");
                    log("STEAM test registered verified temporary map for indexing");
                    Execute(model, "ExecuteOpenDownloaded");
                }
                if (!StaticValue<bool>("MapBootstrap", "Busy"))
                    throw new InvalidOperationException("Could not open received map: " + Status());
                downloaded = local;
                steamStep = 2;
                return false;
            }
            if (!Read<bool>("IsReady"))
            {
                if (!StaticValue<bool>("MapBootstrap", "Busy") && !Read<bool>("IsActive"))
                    throw new InvalidOperationException("Steam map join did not finish: " + Status());
                return false;
            }
            Guard(scene);
            if (!StaticValue<bool>("SteamRelay", "Active") || StaticValue<ulong>("SteamRelay", "GuestHostId") == 0)
                throw new InvalidOperationException("Guest does not have a live Steam host.");
            if (!Read<bool>("HeightReady") || !Read<bool>("PaintReady")) return false;
            CheckTerrain(scene, originalHeight, "downloaded");
            if (ForgeLink.Editor.NativePaintSurface.Capture(scene, schema).Fingerprint() != initial.Fingerprint())
                throw new InvalidDataException("Opened map differs from downloaded paint baseline.");
            return true;
        }
        private bool SteamTick(Scene scene)
        {
            if (!steamConnected)
            {
                var model = RoomModel;
                if (model == null) return false;
                if (time.ElapsedMilliseconds >= phaseTime)
                {
                    phaseTime = time.ElapsedMilliseconds + 6000;
                    log("STEAM waiting step=" + steamStep + " elapsed=" + time.ElapsedMilliseconds +
                        " active=" + StaticValue<bool>("SteamRelay", "Active") + " session=" + Read<bool>("IsReady"));
                }
                if (!(SteamGuest ? StartGuest(model, scene) : StartOwner(model, scene))) return false;
                if (SteamDone) return true;
                steamConnected = true; phase = 3;
                log("STEAM " + role + " joined real room in " + (time.ElapsedMilliseconds - steamStart) + " ms");
            }
            if (!disconnectRequested && (!Read<bool>("IsReady") || !StaticValue<bool>("SteamRelay", "Active")))
                throw new InvalidOperationException("Steam channel closed during brushes: " + Status());
            if (!SteamGuest && finish == 0 && !Read<bool>("HasJoinedGuests"))
                throw new InvalidOperationException("Guest left before the height sequence was complete.");
            return true;
        }
        private bool FinishSteamTrial(Scene scene)
        {
            if (!steamLive)
            {
                if (Read<int>("HeightCompletedRounds") == 0 || Read<int>("PaintCompletedRounds") == 0)
                    throw new InvalidOperationException("Both streams must have completed remote rounds.");
                var final = ForgeLink.Editor.NativePaintSurface.Capture(scene, schema);
                if (Enumerable.Range(0, 4).Any(i => Count(final, i) == 0))
                    throw new InvalidDataException("No material data in one of the nodes.");
                expected = final.Fingerprint();
                log("LAN live=" + expected);
                CheckTerrain(scene, referenceHeight, "live");
                string network = StaticValue<string>("SteamRelay", "NetworkStatus") ?? "";
                log("STEAM rounds height=" + Read<int>("HeightCompletedRounds") + " paint=" + Read<int>("PaintCompletedRounds") +
                    " latency=" + Regex.Match(network, @"\d+ ms").Value);
                steamLive = true;
            }
            if (navigationProbe && !ExchangeNavigation(scene)) return false;
            if (SteamGuest)
            {
                if (time.ElapsedMilliseconds < finish) return false;
                var model = RoomModel;
                if (!disconnectRequested)
                {
                    Execute(model, "ExecuteDisconnect");
                    if (!Value<bool>(model, "DisconnectPending")) throw new InvalidOperationException("Guest final sync did not start: " + Status());
                    disconnectStarted = time.ElapsedMilliseconds;
                    phaseTime = disconnectStarted + 5000;
                    log("STEAM guest requested final sync and disconnect");
                    disconnectRequested = true;
                    return false;
                }
                // GracefulDisconnect offers the user a choice on the very first
                // incomplete poll. It keeps polling the terrain channels and
                // object barrier while the choice is visible. Never force it.
                long elapsed = time.ElapsedMilliseconds - disconnectStarted;
                if (Read<bool>("IsActive") || StaticValue<bool>("SteamRelay", "Active") || Value<bool>(model, "DisconnectPending"))
                {
                    if (elapsed > 40000) throw new TimeoutException("Guest final sync timed out: " + Status());
                    if (time.ElapsedMilliseconds >= phaseTime)
                    {
                        phaseTime = time.ElapsedMilliseconds + 5000;
                        log("STEAM waiting for final sync ms=" + elapsed + " height=" + Read<int>("HeightCompletedRounds") +
                            " paint=" + Read<int>("PaintCompletedRounds") + " choice=" + Value<bool>(model, "CloseNeedsDecision"));
                    }
                    return false;
                }
                bool recovering = StaticValue<bool>("GuestRecovery", "IsPending");
                bool reconnecting = StaticValue<bool>("GuestReconnect", "Pending");
                if (recovering || reconnecting || Status() != "已断开连接。")
                    throw new InvalidOperationException("Unexpected guest disconnection: recovery=" + recovering +
                        " reconnect=" + reconnecting + " " + Status());
                CheckTerrain(scene, referenceHeight, "after disconnect");
                if (navigationProbe) VerifyNavigation(scene, "disconnected", navResult);
                if (ForgeLink.Editor.NativePaintSurface.Capture(scene, schema).Fingerprint() != expected)
                    throw new InvalidDataException("Guest paint changed on disconnect.");
                log("STEAM guest clean disconnect confirmed in " + elapsed + " ms");
                SteamDone = true;
                return true;
            }
            if (Read<bool>("HasJoinedGuests")) return false;
            if (StaticValue<bool>("DepartureCheckpoint", "IsPending"))
            {
                if (!observedDeparture) log("STEAM guest left, host checkpoint pending");
                observedDeparture = true;
                return false;
            }
            if (!observedDeparture || !Read<bool>("HostAlone") || Read<bool>("PaintBusy") ||
                StaticValue<bool>("DisconnectSave", "IsWriteInProgress")) return false;
            using (var input = File.OpenRead(HeightFile))
                if (ForgeLink.Protocol.TerrainPaintSaved.Read(input, referenceHeight).Fingerprint() != referenceHeight.Fingerprint())
                    throw new InvalidDataException("Departure checkpoint lost height data.");
            using (var input = File.OpenRead(HeightFile))
                if (ForgeLink.Protocol.TerrainPaintSaved.Read(input, initial).Fingerprint() != expected)
                    throw new InvalidDataException("Departure checkpoint lost material changes.");
            log("STEAM host departure save verified before closing the room");
            if (navigationProbe) VerifyNavigation(scene, "checkpoint", navResult);
            Finishing = true;
            CloseSteamHost();
            return true;
        }
    }
}
