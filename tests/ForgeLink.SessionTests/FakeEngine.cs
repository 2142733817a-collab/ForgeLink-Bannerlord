using System.Collections.Generic;

namespace TaleWorlds.Library
{
    public struct Vec3 { public float x, y, z; public Vec3(float x, float y, float z) { this.x=x; this.y=y; this.z=z; } }
    public struct Mat3 { public Vec3 s, f, u; public Mat3(Vec3 s, Vec3 f, Vec3 u) { this.s=s; this.f=f; this.u=u; } }
    public struct MatrixFrame { public Mat3 rotation; public Vec3 origin; public MatrixFrame(Mat3 r, Vec3 o) { rotation=r; origin=o; } }
}
namespace TaleWorlds.Engine
{
    using TaleWorlds.Library;
    internal static class FakePointers { private static ulong next=500; public static UIntPtr Next() => (UIntPtr)next++; }
    public class Shader
    {
        public bool IsValid => true;
        public ulong GetMaterialShaderFlagMask(string name, bool showErrors=true) => name=="use_self_illumination" ? 0x100UL : 0;
    }
    public class Material
    {
        public static readonly Material Shared = new();
        public string Name { get; set; } = "default_material";
        public static Material GetFromResource(string name) => new() { Name = name };
        private ulong flags;
        public UIntPtr Pointer { get; } = FakePointers.Next();
        public bool IsValid => true;
        public Shader GetShader() => new();
        public Material CreateCopy() => new() { flags=flags };
        public ulong GetShaderFlags() => flags;
        public void SetShaderFlags(ulong value) => flags=value;
    }
    public class Mesh
    {
        public bool IsValid => true;
        public string Name => "test_mesh";
        public static Mesh GetFromResource(string name) => null;
        public UIntPtr Pointer { get; } = FakePointers.Next();
        private Material material;
        public Mesh(Material value) { material=value; }
        public Material GetMaterial() => material;
        public void SetMaterial(Material value) => material=value;
        public Mesh CreateCopy() => new(material);
    }
    public class MetaMesh
    {
        public static bool ShareMeshesOnCopy;
        public bool IsValid => true;
        public string GetName() => "test_meta";
        public UIntPtr Pointer { get; } = FakePointers.Next();
        private readonly List<Mesh> meshes;
        public MetaMesh(params Mesh[] value) { meshes=new(value); }
        public int MeshCount => meshes.Count;
        public Mesh GetMeshAtIndex(int index) => meshes[index];
        public MetaMesh CreateCopy() => new(meshes.Select(m => ShareMeshesOnCopy ? m : m.CreateCopy()).ToArray());
    }
    [Flags] public enum EntityFlags { None=0, DontSaveToScene=1, NonModifiableFromEditor=2, PhysicsDisabled=4, IsHelper=8 }
    [Flags] public enum BodyFlags { None=0, Disabled=1 }
    public class Scene
    {
        public UIntPtr Pointer = (UIntPtr)1; public readonly List<GameEntity> Entities = new();
        public bool ContainsTerrain => false;
        public MatrixFrame LastFinalRenderCameraFrame = new(new Mat3(new Vec3(1,0,0),new Vec3(0,1,0),new Vec3(0,0,1)),new Vec3(10,20,30));
        public string GetName() => "test_scene";
        public string GetModulePath() => "test_module";
        public int Scans;
        public Action DuringScan;
        public void GetEntities(ref List<GameEntity> all) { Scans++; DuringScan?.Invoke(); all.AddRange(Entities); }
    }
    public class GameEntity
    {
        public static readonly HashSet<string> MissingPrefabs = new(StringComparer.Ordinal);
        public static bool PrefabExists(string name) => !MissingPrefabs.Contains(name);
        public readonly List<string> ManagedScripts = new();
        public readonly List<string> ResourceMeshes = new();
        private static ulong next = 10;
        private readonly Scene scene; private MatrixFrame frame; private readonly string prefab;
        public UIntPtr Pointer { get; private set; } = (UIntPtr)next++;
        public List<string> Tags { get; } = new();
        public GameEntity Parent { get; set; }
        public EntityFlags EntityFlags { get; set; }
        public BodyFlags BodyFlags { get; private set; }
        public bool Visible { get; private set; } = true;
        public uint? Contour { get; private set; }
        private readonly List<MetaMesh> meshes = new();
        private GameEntity(Scene s, string p, MatrixFrame f) { scene=s; prefab=p; frame=f; if(p.StartsWith("crowd_")) meshes.Add(new MetaMesh(new Mesh(Material.Shared))); s.Entities.Add(this); }
        public static GameEntity Instantiate(Scene s, string p, MatrixFrame f, bool callbacks) => new(s,p,f);
        public void AddTag(string tag) => Tags.Add(tag);
        public void RemoveTag(string tag) => Tags.Remove(tag);
        public string GetPrefabName() => prefab;
        public string Name => prefab;
        public MatrixFrame GetLocalFrame() => frame;
        public int ChildCount => 0;
        public GameEntity GetChild(int index) => throw new ArgumentOutOfRangeException(nameof(index));
        public MatrixFrame GetGlobalFrame() => frame;
        public void SetGlobalFrame(in MatrixFrame f, bool update) => frame=f;
        public void UpdateTriadFrameForEditor() { }
        public void UpdateTriadFrameForEditorForAllChildren() { }
        public bool IsSelectedOnEditor() => Utilities.Selected.Contains(this);
        public void GetChildrenRecursive(ref List<GameEntity> children) { }
        public void SetDoNotCheckVisibility(bool value) { }
        public void SetVisibilityExcludeParents(bool value) => Visible=value;
        public void SetContourColor(uint? color, bool alwaysVisible=true) => Contour=color;
        public int MultiMeshComponentCount => meshes.Count;
        public MetaMesh GetMetaMesh(int index) => meshes[index];
        public void AddMultiMesh(MetaMesh value, bool updateVisMask=true) => meshes.Add(value);
        public void BreakPrefab() { }
        public bool RemoveMultiMesh(MetaMesh value) => meshes.Remove(value);
        public void AddBodyFlags(BodyFlags flags, bool recursive) => BodyFlags |= flags;
        public void Remove(int reason) { scene.Entities.Remove(this); Pointer=UIntPtr.Zero; }
    }
    public static class Utilities
    {
        public static readonly List<GameEntity> Selected = new();
        public static void GetSelectedEntities(ref List<GameEntity> list) => list.AddRange(Selected);
    }
}
namespace TaleWorlds.InputSystem
{
    public enum InputKey { T, R, Y }
    public static class Input { public static bool IsKeyPressed(InputKey key) => false; }
}
namespace TaleWorlds.MountAndBlade
{
    public static class MBEditor { public static TaleWorlds.Engine.Scene _editorScene; }
}
namespace ForgeLink.Editor
{
    internal static class TemporaryMaps
    {
        public static void MarkFinished(string module, string name) { }
        public static void MarkActive(string module, string name) { }
        public static bool IsOwnedTemporaryScene(string module, string name, string room) => false;
    }
    internal static class EditorSelection
    {
        public static List<TaleWorlds.Engine.GameEntity> Capture(IReadOnlyList<TaleWorlds.Engine.GameEntity> entities) =>
            entities.Where(entity => entity.IsSelectedOnEditor()).Take(2).ToList();
    }
    internal static class ManagedScriptCatalog
    {
        public static readonly HashSet<string> Local = new(StringComparer.Ordinal) { "AvailableScript" };
        public static HashSet<string> Capture() => new(Local, StringComparer.Ordinal);
        public static string[] Requirements(TaleWorlds.Engine.GameEntity entity) => entity.ManagedScripts.OrderBy(value => value, StringComparer.Ordinal).ToArray();
    }
    internal static class PrefabMeshCatalog
    {
        public static readonly HashSet<string> Missing = new(StringComparer.Ordinal);
        public static bool Exists(string name) => !Missing.Contains(name);
        public static string[] Requirements(TaleWorlds.Engine.GameEntity entity) => entity.ResourceMeshes.OrderBy(value => value, StringComparer.Ordinal).ToArray();
    }
    internal static class AutoBackup
    {
        public static bool WaitingForTerrain => false;
        public static bool IsSaving => false;
        public static bool TryResolve(string name, string path, out string module, out string id) { module=null; id=null; return false; }
    }
    internal static class DepartureCheckpoint { public static bool IsPending => false; public static void Request() { } public static void Reset() { } }
    internal static class DisconnectSave { public static bool IsWriteInProgress => false; }
    internal sealed class RecoveryOperation
    {
        public string Id, Prefab; public float[] Before, Sent, After;
        public bool Created, Deleted, NeverSent, Attempted;
    }
    internal sealed class RecoveryOperationRef { public RecoveryOperation Operation; }
    internal static class GuestRecovery
    {
        public static bool IsPending { get; set; }
        public static bool SaveConfirmed { get; set; }
        public static int Requests;
        public static bool Request(string module, string name, UIntPtr pointer, string room, ulong host, List<RecoveryOperation> operations)
        { Requests++; return true; }
    }
    internal static class GuestRecoveryJournal
    {
        public static bool MarkAttempt(RecoveryOperationRef item, ulong host) => true;
        public static void MarkSourceAttempted(string module, string scene, string room, ulong host) { }
    }
    internal static class GuestRecoveryReplay
    {
        public static void Tick() { } public static void Reset() { }
        public static void Start(string module, string scene, string room, ulong host, Func<RecoveryOperationRef,ulong,bool> apply) { }
    }
    internal static class MaterialInput { internal static bool Busy => false; }
    internal sealed class EditorPaintScene { public EditorPaintScene(Func<TaleWorlds.Engine.Scene> current, string file, bool height = false) { } }
    internal static class EditorNavigation
    {
        internal static NavigationSynchronizer Create(TaleWorlds.Engine.Scene scene, bool owner, string peer, RoomConnection connection, string prior) => null;
    }
    internal sealed class SavedPaintBaselines { public SavedPaintBaselines(string scene, string terrain) { } }
    internal sealed class PaintResumeState { }
    internal sealed class PaintSessionRuntime : IDisposable
    {
        public PaintSessionRuntime(bool owner, string peer, EditorPaintScene scene, SavedPaintBaselines saved, Func<object,bool> send, Action<string> status, bool automatic = true, PaintResumeState resume = null, bool height = false) { }
        public bool Busy => false; public bool IsReady => true; public int CompletedRounds => 0; public bool DepartureSyncPending => false;
        public bool HasPending => false;
        public void RequestDepartureSync() { }
        public void RequestFinalSync() { }
        public bool TryCompleteFinalSync() => true;
        public void CancelFinalSync() { }
        public PaintResumeState GuestResume() => null;
        public bool Handle(Newtonsoft.Json.Linq.JObject message) => true;
        public void Tick(bool suspendAutomatic = false, bool suspendStart = false) { }
        public void Dispose() { }
    }
    internal static class SteamRelay
    {
        public static bool HasHostPeers => true;
        public static string LastDisconnect { get; set; }
        public static ulong GuestHostId => GuestRoom?.HostId ?? 0;
        public static string LocalPersonaName() => "测试玩家";
        public static SteamRoomCode GuestRoom { get; private set; }
        public static bool Active => GuestRoom != null;
        public static int Port, Calls;
        public static int StartGuest(SteamRoomCode code) { GuestRoom = code; Calls++; return Port; }
        public static void Stop() => GuestRoom = null;
    }
    internal static class MapBootstrap { public static bool Busy => false; }
    internal static class NativeToolbarGuard { public static bool TryLock(bool guest, out string error) { error=null; return true; } }
    internal static class HostedRoom { public static bool IsRunning => false; public static void Stop() { } }
    internal static class RoomUI { public static bool DisconnectPending => false; public static void Status(string value) => Log.Write(value); }
    internal static class EditorTick { public static bool ClosePending => false; }
    internal sealed class Config
    {
        public static readonly string DirectoryName = Path.Combine(AppContext.BaseDirectory, "test-objects", Guid.NewGuid().ToString("N"));
        public static int TestPort;
        public string Host="127.0.0.1", Scene="test_scene", Key="test-secret-long-enough";
        public int Port=TestPort;
        public static Config Load() => new();
    }
    internal static class Log { public static readonly List<string> Messages = new(); public static void Write(string message) => Messages.Add(message); public static void FileOnly(string message) => Messages.Add(message); }
    internal static class RemoteGizmo { public static int DrawCount; public static void Draw(TaleWorlds.Library.MatrixFrame frame) => DrawCount++; }
    internal static class AiBoxObservation { public static bool MainCameraTemporarilyUnavailable { get; set; } }
}
