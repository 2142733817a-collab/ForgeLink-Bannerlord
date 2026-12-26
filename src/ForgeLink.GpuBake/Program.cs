using ForgeLink.Prt;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

[JsonSourceGenerationOptions(IncludeFields = true)]
[JsonSerializable(typeof(BakeRequest))]
internal partial class JobJson : JsonSerializerContext { }

internal static class Program
{
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static long checkAt, reportAt;
    static int last = -1;

    internal static void Progress(int percent, string label, bool force = false)
    {
        long ms = Clock.ElapsedMilliseconds;
        if (ms >= checkAt)
        {
            checkAt = ms + 90;
            if (File.Exists("cancel")) throw new OperationCanceledException();
        }
        percent = Math.Clamp(percent, 0, 100);
        if (force || (ms >= reportAt && (percent != last || ms >= reportAt + 1000)))
        {
            Console.WriteLine($"PRT\t{percent}\t{label}");
            last = percent;
            reportAt = ms + 120;
        }
    }

    public static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            if (args.Length != 2 || (args[0] != "--bake" && args[0] != "--inspect" && args[0] != "--probes"))
                throw new ArgumentException("请从 ForgeTools 的 PRT 面板启动 GPU 烘焙。");
            Directory.SetCurrentDirectory(Path.GetFullPath(args[1]));
            if (args[0] == "--probes")
            {
                EditablePrt.FromExisting();
                return 0;
            }
            var info = new FileInfo("request.json");
            if (!info.Exists || info.Length > 256L * 1024 * 1024) throw new InvalidDataException("场景快照无效。");
            using var source = info.OpenRead();
            var job = JsonSerializer.Deserialize(source, JobJson.Default.BakeRequest);
            if (job == null || job.Version != BakeRequest.Format || job.Levels.Length is < 1 or > 8 ||
                job.Mode is not ("Quick" or "Quality" or "Incremental") || job.Packages.Length == 0 ||
                job.Selection < 0 || job.Selection >= 1 << job.Levels.Length ||
                (job.Selection & (job.Selection - 1)) != 0 || job.Lights.Count > 4096)
                throw new InvalidDataException("版本、层级或灯光数量不受支持。");
            Progress(1, "正在读取场景", true);
            Console.WriteLine($"Scene={job.Scene}, mode={job.Mode}, selection={job.Selection}, draws={job.Draws.Count}, lamps={job.Lights.Count}");
            if (job.Terrain) Console.WriteLine($"Painted vegetation season={job.VegetationSeason}, variants={job.Vegetation.Count}");
            if (args[0] == "--inspect")
            {
                var xml = System.Xml.Linq.XElement.Load("scene.xscene");
                var nav = new Navigation(job.NavFaces);
                var grid = Grid.Choose(job, xml, nav, []);
                var world = new World(job, xml, Assets.Locate(job));
                using var tracer = new Tracer();
                world.Upload(tracer, World.LampBytes(job));
                var sources = nav.Sources(grid, job.Levels[0], world.Landscape);
                Console.WriteLine($"Sample positions {sources.Length / 16}.");
            }
            else
            {
                using var baker = new GpuBaker(job);
                baker.Run();
            }
            Console.WriteLine($"Elapsed {Clock.Elapsed.TotalSeconds:F3} s");
            return 0;
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("CANCEL");
            return 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            string reason = ex is NotSupportedException or SharpGen.Runtime.SharpGenException ?
                "GPU 需要支持 DXR 1.1 和着色器模型 6.5，请检查驱动和显存，或使用原版烘焙。" :
                ex.GetBaseException().Message;
            Console.WriteLine("ERROR\t" + reason.Replace('\n', ' ').Replace('\r', ' '));
            return 1;
        }
    }
}
