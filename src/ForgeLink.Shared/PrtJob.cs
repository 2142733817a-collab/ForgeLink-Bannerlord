#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace ForgeLink.Prt
{
    // Serialized once on the editor thread. No engine pointers cross the process boundary.
    internal sealed class BakeRequest
    {
        public const int Format = 1;
        // Total grid cells and active probe indices have independent limits.
        public const int MaxGridCells = 8000000;
        public int Version = Format;
        public string Mode;
        public int Selection; // zero for all levels, otherwise a single bit in Levels
        public string[] Packages;
        public BakeLevel[] Levels;
        public List<Surface> Draws = new List<Surface>();
        public List<Lamp> Lights = new List<Lamp>();
        public string VegetationSeason = "summer";
        public Dictionary<string, List<Surface>> Vegetation = new Dictionary<string, List<Surface>>();
        public float[][] Borders;
        public float[][] SoftStones;
        public float[][] HardStones;
        public bool SoftOrdered, HardOrdered;
        public bool ForceProbeBounds;
        public string CacheBase;
        public string Scene;
        public int NavFaces;
        public bool Terrain;
        public string TerrainState;
    }

    internal sealed class Surface
    {
        public string Model, Part, Diffuse;
        public int Faces, Mask, Cutout;
        public float[] Frame; // row-major 3x4, translation in last column
    }

    internal sealed class Lamp
    {
        public float[] Position, Color;
        public float Radius, Power;
        public int Mask;
        public bool Shadow;
    }

    internal sealed class BakeLevel
    {
        public string Name;
        public uint Mask;
        public uint[] Groups;

        public bool Matches(int flags)
        {
            foreach (var group in Groups)
                if ((Mask & group) != 0 && ((uint)flags & group) != 0 && ((uint)flags & group & Mask) == 0) return false;
            return true;
        }

        public static BakeLevel[] Plan(XElement xml, uint current, string[] previous, bool all, out int selection)
        {
            var definitions = xml.Element("levels")?.Elements("level").ToDictionary(
                x => (string)x.Attribute("name"), x => (uint)x.Attribute("mask"), StringComparer.Ordinal)
                ?? new Dictionary<string, uint>();
            definitions["base"] = 1;
            if (definitions.Values.Any(m => m == 0 || (m & (m - 1)) != 0)
                || definitions.Values.Distinct().Count() != definitions.Count)
                throw new InvalidDataException("地图层级掩码重复或无效。");
            var tiers = new[] { "level_1", "level_2", "level_3" }.Where(definitions.ContainsKey).ToArray();
            var modes = new[] { "civilian", "siege" }.Where(definitions.ContainsKey).ToArray();
            uint Group(string[] names) => names.Aggregate(0u, (a, key) => a | definitions[key]);
            uint[] groups = { Group(tiers), Group(modes) };
            var result = new List<BakeLevel>();
            void Add(string label)
            {
                if (result.Any(x => x.Name == label)) return;
                var names = label.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (names.Any(k => !definitions.ContainsKey(k)))
                    throw new InvalidDataException("旧烘焙的层级在当前地图中不存在，请先用原版更新层级。");
                uint mask = Group(names) | 1;
                if (result.Any(x => x.Mask == mask)) throw new InvalidDataException("地图中存在多个同名层级组合。");
                result.Add(new BakeLevel { Name = label, Mask = mask, Groups = groups });
            }
            // Many interior scenes carry unused editor defaults (level_1..3), while
            // the actual map has just an unnamed base layer and mask 1.
            bool HasDistinctTiers()
            {
                if (tiers.Length < 2) return false;
                foreach (var levelSet in xml.Descendants("game_entity").Elements("levels"))
                {
                    int used = levelSet.Elements("level").Select(x => (string)x.Attribute("name"))
                        .Intersect(tiers, StringComparer.Ordinal).Count();
                    if (used > 0 && used < tiers.Length) return true;
                }
                return false;
            }
            bool baseOnly = modes.Length == 0 && (current & groups[0]) == 0 &&
                previous.All(x => x.Length == 0) && !HasDistinctTiers();
            if (baseOnly) Add("");
            else
            {
                foreach (var mode in modes.DefaultIfEmpty(""))
                    foreach (var tier in tiers.DefaultIfEmpty(""))
                    {
                        var words = new[] { tier, mode }.Where(x => x != "").OrderBy(x => x, StringComparer.Ordinal);
                        Add(string.Concat(words.Select(x => x + " ")));
                    }
                foreach (var name in previous) Add(name);
            }
            if (result.Count > 8) throw new InvalidDataException("当前 GPU 支持最多 8 个层级组合，请使用原版烘焙。");
            if (definitions.Keys.Except(tiers).Except(modes).Any(k => k != "base") &&
                (all || (current & ~(groups[0] | groups[1] | 1u)) != 0))
                throw new InvalidDataException("自定义层级组合请使用原版烘焙。");
            int index = result.FindIndex(x => x.Mask == (current | 1u));
            if (!all && index == -1) throw new InvalidDataException("请先在层级面板选中一个有效组合，或选择全部层级。");
            selection = all ? 0 : 1 << index;
            return result.ToArray();
        }
    }

    // Native offsets are relative to the end of the entire directory. A layer body
    // is detachable and can be copied verbatim when baking another combination.
    internal sealed class PrtEntry
    {
        public string Name;
        public long Offset;
        public int Length;
        public int Version;
        public static List<PrtEntry> ReadDirectory(Stream input)
        {
            var items = new List<PrtEntry>();
            using (var reader = new BinaryReader(input, new UTF8Encoding(false, true), true))
            {
                long start = reader.ReadUInt32() + 4L;
                string tag = Encoding.ASCII.GetString(reader.ReadBytes(4));
                int count = reader.ReadInt32();
                if ((tag != "PRT4" && tag != "PRT3") || count < 1 || count > 32 ||
                    start < 12 + 8 * count || start > input.Length - count * 4)
                    throw new InvalidDataException("原有 PRT 文件头不受支持或不完整，已停止写回。");
                long end = start;
                for (int i = 0; i < count; i++)
                {
                    uint bytes = reader.ReadUInt32();
                    if (bytes > 256 || input.Position + bytes + 4 > start) throw new InvalidDataException("PRT 层级名越界。");
                    string name = new UTF8Encoding(false, true).GetString(reader.ReadBytes((int)bytes));
                    if (items.Any(p => p.Name == name) || start + reader.ReadUInt32() != end)
                        throw new InvalidDataException("PRT 层级索引无效。");
                    long next = input.Position;
                    input.Position = end;
                    int length = reader.ReadInt32();
                    end += 4L + length;
                    if (length < 60 || end > input.Length) throw new InvalidDataException("PRT 数据不完整。");
                    items.Add(new PrtEntry { Name = name, Offset = input.Position, Length = length, Version = tag[3] - '0' });
                    input.Position = next;
                }
                if (input.Position != start || end != input.Length) throw new InvalidDataException("PRT 文件长度异常。");
            }
            return items;
        }
    }
}
