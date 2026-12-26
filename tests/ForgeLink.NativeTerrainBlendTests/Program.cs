using System.Runtime.InteropServices;
using ForgeLink.Editor;
using TaleWorlds.Engine;

static void Check(bool value, string message) { if (!value) throw new Exception(message); }
static void Float(IntPtr address, int offset, float value) => Marshal.WriteInt32(address, offset, BitConverter.SingleToInt32Bits(value));
static void Throws(Action action, string message)
{
    try { action(); } catch (InvalidOperationException) { return; }
    throw new Exception(message);
}

if (!OperatingSystem.IsWindows()) { Console.WriteLine("SKIP: native memory observation requires Windows"); return; }
var allocated = new List<IntPtr>();
IntPtr Block(int size)
{
    IntPtr value = Marshal.AllocHGlobal(size); allocated.Add(value);
    Marshal.Copy(new byte[size], 0, value, size); return value;
}
try
{
    var scene = new Scene { Native = Block(0x99a10), Names = new[] { "grass", "rock" } };
    IntPtr layers = Block(2 * IntPtr.Size);
    IntPtr vector = IntPtr.Add(scene.Native, 0x999f0);
    Marshal.WriteIntPtr(vector, 0, layers); Marshal.WriteIntPtr(vector, 8, IntPtr.Add(layers, 16)); Marshal.WriteIntPtr(vector, 16, IntPtr.Add(layers, 16));
    IntPtr parent = Block(0x3d0);
    Marshal.WriteInt32(parent, 0x288, 0x10 | 0x200); Marshal.WriteByte(parent, 0x290, 1);
    Float(parent, 0x2b8, .6f); Marshal.WriteByte(parent, 0x2c0, 1);
    Float(parent, 0x2c4, .5f); Marshal.WriteByte(parent, 0x2cc, 1);
    var materials = new IntPtr[2, 4]; var infos = new IntPtr[2];
    for (int layer = 0; layer < 2; layer++)
    {
        IntPtr info = Block(5 * IntPtr.Size); infos[layer] = info; Marshal.WriteIntPtr(layers, layer * IntPtr.Size, info);
        for (int season = 0; season < 4; season++)
        {
            IntPtr material = Block(0x3d0); materials[layer, season] = material;
            Marshal.WriteIntPtr(info, 8 + season * IntPtr.Size, material);
            Marshal.WriteIntPtr(material, 0x3c8, parent);
            Marshal.WriteByte(material, 0x381, (byte)(layer == 0 ? 1 : 0));
            if (layer == 1 && season == 2)
            { Float(material, 0x2c4, .8f); Marshal.WriteByte(material, 0x2cc, 1); }
        }
    }
    // The first JITted read may consume the observer's single-sample time budget.
    try { NativeTerrainBlend.ObserveLayerSettings(scene); } catch (InvalidOperationException) { }
    var observed = NativeTerrainBlend.ObserveLayerSettings(scene);
    Check(observed.Count == 2 && (string)observed[0]["name"] == "grass" &&
        (bool)observed[0]["seasons"][0]["floraLayerFlag"] && !(bool)observed[1]["seasons"][0]["floraLayerFlag"] &&
        (bool)observed[1]["seasons"][2]["heightBlend"] && (bool)observed[1]["seasons"][2]["triplanar"] &&
        Math.Abs((double)observed[1]["seasons"][2]["smoothBlendAmount"] - .8) < .0001 &&
        Math.Abs((double)observed[1]["seasons"][1]["heightBlendScale"] - .6) < .0001,
        "The real reader must retain layer identity, inherited values, per-season overrides, and flora flags.");
    Float(materials[0, 0], 0x2c4, float.NaN); Marshal.WriteByte(materials[0, 0], 0x2cc, 1);
    Throws(() => NativeTerrainBlend.ObserveLayerSettings(scene), "Non-finite settings must be rejected.");
    Marshal.WriteByte(materials[0, 0], 0x2cc, 0);
    Marshal.WriteIntPtr(materials[0, 0], 0x3c8, materials[0, 0]);
    Throws(() => NativeTerrainBlend.ObserveLayerSettings(scene), "A cyclic material parent must be rejected.");
    Marshal.WriteIntPtr(materials[0, 0], 0x3c8, parent);
    Marshal.WriteIntPtr(layers, 0, new IntPtr(1));
    Throws(() => NativeTerrainBlend.ObserveLayerSettings(scene), "An invalid pointer must be reported without dereferencing it directly.");
    Marshal.WriteIntPtr(layers, 0, infos[0]);
    scene.NamesAfterFirstRead = new[] { "different", "rock" }; scene.NameReads = 0;
    Throws(() => NativeTerrainBlend.ObserveLayerSettings(scene), "Layer identity changes during sampling must discard the result.");
    Console.WriteLine("PASS: live layer reader handles inheritance, seasons, invalid data, and inaccessible memory");
}
finally { foreach (var value in allocated) Marshal.FreeHGlobal(value); }

namespace TaleWorlds.Engine
{
    public sealed class Scene { public IntPtr Native; public string[] Names, NamesAfterFirstRead; public int NameReads; }
}
namespace ForgeLink.Editor
{
    // This fixture only allocates enough editor memory for observation.
    internal static class NativeTerrainFloraConfig
    {
        internal static void AssertLayerMaterialsIndependent(Scene scene, int index) =>
            throw new NotSupportedException("This read-only terrain test must not enter the editor's write path.");
    }
    internal static class NativePaintSurface
    {
        internal sealed class Context { public IntPtr NativeScene, Terrain, Image; public int Layers; }
        internal static Context Open(Scene scene) => new Context { NativeScene = scene.Native, Layers = scene.Names.Length };
        public static string[] ReadLayerNames(Scene scene) => ++scene.NameReads > 1 && scene.NamesAfterFirstRead != null ? scene.NamesAfterFirstRead : scene.Names;
        internal static bool Readable(IntPtr value, int length) => value != IntPtr.Zero;
        internal static bool Writable(IntPtr value, int length) => value != IntPtr.Zero;
        internal static IntPtr Pointer(IntPtr value, int offset) => Marshal.ReadIntPtr(value, offset);
        internal static int Integer(IntPtr value, int offset) => Marshal.ReadInt32(value, offset);
    }
}
