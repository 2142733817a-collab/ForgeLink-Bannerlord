using ForgeLink.Editor;

static void Check(bool value, string message) { if (!value) throw new Exception(message); }
string root = Path.Combine(Path.GetTempPath(), "ForgeLinkPrefabCatalog_" + Guid.NewGuid().ToString("N"));
try
{
    string directory = Path.Combine(root, "Native", "Prefabs"); Directory.CreateDirectory(directory);
    string path = Path.Combine(directory, "natural.xml");
    File.WriteAllText(path, """
        <prefabs>
          <game_entity name="tree_oak"><physics shape="bo_tree"/><components><meta_mesh_component name="oak_mesh"/></components></game_entity>
          <game_entity name="tree_script"><components><meta_mesh_component name="mesh"/><script name="side_effect"/></components></game_entity>
          <game_entity name="tree_group"><children><game_entity name="child"/></children><components><meta_mesh_component name="mesh"/></components></game_entity>
          <game_entity name="tree_duplicate"><components><meta_mesh_component name="first"/></components></game_entity>
          <game_entity name="tree_duplicate"><components><meta_mesh_component name="second"/></components></game_entity>
          <game_entity name="tree_shadow_safe_first"><components><meta_mesh_component name="mesh"/></components></game_entity>
          <game_entity name="tree_shadow_safe_first"><components><meta_mesh_component name="mesh"/><script name="side_effect"/></components></game_entity>
          <game_entity name="tree_shadow_unsafe_first"><children><game_entity name="child"/></children><components><meta_mesh_component name="mesh"/></components></game_entity>
          <game_entity name="tree_shadow_unsafe_first"><components><meta_mesh_component name="mesh"/></components></game_entity>
          <game_entity name="tree_case_collision"><components><meta_mesh_component name="mesh"/></components></game_entity>
          <game_entity name="TREE_CASE_COLLISION"><components><meta_mesh_component name="mesh"/><script name="side_effect"/></components></game_entity>
          <game_entity name="tree_other_module"><components><meta_mesh_component name="mesh"/></components></game_entity>
        </prefabs>
        """);
    string otherDirectory = Path.Combine(root, "OtherModule", "Prefabs"); Directory.CreateDirectory(otherDirectory);
    File.WriteAllText(Path.Combine(otherDirectory, "overrides.xml"), """
        <prefabs><game_entity name="tree_other_module"><components><meta_mesh_component name="mesh"/><script name="side_effect"/></components></game_entity></prefabs>
        """);
    var matches = AiPrefabCatalog.Search(root, "TREE");
    Check(matches.Length == 1 && matches[0].Name == "tree_oak" && matches[0].Mesh == "oak_mesh", "Only unique script-free, single-mesh prefabs should be offered.");
    Check(AiPrefabCatalog.Find(root, "tree_oak") != null && AiPrefabCatalog.Find(root, "tree_script") == null,
        "Unsafe or absent prefab definitions must not be creatable.");
    Check(AiPrefabCatalog.Find(root, "tree_shadow_safe_first") == null && AiPrefabCatalog.Find(root, "tree_shadow_unsafe_first") == null &&
        AiPrefabCatalog.Find(root, "tree_case_collision") == null && AiPrefabCatalog.Find(root, "tree_other_module") == null,
        "A name shared with an unsafe, differently cased, or cross-module definition must never be offered for automatic creation.");
    File.AppendAllText(path, "\n");
    bool changed = false; try { AiPrefabCatalog.Find(root, "tree_oak"); } catch (InvalidOperationException) { changed = true; }
    Check(changed && AiPrefabCatalog.Search(root, "oak").Length == 1, "A changed catalog must be detected and reloaded.");
    if (args.Length == 1)
    {
        Check(AiPrefabCatalog.Search(args[0], "tree").Length > 0 && AiPrefabCatalog.Search(args[0], "rock").Length > 0,
            "The installed game should contain discoverable tree and rock prefabs.");
        Check(AiPrefabCatalog.Find(args[0], "cave_rock_small_a") != null && AiPrefabCatalog.Find(args[0], "bd_barrel_f") != null,
            "The ordinary rock and barrel previously verified in the editor must remain available after duplicate filtering.");
    }
    Console.WriteLine("PASS: prefab discovery filters scripted, compound and ambiguous assets, and detects changes");
}
finally
{
    string full = Path.GetFullPath(root), parent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
    if (Directory.Exists(full) && string.Equals(Path.GetDirectoryName(full), parent, StringComparison.OrdinalIgnoreCase) &&
        Path.GetFileName(full).StartsWith("ForgeLinkPrefabCatalog_", StringComparison.Ordinal)) Directory.Delete(full, true);
}
