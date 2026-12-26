using System.Runtime.InteropServices;
using System.Text;
using ForgeLink.Editor;
using Newtonsoft.Json.Linq;
using TaleWorlds.Engine;

static void Check(bool value, string message) { if (!value) throw new Exception(message); }
static void Float(IntPtr address, int offset, float value) => Marshal.WriteInt32(address, offset, BitConverter.SingleToInt32Bits(value));
static void Throws(Action action, string message)
{ try { action(); } catch (InvalidOperationException) { return; } throw new Exception(message); }
if (!OperatingSystem.IsWindows()) { Console.WriteLine("SKIP: native memory observation requires Windows"); return; }

var allocated = new List<IntPtr>();
IntPtr Block(int size)
{
    IntPtr value = Marshal.AllocHGlobal(size); allocated.Add(value);
    Marshal.Copy(new byte[size], 0, value, size); return value;
}
void Vector(IntPtr address, IntPtr values, int count)
{
    Marshal.WriteIntPtr(address, 0, values); Marshal.WriteIntPtr(address, 8, IntPtr.Add(values, count * 8));
    Marshal.WriteIntPtr(address, 16, IntPtr.Add(values, count * 8));
}
IntPtr CString(string text)
{
    byte[] bytes = Encoding.UTF8.GetBytes(text + "\0"); IntPtr value = Block(128); Marshal.Copy(bytes, 0, value, bytes.Length); return value;
}
try
{
    var scene = new Scene { Native = Block(0x99a10), Names = new[] { "grass" } };
    IntPtr layerPointers = Block(8), info = Block(40);
    Marshal.WriteIntPtr(layerPointers, info); Vector(IntPtr.Add(scene.Native, 0x999f0), layerPointers, 1);
    var materials = Enumerable.Range(0, 4).Select(_ => Block(0x3d0)).ToArray();
    for (int i = 0; i < 4; i++) Marshal.WriteIntPtr(info, 8 + i * 8, materials[i]);
    Marshal.WriteIntPtr(materials[2], 0x3c8, new IntPtr(123));
    IntPtr global = Block(8), manager = Block(0xf0), kinds = Block(16);
    scene.Image = IntPtr.Subtract(global, 0x18eec90); Marshal.WriteIntPtr(global, manager);
    Vector(IntPtr.Add(manager, 0xd8), kinds, 2);
    var firstKind = Block(0x18); var secondKind = Block(0x18);
    Marshal.WriteIntPtr(firstKind, 0x10, CString("flora_grass_a_non_shadow"));
    Marshal.WriteIntPtr(secondKind, 0x10, CString("flora_green__mix"));
    Marshal.WriteIntPtr(kinds, 0, firstKind); Marshal.WriteIntPtr(kinds, 8, secondKind);
    IntPtr pointers = Block(33 * 8); var records = new List<IntPtr>();
    for (int i = 0; i < 33; i++)
    {
        IntPtr record = Block(0x48); records.Add(record); Marshal.WriteIntPtr(pointers, i * 8, record);
        Marshal.WriteInt32(record, 0, i % 2); Float(record, 4, 55 + i); Marshal.WriteInt32(record, 8, i);
        Float(record, 0xc, 3.5f); Float(record, 0x10, .25f); Float(record, 0x14, .5f);
        for (int axis = 0; axis < 3; axis++) { Float(record, 0x18 + axis * 4, .65f); Float(record, 0x28 + axis * 4, 1.75f); Float(record, 0x38 + axis * 4, 1); }
    }
    Vector(IntPtr.Add(materials[0], 0x360), pointers, records.Count);
    IntPtr other = Block(8); Marshal.WriteIntPtr(other, records[0]); Vector(IntPtr.Add(materials[1], 0x360), other, 1);
    try { NativeTerrainFloraObservation.Read(scene, "grass", 0, null); } catch (InvalidOperationException ex) when (ex.Message.Contains("时间上限")) { }
    JObject first = NativeTerrainFloraObservation.Read(scene, "grass", 0, null);
    string revision = (string)first["revision"];
    Check((bool)first["ok"] && (int)first["total"] == 34 && ((JArray)first["entries"]).Count == 32 && (int)first["nextOffset"] == 32 &&
        (string)first["entries"][0]["name"] == "flora_grass_a_non_shadow" && (double)first["entries"][0]["density"] == 55 &&
        (int)first["entries"][1]["seedIndex"] == 1 && Math.Abs((double)first["entries"][0]["sizeMax"][2] - 1.75) < .001 &&
        (bool)first["seasons"][2]["hasParentMaterial"],
        "The live reader must expose actual named records, parameters, season and possible inheritance without truncating the page.");
    JObject second = NativeTerrainFloraObservation.Read(scene, "grass", 32, revision);
    Check(((JArray)second["entries"]).Count == 2 && second["nextOffset"].Type == JTokenType.Null &&
        (int)second["entries"][1]["seasonIndex"] == 1 && (string)second["entries"][1]["name"] == "flora_grass_a_non_shadow",
        "A revision-pinned second page must include the remaining records and their own season.");
    Float(records[0], 4, 99);
    Throws(() => NativeTerrainFloraObservation.Read(scene, "grass", 32, revision), "Changed settings must invalidate pagination.");
    Float(records[0], 4, float.NaN);
    Throws(() => NativeTerrainFloraObservation.Read(scene, "grass", 0, null), "Non-finite live settings must be rejected.");
    Float(records[0], 4, 55); Marshal.WriteIntPtr(pointers, 0, new IntPtr(1));
    Throws(() => NativeTerrainFloraObservation.Read(scene, "grass", 0, null), "An inaccessible record must be reported without direct dereferencing.");
    Console.WriteLine("PASS: live layer flora reads seasons and parameters, paginates consistently, and rejects invalid memory");
}
finally { foreach (IntPtr value in allocated) Marshal.FreeHGlobal(value); }

namespace TaleWorlds.Engine
{
    public sealed class Scene { public IntPtr Native, Image; public string[] Names; }
}
namespace ForgeLink.Editor
{
    internal static class NativePaintSurface
    {
        internal sealed class Context { public IntPtr NativeScene, Image; public int Layers; }
        internal static Context Open(Scene scene) => new Context { NativeScene = scene.Native, Image = scene.Image, Layers = scene.Names.Length };
        public static string[] ReadLayerNames(Scene scene) => scene.Names;
    }
}
