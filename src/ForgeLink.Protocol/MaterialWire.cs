#nullable disable
using System;
using System.IO;
using System.Linq;

namespace ForgeLink.Protocol
{
    // A slot is located within the prefab hierarchy and checked against both
    // mesh resource names before any receiver changes the material.
    internal sealed class MaterialSlotRef
    {
        public int[] Path { get; set; }
        public string[] ChildNames { get; set; }
        public float[] ChildPositions { get; set; }
        public int Component { get; set; }
        public int Mesh { get; set; }
        public string MetaName { get; set; }
        public string MeshName { get; set; }
    }
    internal sealed class MaterialEdit
    {
        public MaterialSlotRef Slot { get; set; }
        public string Before { get; set; }
        public string After { get; set; }
        public bool Initial { get; set; }
    }
    internal sealed class MaterialRecord
    {
        public string Id { get; set; }
        public MaterialSlotRef Slot { get; set; }
        public string Anchor { get; set; }
        public string Material { get; set; }
        public bool Initial { get; set; }
    }
    internal static class MaterialWire
    {
        public const int MaxDepth = 12;
        public const int MaxIndex = 255;
        public static bool ValidSlot(MaterialSlotRef slot) => slot != null && slot.Path != null &&
            slot.Path.Length <= MaxDepth && slot.Path.All(value => value >= 0 && value <= MaxIndex) &&
            slot.ChildNames != null && slot.ChildNames.Length == slot.Path.Length &&
            slot.ChildNames.All(value => value != null && (value.Length == 0 || ManagedScriptCatalogWire.ValidName(value))) &&
            slot.ChildPositions != null && slot.ChildPositions.Length == slot.Path.Length * 3 &&
            slot.ChildPositions.All(value => !float.IsNaN(value) && !float.IsInfinity(value) && Math.Abs(value) <= 1000000) &&
            slot.Component >= 0 && slot.Component <= MaxIndex && slot.Mesh >= 0 && slot.Mesh <= MaxIndex &&
            slot.MetaName != null && (slot.MetaName.Length == 0 || ManagedScriptCatalogWire.ValidName(slot.MetaName)) &&
            ManagedScriptCatalogWire.ValidName(slot.MeshName);
        public static bool ValidEdit(MaterialEdit edit) => edit != null && ValidSlot(edit.Slot) &&
            ManagedScriptCatalogWire.ValidName(edit.After) &&
            (edit.Initial ? edit.Before == null : ManagedScriptCatalogWire.ValidName(edit.Before));
        public static bool ValidRecord(MaterialRecord record) => record != null && Canonical(record.Id) && ValidSlot(record.Slot) &&
            ManagedScriptCatalogWire.ValidName(record.Material) &&
            (record.Initial ? record.Anchor == null : ManagedScriptCatalogWire.ValidName(record.Anchor));
        public static string Key(MaterialSlotRef slot)
        {
            if (!ValidSlot(slot)) throw new InvalidDataException("Invalid material slot.");
            return string.Join("/", slot.Path.Select(value => value.ToString(System.Globalization.CultureInfo.InvariantCulture))) +
                "|" + slot.Component.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" +
                slot.Mesh.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        public static bool SameSlot(MaterialSlotRef a, MaterialSlotRef b) => ValidSlot(a) && ValidSlot(b) &&
            a.Component == b.Component && a.Mesh == b.Mesh && a.Path.SequenceEqual(b.Path) &&
            a.ChildNames.SequenceEqual(b.ChildNames, StringComparer.Ordinal) &&
            a.ChildPositions.Zip(b.ChildPositions, (left, right) => Math.Abs(left - right) <= 0.0002f).All(equal => equal) &&
            string.Equals(a.MetaName, b.MetaName, StringComparison.Ordinal) && string.Equals(a.MeshName, b.MeshName, StringComparison.Ordinal);
        private static bool Canonical(string value) => Guid.TryParseExact(value, "D", out var id) &&
            id != Guid.Empty && id.ToString("D") == value;
    }
}
