using ForgeLink.Editor;
using Newtonsoft.Json.Linq;

static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
string root = Path.Combine(Path.GetTempPath(), "ForgeLinkMapSkill_" + Guid.NewGuid().ToString("N"));
try
{
    string refs = Path.Combine(root, "references"); Directory.CreateDirectory(refs);
    string skill = Path.Combine(root, "SKILL.md");
    File.WriteAllText(skill, "---\nname: bannerlord-map-making\ndescription: test\n---\nfirst version");
    File.WriteAllText(Path.Combine(refs, "assets.tsv"), "category\tname\n" + string.Join("\n", Enumerable.Range(0, 30).Select(i => "culture-sturgia\tsturgia_house_" + i)) + "\nclutter\tbarrel_a\n");
    foreach (string file in new[] { "terrain.tsv", "flora.tsv", "scenes.tsv" }) File.WriteAllText(Path.Combine(refs, file), "header\nvalue\n");
    File.WriteAllText(Path.Combine(refs, "native-guide.md"), "reference guide");
    var first = AiMapSkill.Load(root);
    Check(first.Text.Contains("first version") && first.Hash.Length == 64, "The skill must be read and hashed from its local file.");
    File.WriteAllText(skill, "---\nname: bannerlord-map-making\ndescription: test\n---\nsecond version");
    var second = AiMapSkill.Load(root);
    Check(second.Text.Contains("second version") && first.Hash != second.Hash, "A later load must read the updated file again.");
    JObject page = AiMapSkill.Search(root, "assets", "斯特吉亚", 0);
    Check((int)page["total"] == 30 && ((JArray)page["entries"]).Count == 25 && (int)page["nextOffset"] == 25,
        "A culture query must translate and return bounded paginated results.");
    page = AiMapSkill.Search(root, "assets", "sturgia", 25);
    Check(((JArray)page["entries"]).Count == 5 && page["nextOffset"].Type == JTokenType.Null,
        "The final results page must not claim a next page.");
    Check((string)AiMapSkill.Search(root, "guide", "", 0)["text"] == "reference guide", "The guide must be accessible by the fixed topic.");
    bool rejected = false; try { AiMapSkill.Search(root, "../../secret", "", 0); } catch (ArgumentException) { rejected = true; }
    Check(rejected, "Reference search must reject arbitrary paths.");
    File.Delete(Path.Combine(refs, "flora.tsv"));
    rejected = false; try { AiMapSkill.Load(root); } catch (InvalidDataException) { rejected = true; }
    Check(rejected, "A missing required reference must block skill loading.");
    string installedSource = Path.Combine(Environment.CurrentDirectory, "src", "ForgeLink.Editor", "Skills", "bannerlord-map-making");
    var real = AiMapSkill.Load(installedSource);
    foreach (string scene in new[] { "empire_village_003", "battania_village_k", "sturgia_village_l",
                 "khuzait_village_g", "aserai_village_m_navalraid", "empire_village_x_navalraid" })
    {
        JObject sample = AiMapSkill.Search(real.Root, "scenes", scene, 0);
        Check((int)sample["total"] > 1 && sample.ToString().Contains("editable terrain data=true") &&
              sample.ToString().Contains("slopeDegreesP50/P90"),
            "The packaged scene index must expose researched editable terrain and slope estimates for " + scene + ".");
    }
    JObject observed = AiMapSkill.Search(real.Root, "scenes", "vlandia", 0);
    Check(observed.ToString().Contains("mp_battle_map_002") && observed.ToString().Contains("inferred"),
        "A culture query must find the style-attributed multiplayer terrain example without calling it an official tag.");
    observed = AiMapSkill.Search(real.Root, "flora", "G_forest_foliage", 0);
    Check((int)observed["total"] > 0 && observed.ToString().Contains("density="),
        "The packaged flora index must expose observed scatter settings.");
    observed = AiMapSkill.Search(real.Root, "guide", "", 0);
    Check(((string)observed["text"]).Contains("1.812") && ((string)observed["text"]).Contains("Alt+8"),
        "The packaged guide must describe measured human scale and original editor operations.");
    Console.WriteLine("PASS: map skill reloads and hashes local instructions, searches bounded cultural references, and rejects missing or arbitrary files");
}
finally
{
    string full = Path.GetFullPath(root), parent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
    if (Directory.Exists(full) && string.Equals(Path.GetDirectoryName(full), parent, StringComparison.OrdinalIgnoreCase) &&
        Path.GetFileName(full).StartsWith("ForgeLinkMapSkill_", StringComparison.Ordinal)) Directory.Delete(full, true);
}
