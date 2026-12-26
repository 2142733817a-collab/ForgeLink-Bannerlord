using ForgeLink.Editor;

static void Check(bool value, string message) { if (!value) throw new Exception(message); }
string parent = Path.GetFullPath(Path.GetTempPath());
string root = Path.Combine(parent, "ForgeLinkTerrainTemplates_" + Guid.NewGuid().ToString("N"));
try
{
    string moduleData = Path.Combine(root, "Native", "ModuleData"); Directory.CreateDirectory(moduleData);
    string file = Path.Combine(moduleData, "terrain_materials.xml");
    File.WriteAllText(file, "<terrain_materials>" +
        "<terrain_material name='rock_cliff' physics_material='stone'><textures><texture type='diffusemap' name='rock_d'/></textures><meshes/></terrain_material>" +
        "<terrain_material name='grass' is_flora_layer='true'><textures><texture type='diffusemap' name='grass_d'/></textures></terrain_material>" +
        "<terrain_material name='trees'><textures><texture type='diffusemap' name='trees_d'/></textures><meshes><mesh name='tree'/></meshes></terrain_material>" +
        "<terrain_material name='grid'><textures><texture type='diffusemap' name='editor_grid_8'/></textures></terrain_material>" +
        "<terrain_material name='dupe'><textures><texture type='diffusemap' name='one'/></textures></terrain_material>" +
        "<terrain_material name='dupe'><textures><texture type='diffusemap' name='two'/></textures></terrain_material>" +
        "</terrain_materials>");
    var entries = AiTerrainTemplateCatalog.Search(root, "");
    Check(entries.Length == 1 && entries[0].Name == "rock_cliff" && entries[0].Diffuse == "rock_d" && entries[0].Physics == "stone",
        "The catalog must exclude flora, mesh scatter, editor grids and ambiguous templates.");
    Check(AiTerrainTemplateCatalog.Search(root, "STONE").Length == 1 && AiTerrainTemplateCatalog.Find(root, "rock_cliff") != null,
        "An actual searched material must be discoverable by physics and available for creation.");
    Check(AiTerrainTemplateCatalog.Find(root, "../rock_cliff") == null && AiTerrainTemplateCatalog.Find(root, "grass") == null,
        "Unknown and unsafe material names must not be accepted.");
    File.AppendAllText(file, " "); bool stale = false;
    try { AiTerrainTemplateCatalog.Find(root, "rock_cliff"); } catch (InvalidOperationException) { stale = true; }
    Check(stale, "The material catalog must reject a changed source until searched again.");
    File.WriteAllText(file, "<!DOCTYPE terrain_materials [<!ENTITY x SYSTEM 'file:///not-allowed'>]><terrain_materials>&x;</terrain_materials>");
    bool unsafeXml = false;
    try { AiTerrainTemplateCatalog.Search(root, ""); } catch (System.Xml.XmlException) { unsafeXml = true; }
    Check(unsafeXml, "Material templates must not expand XML entities.");
    const string nativeRoot = @"F:\steam\steamapps\common\Mount & Blade II Bannerlord\Modules";
    string nativeMaterials = Path.Combine(nativeRoot, "Native", "ModuleData", "terrain_materials.xml");
    if (File.Exists(nativeMaterials))
    {
        Check(AiTerrainTemplateCatalog.Search(nativeRoot, "rock_cliff").Any(item => item.Diffuse == "rock_cliff_b_d"),
            "The installed Native rock template should be recognized.");
        File.Copy(nativeMaterials, file, true);
        AiScatterPreset.Verify(root);
        File.AppendAllText(file, " ");
        bool changedPreset = false;
        try { AiScatterPreset.Verify(root); } catch (InvalidOperationException) { changedPreset = true; }
        Check(changedPreset, "An unverified scatter template must be rejected before any editor mutation.");
        File.Copy(nativeMaterials, file, true);
        string otherData = Path.Combine(root, "Other", "ModuleData"); Directory.CreateDirectory(otherData);
        File.WriteAllText(Path.Combine(otherData, "terrain_materials.xml"),
            "<terrain_materials><terrain_material name='flora_habitat_a'/></terrain_materials>");
        bool duplicatePreset = false;
        try { AiScatterPreset.Verify(root); } catch (InvalidOperationException) { duplicatePreset = true; }
        Check(duplicatePreset, "An overridden scatter template must be rejected before any editor mutation.");
    }
    Console.WriteLine("PASS: terrain material discovery rejects unsafe, stale and ambiguous templates");
}
finally
{
    string resolved = Path.GetFullPath(root);
    if (resolved.StartsWith(parent.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
        Path.GetFileName(resolved).StartsWith("ForgeLinkTerrainTemplates_", StringComparison.Ordinal) && Directory.Exists(resolved))
        Directory.Delete(resolved, true);
}
