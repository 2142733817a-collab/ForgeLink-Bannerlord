using System;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace ForgeLink.TerrainEditorTrial
{
    // This only moves the camera in an isolated, disposable test editor.
    internal static class TrialCamera
    {
        public static void PositionAboveTerrain(Scene scene, float x, float y, Action<string> log)
        {
            float targetZ = scene.GetTerrainHeight(new Vec2(x, y));
            Vec2i nodes; float size; int layers, version;
            scene.GetTerrainData(out nodes, out size, out layers, out version);
            var backward = scene.LastFinalRenderCameraFrame.rotation.u;
            double length = Math.Sqrt(backward.x * backward.x + backward.y * backward.y + backward.z * backward.z);
            if (length < 0.1 || double.IsNaN(length)) throw new InvalidOperationException("The isolated camera direction is unavailable.");
            float fx = (float)(backward.x / length), fy = (float)(backward.y / length), fz = (float)(backward.z / length);
            float px = x, py = y, pz = targetZ + 15, ground = targetZ;
            bool aimed = false;
            for (int distance = 24; distance <= 120; distance += 4)
            {
                // Projection checks show that the editor camera looks along
                // negative u; f is the view's vertical axis, not its sightline.
                float cx = x + fx * distance, cy = y + fy * distance;
                if (cx < 0 || cy < 0 || cx >= nodes.X * size || cy >= nodes.Y * size) continue;
                float nearbyGround = scene.GetTerrainHeight(new Vec2(cx, cy));
                float cz = targetZ + 1 + fz * distance;
                if (float.IsNaN(nearbyGround) || float.IsInfinity(nearbyGround) || cz < nearbyGround + 6 || cz < targetZ + 3) continue;
                px = cx; py = cy; pz = cz; ground = nearbyGround; aimed = true; break;
            }
            if (!aimed)
            {
                // If the existing orientation cannot see the target from above
                // the ground, retain a safe overhead position and report that
                // framing has not been verified by the camera calculation.
                px = x; py = y; ground = targetZ; pz = targetZ + 15;
            }
            var current = scene.LastFinalRenderCameraPosition;
            MBEditor.ApplyDeltaToEditorCamera(new Vec3(px - current.x, py - current.y, pz - current.z));
            log("isolated camera request: target=(" + x + "," + y + "," + targetZ + "); direction=(" + fx + "," + fy + "," + fz +
                "); position=(" + px + "," + py + "," + pz + "); ground=" + ground + "; aimed=" + aimed);
        }

        public static void VerifyAboveTerrain(Scene scene, float targetX, float targetY, Action<string> log)
        {
            var position = scene.LastFinalRenderCameraPosition;
            Vec2i nodes; float size; int layers, version; scene.GetTerrainData(out nodes, out size, out layers, out version);
            if (position.x < 0 || position.y < 0 || position.x >= nodes.X * size || position.y >= nodes.Y * size)
                throw new InvalidOperationException("The isolated camera is outside the terrain.");
            float ground = scene.GetTerrainHeight(new Vec2(position.x, position.y));
            if (float.IsNaN(ground) || float.IsInfinity(ground) || position.z < ground + 3)
                throw new InvalidOperationException("The isolated camera is below or too close to the terrain.");
            var rotation = scene.LastFinalRenderCameraFrame.rotation;
            var view = MBEditor.GetEditorSceneView();
            var target = new Vec3(targetX, targetY, scene.GetTerrainHeight(new Vec2(targetX, targetY)) + 1);
            Vec2 targetScreen = view.WorldPointToScreenPoint(target);
            string Axis(Vec3 axis)
            {
                var positive = view.WorldPointToScreenPoint(new Vec3(position.x + axis.x * 20, position.y + axis.y * 20, position.z + axis.z * 20));
                var negative = view.WorldPointToScreenPoint(new Vec3(position.x - axis.x * 20, position.y - axis.y * 20, position.z - axis.z * 20));
                return "(" + axis.x + "," + axis.y + "," + axis.z + ") -> +(" + positive.x + "," + positive.y + "), -(" + negative.x + "," + negative.y + ")";
            }
            log("isolated camera above terrain: position=(" + position.x + "," + position.y + "," + position.z + "); ground=" + ground +
                "; targetScreen=(" + targetScreen.x + "," + targetScreen.y + "); side=" + Axis(rotation.s) +
                "; forward=" + Axis(rotation.f) + "; up=" + Axis(rotation.u));
            if (float.IsNaN(targetScreen.x) || float.IsInfinity(targetScreen.x) || float.IsNaN(targetScreen.y) || float.IsInfinity(targetScreen.y) ||
                Math.Abs(targetScreen.x - 0.5) > 0.15 || Math.Abs(targetScreen.y - 0.5) > 0.15)
                throw new InvalidOperationException("The isolated camera does not frame the edited target.");
        }
    }
}
