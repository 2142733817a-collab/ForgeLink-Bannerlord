using System;
using Newtonsoft.Json.Linq;

namespace ForgeLink.Editor
{
    // The camera and target are local to one chat's actual oriented Box.
    // It never moves or changes the editor's camera.
    internal sealed class AiBoxCameraPlan
    {
        internal readonly double X, Y, Z, TargetX, TargetY, TargetZ, FovDegrees;
        private AiBoxCameraPlan(double[] camera, double[] target, double fov)
        { X = camera[0]; Y = camera[1]; Z = camera[2]; TargetX = target[0]; TargetY = target[1]; TargetZ = target[2]; FovDegrees = fov; }

        // One observation supplies four upper corners in one response. Each
        // view stays in this chat's rotated Box and aims toward its center.
        internal static AiBoxCameraPlan[] Overview(AiBounds box, JObject options = null, Func<double, double, double?> terrainHeight = null)
        {
            options = options ?? new JObject();
            double fov = options["fov"] == null ? 65 : Number(options["fov"]);
            if (fov < 35 || fov > 100) throw new ArgumentException("视角 fov 需在 35 至 100 度之间。");
            var target = new JArray(box.CenterX - .37 * box.UX, box.CenterY - .37 * box.UY, box.CenterZ - .37 * box.UZ);
            double? ground = terrainHeight?.Invoke(box.CenterX, box.CenterY);
            if (ground.HasValue && box.ContainsPoint(box.CenterX, box.CenterY, ground.Value + 1))
                target = new JArray(box.CenterX, box.CenterY, ground.Value + 1);
            var result = new AiBoxCameraPlan[4];
            for (int i = 0; i < result.Length; i++)
            {
                // Hills can put a geometric corner underground. Move the
                // viewpoint inward while remaining near the top of the Box.
                foreach (double distance in new[] { .42, .30, .18, .06, 0d })
                {
                    double s = i < 2 ? distance : -distance;
                    double f = i % 2 == 0 ? distance : -distance;
                    var camera = new JArray(box.CenterX + s * box.SX + f * box.FX + .42 * box.UX,
                        box.CenterY + s * box.SY + f * box.FY + .42 * box.UY,
                        box.CenterZ + s * box.SZ + f * box.FZ + .42 * box.UZ);
                    double? elevation = terrainHeight?.Invoke((double)camera[0], (double)camera[1]);
                    if (elevation.HasValue && (double)camera[2] < elevation.Value + .5) continue;
                    result[i] = Create(box, new JObject { ["camera"] = camera, ["target"] = target.DeepClone(), ["fov"] = fov });
                    break;
                }
                if (result[i] == null) throw new InvalidOperationException("Box 上方没有足够的地表以上观察空间；请调整观察位置或 Box 高度。");
                for (int previous = 0; previous < i; previous++)
                {
                    double dx = result[i].X - result[previous].X, dy = result[i].Y - result[previous].Y, dz = result[i].Z - result[previous].Z;
                    if (dx * dx + dy * dy + dz * dz < .0001)
                        throw new InvalidOperationException("Box 内没有足够空间生成四个不同观察点；可自行指定地表以上位置查看近景。");
                }
            }
            return result;
        }

        internal static AiBoxCameraPlan Create(AiBounds box, JObject arguments)
        {
            arguments = arguments ?? new JObject();
            double[] camera, target;
            bool hasCamera = arguments["camera"] != null && arguments["camera"].Type != JTokenType.Null;
            bool hasTarget = arguments["target"] != null && arguments["target"].Type != JTokenType.Null;
            if (hasCamera != hasTarget) throw new ArgumentException("请同时提供观察位置 camera 和目标 target，或都不填写。");
            if (hasCamera)
            {
                camera = Point(arguments["camera"]); target = Point(arguments["target"]);
            }
            else
            {
                // Stay inside even a rotated or tilted box. Prefer a high,
                // oblique view toward the lower center on the first look.
                camera = new[] { box.CenterX + .42 * (box.FX + box.UX), box.CenterY + .42 * (box.FY + box.UY), box.CenterZ + .42 * (box.FZ + box.UZ) };
                target = new[] { box.CenterX - .37 * box.UX, box.CenterY - .37 * box.UY, box.CenterZ - .37 * box.UZ };
            }
            if (!box.ContainsPoint(camera[0], camera[1], camera[2]) || !box.ContainsPoint(target[0], target[1], target[2]))
                throw new ArgumentException("观察位置和目标都必须位于本对话 Box 的真实范围内。");
            double dx = camera[0] - target[0], dy = camera[1] - target[1], dz = camera[2] - target[2];
            if (dx * dx + dy * dy + dz * dz < .04) throw new ArgumentException("观察位置与目标距离过近。");
            double fov = arguments["fov"] == null ? 65 : Number(arguments["fov"]);
            if (fov < 35 || fov > 100) throw new ArgumentException("视角 fov 需在 35 至 100 度之间。");
            return new AiBoxCameraPlan(camera, target, fov);
        }

        private static double[] Point(JToken value)
        {
            if (!(value is JArray array) || array.Count != 3) throw new ArgumentException("观察坐标需要三个数字 [x,y,z]。");
            return new[] { Number(array[0]), Number(array[1]), Number(array[2]) };
        }
        private static double Number(JToken value)
        {
            if (value == null || (value.Type != JTokenType.Integer && value.Type != JTokenType.Float)) throw new ArgumentException("观察参数必须是有效数字。");
            double number = (double)value;
            if (double.IsNaN(number) || double.IsInfinity(number) || Math.Abs(number) > 1000000) throw new ArgumentException("观察参数超出有效范围。");
            return number;
        }
    }
}
