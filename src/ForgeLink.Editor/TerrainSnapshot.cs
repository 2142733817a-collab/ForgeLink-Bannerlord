using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using ForgeLink.Protocol;
using TaleWorlds.Engine;
using TaleWorlds.Library;

namespace ForgeLink.Editor
{
    // Captures only the public runtime height data. It is not a complete
    // serialization of editable terrain, materials, vegetation or navigation.
    internal sealed class TerrainSnapshot
    {
        private const int MaxNodes = 256;
        private const int MaxTotalSamples = 8 * 1024 * 1024;
        internal sealed class Node
        {
            public int X, Y, Side;
            public float MinHeight, MaxHeight;
            public float[] Heights;
            public Node Clone() => new Node { X = X, Y = Y, Side = Side, MinHeight = MinHeight, MaxHeight = MaxHeight, Heights = (float[])Heights.Clone() };
        }
        public int NodesX { get; private set; }
        public int NodesY { get; private set; }
        public float NodeSize { get; private set; }
        public int LayerCount { get; private set; }
        public int LayerVersion { get; private set; }
        private Node[] nodes;

        public static TerrainSnapshot Capture(Scene scene)
        {
            if (scene == null || scene.Pointer == UIntPtr.Zero || !scene.ContainsTerrain)
                throw new InvalidOperationException("当前场景没有可读取的地形。");
            Vec2i dimension; float size; int layers, version;
            scene.GetTerrainData(out dimension, out size, out layers, out version);
            if (dimension.X < 1 || dimension.Y < 1 || (long)dimension.X * dimension.Y > MaxNodes ||
                !Finite(size) || size <= 0 || layers < 0 || layers > 256)
                throw new InvalidDataException("地形维度超出当前同步范围。");
            var result = new TerrainSnapshot { NodesX = dimension.X, NodesY = dimension.Y, NodeSize = size,
                LayerCount = layers, LayerVersion = version, nodes = new Node[dimension.X * dimension.Y] };
            int total = 0;
            for (int x = 0; x < result.NodesX; x++) for (int y = 0; y < result.NodesY; y++)
            {
                int side; float step, min, max;
                scene.GetTerrainNodeData(x, y, out side, out step, out min, out max);
                long count = (long)side * side;
                if (side < 2 || side > TerrainPatch.MaxAxisVertices || count > MaxTotalSamples - total ||
                    !Finite(step) || step <= 0 || !Finite(min) || !Finite(max) || min > max)
                    throw new InvalidDataException("地形节点分辨率或高度范围不受支持。");
                float[] heights = scene.GetTerrainHeightData(x, y);
                if (heights == null || heights.Length != count) throw new InvalidDataException("地形高度数据长度不一致。");
                foreach (float value in heights) if (!Finite(value)) throw new InvalidDataException("地形高度含无效数值。");
                total += heights.Length;
                result.nodes[x * result.NodesY + y] = new Node { X = x, Y = y, Side = side, MinHeight = min, MaxHeight = max, Heights = heights };
            }
            return result;
        }
        public Node Get(int x, int y)
        {
            if (x < 0 || x >= NodesX || y < 0 || y >= NodesY) throw new InvalidDataException("地形节点坐标无效。");
            return nodes[x * NodesY + y];
        }
        public TerrainSnapshot Clone()
        {
            var result = new TerrainSnapshot { NodesX = NodesX, NodesY = NodesY, NodeSize = NodeSize,
                LayerCount = LayerCount, LayerVersion = LayerVersion, nodes = new Node[nodes.Length] };
            for (int i = 0; i < nodes.Length; i++) result.nodes[i] = nodes[i].Clone();
            return result;
        }
        public void RequireSameGeometry(TerrainSnapshot other)
        {
            if (other == null || NodesX != other.NodesX || NodesY != other.NodesY || NodeSize != other.NodeSize ||
                LayerCount != other.LayerCount || LayerVersion != other.LayerVersion)
                throw new InvalidDataException("双方地形结构不一致，不能同步。");
            for (int i = 0; i < nodes.Length; i++)
                if (nodes[i].Side != other.nodes[i].Side) throw new InvalidDataException("双方地形采样分辨率不一致，不能同步。");
        }
        public string Fingerprint()
        {
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Terrain fingerprints require little-endian floats.");
            using (var sha = SHA256.Create())
            using (var crypto = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write))
            using (var writer = new System.IO.BinaryWriter(crypto, Encoding.UTF8, true))
            {
                writer.Write(1); writer.Write(NodesX); writer.Write(NodesY); writer.Write(NodeSize); writer.Write(LayerCount); writer.Write(LayerVersion);
                foreach (var node in nodes)
                {
                    writer.Write(node.X); writer.Write(node.Y); writer.Write(node.Side);
                    writer.Write(node.MinHeight); writer.Write(node.MaxHeight);
                    var bytes = new byte[node.Heights.Length * sizeof(float)];
                    Buffer.BlockCopy(node.Heights, 0, bytes, 0, bytes.Length);
                    writer.Write(bytes);
                }
                writer.Flush(); crypto.FlushFinalBlock();
                return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
            }
        }
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
