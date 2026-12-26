using ForgeLink.Prt;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using Path = System.IO.Path;

namespace ForgeLink.Editor
{
    internal static class PrtSnapshot
    {
        private static readonly HashSet<string> Ignore = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "negative_light_mesh", "torch_flame_base", "soft_border_column", "hard_border_column", "editor_cube",
            "light_outside_plane", "dirty_a"
        };

        private static float[] Point(Vec3 p) => new[] { p.x, p.y, p.z };

        // Entity enumeration is not perimeter order. Accept the engine's walk
        // loop only if it agrees with all current marker positions. In edit
        // mode the native list can be empty, stale or missing inset vertices.
        private static bool OrderStones(Scene scene, List<float[]> stones, bool soft)
        {
            if (stones.Count < 3 || stones.Count > 4096) return false;
            int n = soft ? scene.GetSoftBoundaryVertexCount() : scene.GetHardBoundaryVertexCount();
            if (n != stones.Count) return false;
            var remaining = new List<float[]>(stones);
            var ordered = new float[n][];
            for (int i = 0; i < n; i++)
            {
                var v = soft ? scene.GetSoftBoundaryVertex(i) : scene.GetHardBoundaryVertex(i);
                int index = remaining.FindIndex(p => Math.Abs(p[0] - v.x) < .001f && Math.Abs(p[1] - v.y) < .001f);
                if (index < 0) return false;
                ordered[i] = remaining[index];
                remaining.RemoveAt(index);
            }
            stones.Clear();
            stones.AddRange(ordered);
            return true;
        }

        // Keep the second live check sensitive to unsaved sculpting, changes
        // in the physics layer and painted vegetation while the worker runs.
        private static string TerrainState(Scene scene)
        {
            scene.GetTerrainData(out var nodes, out var size, out var layers, out var version);
            if (nodes.X < 1 || nodes.Y < 1 || (long)nodes.X * nodes.Y > 1024)
                throw new InvalidDataException("地形尺寸超出支持范围。");
            using (var hash = new SHA256Cng())
            using (var stream = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write))
            using (var writer = new System.IO.BinaryWriter(stream, Encoding.UTF8, true))
            {
                writer.Write(nodes.X); writer.Write(nodes.Y); writer.Write(size);
                writer.Write(layers); writer.Write(version); writer.Write(scene.GetFloraInstanceCount());
                long total = 0;
                for (int x = 0; x < nodes.X; x++)
                    for (int y = 0; y < nodes.Y; y++)
                    {
                        scene.GetTerrainNodeData(x, y, out int side, out _, out _, out _);
                        if (side < 2 || side > 1025 || (total += (long)side * side) > 30000000)
                            throw new InvalidDataException("地形采样分辨率超出范围。");
                        var z = scene.GetTerrainHeightData(x, y);
                        if (z == null || z.Length != side * side) throw new InvalidDataException("无法读取当前地形。");
                        var mat = scene.GetTerrainPhysicsMaterialIndexData(x, y);
                        int a = Buffer.ByteLength(z), b = mat == null ? 0 : Buffer.ByteLength(mat);
                        var bytes = new byte[a + b];
                        Buffer.BlockCopy(z, 0, bytes, 0, a);
                        if (b > 0) Buffer.BlockCopy(mat, 0, bytes, a, b);
                        writer.Write(side); writer.Write(b); writer.Write(bytes);
                    }
                writer.Flush();
                stream.FlushFinalBlock();
                return BitConverter.ToString(hash.Hash);
            }
        }

        // Animated children inherit their parent's changing transform. The editor
        // marks the mesh itself as DefaultStatic, even for a rotating mill or boat.
        private static bool Animated(GameEntity entity, Dictionary<UIntPtr, bool> known)
        {
            if (entity == null) return false;
            if (known.TryGetValue(entity.Pointer, out bool result)) return result;
            return known[entity.Pointer] = entity.HasScriptComponent("WaveFloater") ||
                entity.HasScriptComponent("WindMill") || entity.HasScriptComponent("path_navigator") ||
                entity.HasScriptComponent("Bird") || Animated(entity.Parent, known);
        }

        private static float[] Matrix(MatrixFrame m) => new[]
        {
            m.rotation.s.x, m.rotation.f.x, m.rotation.u.x, m.origin.x,
            m.rotation.s.y, m.rotation.f.y, m.rotation.u.y, m.origin.y,
            m.rotation.s.z, m.rotation.f.z, m.rotation.u.z, m.origin.z
        };

        private static void CaptureMesh(List<Surface> output, MetaMesh mesh, MatrixFrame parent, int bits, bool painted = false)
        {
            if (mesh == null || bits == 0) return;
            string name = mesh.GetName();
            if (string.IsNullOrEmpty(name) || Ignore.Contains(name)) return;
            var frame = parent.TransformToParent(mesh.Frame);
            int count = mesh.MeshCount;
            for (int k = 0; k < count; k++)
            {
                if ((mesh.GetLodMaskForMeshAtIndex(k) & 1) == 0) continue;
                var part = mesh.GetMeshAtIndex(k);
                if (part == null) continue;
                var mask = part.VisibilityMask;
                // Painted models are loaded as assets. They have no entity
                // visibility flags until instanced at the saved FLR2 transforms.
                if (!painted && ((mask & VisibilityMaskFlags.EditModeGameEntity) == 0 ||
                    (mask & VisibilityMaskFlags.EditModeHelpers) != 0)) continue;
                var mat = part.GetMaterial();
                if (mat != null && (mat.Flags & (MaterialFlags.NoModifyDepthBuffer | MaterialFlags.GbufferAlphaBlend)) != 0) continue;
                string shader = mat?.GetShader()?.Name;
                if (shader == "water" || shader == "deferred_negative_lighting_shader" ||
                    shader == "light_emitter_sprite" || shader == "pbr_translucent") continue;
                var texture = mat?.GetTexture(Material.MBTextureType.DiffuseMap);
                int faces = checked((int)part.GetFaceCount());
                if (faces <= 0) continue;
                output.Add(new Surface
                {
                    Model = name, Part = part.Name ?? "", Faces = faces, Mask = bits,
                    Frame = Matrix(frame.TransformToParent(part.GetLocalFrame())),
                    Diffuse = texture?.Name ?? "",
                    Cutout = Math.Min(255, Math.Max(0, (int)Math.Round((mat?.GetAlphaTestValue() ?? 0f) * 255)))
                });
            }
        }

        private static void CaptureVegetation(string path, string[] modules, BakeRequest request)
        {
            if (!File.Exists(path)) return;
            var required = new Dictionary<string, string>();
            using (var input = new System.IO.BinaryReader(File.OpenRead(path)))
            {
                if (input.BaseStream.Length <= 8) return;
                if (Encoding.ASCII.GetString(input.ReadBytes(4)) != "FLR2" || input.ReadInt32() != input.BaseStream.Length - 8)
                    throw new InvalidDataException("植被数据版本不受支持。");
                int count = input.ReadInt32();
                if (count < 0 || count > 1000000) throw new InvalidDataException("植被数量超出支持范围。");
                for (int i = 0; i < count; i++)
                {
                    int n = input.ReadInt32();
                    if (n < 1 || n > 1024) throw new InvalidDataException("植被名称长度异常。");
                    string name = Encoding.UTF8.GetString(input.ReadBytes(n));
                    int index = input.ReadInt32();
                    required[name + "#" + index] = name;
                    input.BaseStream.Position += 80;
                }
                if (input.BaseStream.Position != input.BaseStream.Length) throw new InvalidDataException("植被文件不完整。");
            }
            if (required.Count == 0) return;
            var variants = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var summer = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string dir in modules)
            {
                var xml = Path.Combine(dir, "ModuleData", "flora_kinds.xml");
                if (!File.Exists(xml)) continue;
                PrtVegetation.Collect(XElement.Load(xml), request.VegetationSeason, variants, summer);
            }
            foreach (var key in required.Keys)
            {
                if (!variants.TryGetValue(key, out string name) || string.IsNullOrEmpty(name)) continue;
                var list = new List<Surface>();
                CaptureMesh(list, MetaMesh.GetCopy(name, false, true), MatrixFrame.Identity, (1 << request.Levels.Length) - 1, true);
                if (list.Count == 0 && summer.TryGetValue(key, out var fallback) &&
                    !string.Equals(name, fallback, StringComparison.OrdinalIgnoreCase))
                    CaptureMesh(list, MetaMesh.GetCopy(fallback, false, true), MatrixFrame.Identity, (1 << request.Levels.Length) - 1, true);
                request.Vegetation[key] = list;
            }
        }

        internal static BakeRequest Take(Scene scene, string folder, string moduleDir, BakeChoice mode, bool all, string cacheBase)
        {
            var xml = XElement.Load(Path.Combine(folder, "scene.xscene"));
            string file = Path.Combine(folder, "prt_data.bin");
            var old = new List<PrtEntry>();
            if (File.Exists(file))
                using (var stream = File.OpenRead(file)) old = PrtEntry.ReadDirectory(stream);

            uint original = scene.GetUpgradeLevelMask();
            var levels = BakeLevel.Plan(xml, original, old.Select(x => x.Name).ToArray(), all, out int selection);
            if (!all && old.Count > 1 && old[0].Version == 3)
                throw new InvalidDataException("旧版多层级 PRT 需要先烘焙全部层级。");
            var dirs = PrtModules.ResourceRoots(moduleDir);
            Log.FileOnly("GPU 烘焙资源目录（加载顺序） " + string.Join(" | ", dirs));
            var job = new BakeRequest
            {
                Scene = scene.GetName(), Packages = dirs.Select(x => Path.Combine(x, "AssetPackages")).Where(Directory.Exists).ToArray(),
                Mode = mode.ToString(), Levels = levels, Selection = selection, CacheBase = cacheBase,
                Terrain = scene.ContainsTerrain, NavFaces = scene.GetNavMeshFaceCount()
            };
            if (job.Terrain != ((string)xml.Element("terrain")?.Attribute("enabled") == "true"))
                throw new InvalidDataException("地形设置已变化，请先保存地图。");
            var entities = new List<GameEntity>();
            scene.GetEntities(ref entities);
            int[] draws = new int[entities.Count], lights = new int[entities.Count];
            // Resolve complete parent/child visibility with the editor itself. Even
            // a single bake uses the stable bit order of the whole map for reuse.
            try
            {
                for (int j = 0; j < levels.Length; j++)
                {
                    if (scene.GetUpgradeLevelMask() != levels[j].Mask) scene.SetUpgradeLevelVisibility(levels[j].Mask);
                    if (scene.GetUpgradeLevelMask() != levels[j].Mask)
                        throw new InvalidOperationException("无法切换至所需层级，请保存后重开地图。");
                    for (int i = 0; i < entities.Count; i++)
                    {
                        var e = entities[i];
                        if (e.GetEditModeLevelVisibility()) lights[i] |= 1 << j;
                        if (e.IsVisibleIncludeParents()) draws[i] |= 1 << j;
                    }
                }
            }
            finally
            {
                if (scene.GetUpgradeLevelMask() != original) scene.SetUpgradeLevelVisibility(original);
            }
            var borders = new List<float[]>();
            var soft = new List<float[]>();
            var hard = new List<float[]>();
            var animated = new Dictionary<UIntPtr, bool>();
            for (int i = 0; i < entities.Count; i++)
            {
                var entity = entities[i];
                string prefab = entity.GetPrefabName();
                if (prefab == "prt_border_probe" || prefab == "border_soft" || prefab == "border_hard")
                {
                    var target = prefab == "border_soft" ? soft : prefab == "border_hard" ? hard : borders;
                    target.Add(Point(entity.GetGlobalFrame().origin));
                    continue;
                }
                var light = entity.GetLight();
                if (lights[i] != 0 && light != null && light.IsValid && light.Radius > 0 && !Animated(entity, animated))
                {
                    var position = entity.GetGlobalFrame().TransformToParent(light.Frame.origin);
                    job.Lights.Add(new Lamp
                    {
                        Position = Point(position), Color = Point(light.LightColor), Mask = lights[i],
                        Power = light.Intensity, Radius = light.Radius, Shadow = light.ShadowEnabled
                    });
                }
                int parts = entity.MultiMeshComponentCount;
                if (draws[i] == 0 || parts == 0 || Animated(entity, animated)) continue;
                var global = entity.GetGlobalFrame();
                for (int k = 0; k < parts; k++) CaptureMesh(job.Draws, entity.GetMetaMesh(k), global, draws[i]);
            }
            job.Borders = borders.ToArray();
            job.SoftOrdered = OrderStones(scene, soft, true);
            job.HardOrdered = OrderStones(scene, hard, false);
            job.SoftStones = soft.ToArray();
            job.HardStones = hard.ToArray();
            if (job.Terrain)
            {
                job.TerrainState = TerrainState(scene);
                job.VegetationSeason = PrtVegetation.Season(folder, xml, dirs);
                CaptureVegetation(Path.Combine(folder, "flora.bin"), dirs, job);
            }
            return job;
        }
    }
}
