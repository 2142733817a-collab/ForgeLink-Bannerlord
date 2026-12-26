using ForgeLink.Editor;

static void Check(bool value, string message) { if (!value) throw new Exception(message); }
static string Kind(string name, string mesh = "tree_mesh", string body = "tree_body", string radius = "4") =>
    "<flora_kind name='" + name + "'><flags><flag name='align_with_slope' value='true'/></flags>" +
    string.Concat(new[] { "summer", "fall", "winter", "spring" }.Select(season =>
        "<seasonal_kind season='" + season + "'><flora_variations><flora_variation name='" + mesh + "' body_name='" + body +
        "' bb_radius='" + radius + "'><mesh name='part'/></flora_variation></flora_variations></seasonal_kind>")) + "</flora_kind>";

string root = Path.Combine(Path.GetTempPath(), "ForgeLink-flora-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    string native = Path.Combine(root, "Native", "ModuleData"); Directory.CreateDirectory(native);
    string file = Path.Combine(native, "flora_kinds.xml");
    File.WriteAllText(file, "<flora_kinds>" + Kind("tree_a") + Kind("tree_bad", radius: "NaN") + "</flora_kinds>");
    Check(AiFloraCatalog.Find(root, "tree_a") == null, "A creation must require a prior catalog search.");
    var results = AiFloraCatalog.Search(root, "TREE");
    Check(results.Length == 1 && results[0].Name == "tree_a" && results[0].AlignWithSlope &&
        results[0].Variants.Length == 1 && results[0].Variants[0].Body == "tree_body", "Seasonal variations were not validated or merged.");
    Check(AiFloraCatalog.Find(root, "tree_a") != null, "A freshly searched kind was not available.");
    var batch = AiFloraCatalog.FindMany(root, new[] { "tree_a", "missing", "TREE_A" });
    Check(batch.Length == 3 && batch[0]?.Name == "tree_a" && batch[1] == null && batch[2]?.Name == "tree_a",
        "A batched lookup must preserve order, missing entries and case-insensitive matching.");

    string addon = Path.Combine(root, "Addon", "ModuleData"); Directory.CreateDirectory(addon);
    File.WriteAllText(Path.Combine(addon, "flora_kinds.xml"), "<flora_kinds>" + Kind("TREE_A") + Kind("bush_a", mesh: "bush_mesh") + "</flora_kinds>");
    bool stale = false; try { AiFloraCatalog.Find(root, "tree_a"); } catch (InvalidOperationException) { stale = true; }
    Check(stale, "Adding a new module must invalidate cached resource eligibility.");
    results = AiFloraCatalog.Search(root, "tree");
    Check(results.Length == 0 && AiFloraCatalog.Find(root, "tree_a") == null, "Ambiguous kinds must be rejected across modules.");
    Check(AiFloraCatalog.Search(root, "bush").Single().Name == "bush_a", "A distinct add-on kind should remain searchable.");

    File.AppendAllText(file, " "); stale = false;
    try { AiFloraCatalog.Find(root, "bush_a"); } catch (InvalidOperationException) { stale = true; }
    Check(stale, "Changing any resource catalog must invalidate all cached results.");
    var volume = AiFloraBounds.ForPlacement(10, 20, 30, new[] {
        new AiFloraExtent(-1, -2, -0.5, 1, 2, 3, 2),
        new AiFloraExtent(-3, -1, -1, 3, 1, 2, 4)
    });
    Check(volume.MinX <= 6 && volume.MaxX >= 14 && volume.MinY <= 16 && volume.MaxY >= 24 &&
        volume.MinZ <= 26 && volume.MaxZ >= 34, "All seasonal and collision bounds must fit even after rotation.");
    var policy = new AiEditPolicy(); policy.SetBox("scene", new AiBounds(6, 16, 26, 14, 24, 34)); policy.Resume("scene");
    Check(policy.TryBeginObject(policy.Ticket(), "scene", volume, null, out var lease), "A completely enclosed flora volume should be allowed."); lease.Dispose();
    policy.SetBox("scene", new AiBounds(7, 16, 26, 14, 24, 34)); policy.Resume("scene");
    Check(!policy.TryBeginObject(policy.Ticket(), "scene", volume, null, out _), "An origin inside the Box is insufficient when flora extends outside it.");
    var scaled = AiFloraBounds.ForPlacement(10, 20, 30, new[] { new AiFloraExtent(-1, -2, -0.5, 1, 2, 3, 4) }, 2);
    Check(scaled.MinX == 2 && scaled.MaxZ == 38, "Uniform scaling must expand all sides of the conservative flora boundary.");
    bool invalid = false; try { AiFloraBounds.ForPlacement(0, 0, 0, new[] { new AiFloraExtent(0, 0, 0, double.NaN, 1, 1, 1) }); } catch (InvalidOperationException) { invalid = true; }
    Check(invalid, "Invalid mesh bounds must fail closed.");
    Console.WriteLine("PASS: flora catalogs, stale/ambiguous resources, and full Box bounds");
}
finally
{
    string parent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
    string target = Path.GetFullPath(root);
    if (target.StartsWith(parent, StringComparison.OrdinalIgnoreCase) && Path.GetFileName(target).StartsWith("ForgeLink-flora-test-", StringComparison.Ordinal) &&
        Directory.Exists(target) && (File.GetAttributes(target) & FileAttributes.ReparsePoint) == 0) Directory.Delete(target, true);
}
