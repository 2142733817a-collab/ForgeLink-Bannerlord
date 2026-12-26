using ForgeLink.Editor;
using TaleWorlds.Engine;

var scene = new Scene(5, 5, 129);
var before = TerrainSnapshot.Capture(scene);
var same = TerrainSnapshot.Capture(scene);
Assert(before.Fingerprint() == same.Fingerprint(), "identical 25-node terrain has the same baseline fingerprint");
var clone = before.Clone();
clone.Get(1, 2).Heights[0] += 1;
Assert(before.Get(1, 2).Heights[0] != clone.Get(1, 2).Heights[0], "cloned baseline does not alias original");
Assert(before.Fingerprint() != clone.Fingerprint(), "height edits change the baseline fingerprint");
before.RequireSameGeometry(clone);
scene.Nodes[0][0] = float.NaN;
MustReject(() => TerrainSnapshot.Capture(scene), "non-finite terrain");
scene.Nodes[0][0] = 0;
scene.ShortNode = true;
MustReject(() => TerrainSnapshot.Capture(scene), "wrong native sample count");
scene.ShortNode = false;
scene.BoundsInvalid = true;
MustReject(() => TerrainSnapshot.Capture(scene), "invalid terrain bounds");
var small = TerrainSnapshot.Capture(new Scene(1, 1, 33));
MustReject(() => before.RequireSameGeometry(small), "different terrain dimensions");
var otherLayer = new Scene(5, 5, 129) { Layers = 3 };
MustReject(() => before.RequireSameGeometry(TerrainSnapshot.Capture(otherLayer)), "different material-layer count");
var missing = new Scene(1, 1, 33) { ContainsTerrain = false };
try { TerrainSnapshot.Capture(missing); throw new Exception("Scene with no terrain was accepted"); }
catch (InvalidOperationException) { }
Console.WriteLine("PASS: bounded terrain snapshots, deterministic baseline hashes, copy isolation and geometry checks");
static void Assert(bool ok, string message) { if (!ok) throw new Exception(message); }
static void MustReject(Action action, string message) { try { action(); } catch (InvalidDataException) { return; } throw new Exception("Accepted invalid data: " + message); }

namespace TaleWorlds.Library
{
    public struct Vec2i { public int X, Y; public Vec2i(int x, int y) { X=x; Y=y; } }
}
namespace TaleWorlds.Engine
{
    public sealed class Scene
    {
        private readonly int nx, ny, side;
        public UIntPtr Pointer = (UIntPtr)1;
        public bool ContainsTerrain = true, ShortNode, BoundsInvalid;
        public int Layers = 12;
        public float[][] Nodes;
        public Scene(int x, int y, int side) { nx=x; ny=y; this.side=side; Nodes=Enumerable.Range(0, x*y).Select(n => Enumerable.Range(0, side*side).Select(i => (float)(n+i%25)).ToArray()).ToArray(); }
        public void GetTerrainData(out TaleWorlds.Library.Vec2i dimension, out float size, out int layers, out int version)
        { dimension=new(nx,ny); size=200; layers=Layers; version=1; }
        public void GetTerrainNodeData(int x, int y, out int count, out float step, out float min, out float max)
        { count=side; step=1.5625f; min=0; max=BoundsInvalid ? -1 : 90; }
        public float[] GetTerrainHeightData(int x, int y)
        { var values=Nodes[x*ny+y]; return ShortNode ? values.Skip(1).ToArray() : (float[])values.Clone(); }
    }
}
