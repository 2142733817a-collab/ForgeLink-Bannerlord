using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;

// PRT and terrain planes are numeric data. Do not use a display decoder that
// gamma-corrects, premultiplies or reduces them to eight bits per sample.
internal static class GrayPng
{
    static ReadOnlySpan<byte> Signature => [137, 80, 78, 71, 13, 10, 26, 10];
    static readonly uint[] Table = Enumerable.Range(0, 256).Select(n =>
    {
        uint v = (uint)n;
        for (int i = 0; i < 8; i++) v = (v >> 1) ^ ((v & 1) != 0 ? 0xedb88320u : 0);
        return v;
    }).ToArray();

    static uint Crc(ReadOnlySpan<byte> tag, ReadOnlySpan<byte> data)
    {
        uint c = uint.MaxValue;
        foreach (byte b in tag) c = Table[(byte)(b ^ c)] ^ (c >> 8);
        foreach (byte b in data) c = Table[(byte)(b ^ c)] ^ (c >> 8);
        return ~c;
    }

    static void Chunk(BinaryWriter w, ReadOnlySpan<byte> tag, ReadOnlySpan<byte> bytes)
    {
        w.Write(BinaryPrimitives.ReverseEndianness(bytes.Length));
        w.Write(tag);
        w.Write(bytes);
        w.Write(BinaryPrimitives.ReverseEndianness(Crc(tag, bytes)));
    }

    internal static void WriteSized(BinaryWriter w, int width, int height, ushort[] pixels)
    {
        if (pixels.Length != checked(width * height)) throw new InvalidDataException("PNG 尺寸异常。");
        long begin = w.BaseStream.Position;
        w.Write(0);
        w.Write(Signature);
        Span<byte> head = stackalloc byte[13];
        head.Clear();
        BinaryPrimitives.WriteInt32BigEndian(head, width);
        BinaryPrimitives.WriteInt32BigEndian(head[4..], height);
        head[8] = 16;
        Chunk(w, "IHDR"u8, head);
        using var result = new MemoryStream();
        // Batch complete, unfiltered rows. A city can have millions of rows.
        int stride = checked(width * 2 + 1), rows = Math.Clamp(131072 / stride, 1, height);
        var block = ArrayPool<byte>.Shared.Rent(rows * stride);
        try
        {
            using var deflate = new ZLibStream(result, CompressionLevel.Fastest, true);
            for (int y = 0; y < height; y += rows)
            {
                int count = Math.Min(rows, height - y);
                for (int j = 0; j < count; j++)
                {
                    block[j * stride] = 0;
                    var row = MemoryMarshal.Cast<byte, ushort>(block.AsSpan(j * stride + 1, width * 2));
                    BinaryPrimitives.ReverseEndianness(pixels.AsSpan((y + j) * width, width), row);
                }
                deflate.Write(block, 0, count * stride);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(block); }
        Chunk(w, "IDAT"u8, result.GetBuffer().AsSpan(0, (int)result.Length));
        Chunk(w, "IEND"u8, []);
        long end = w.BaseStream.Position;
        w.BaseStream.Position = begin;
        w.Write(checked((int)(end - begin - 4)));
        w.BaseStream.Position = end;
    }

    static int Paeth(int a, int b, int c)
    {
        int x = Math.Abs(b - c), y = Math.Abs(a - c), z = Math.Abs(a + b - c * 2);
        return x <= y && x <= z ? a : y <= z ? b : c;
    }

    public static ushort[] Decode(ReadOnlySpan<byte> data, int depth, out int width, out int height,
                                  int maxWidth = 1025, int maxHeight = 1025, bool validateOnly = false)
    {
        if (!data.StartsWith(Signature)) throw new InvalidDataException("PNG 文件头损坏。");
        data = data[8..];
        width = height = 0;
        using var buffer = new MemoryStream();
        while (true)
        {
            if (data.Length < 12) throw new EndOfStreamException();
            int size = BinaryPrimitives.ReadInt32BigEndian(data);
            if (size < 0 || size > data.Length - 12) throw new InvalidDataException("PNG 数据不完整。");
            var tag = data.Slice(4, 4);
            var body = data.Slice(8, size);
            if (BinaryPrimitives.ReadUInt32BigEndian(data[(8 + size)..]) != Crc(tag, body))
                throw new InvalidDataException("PNG 校验失败。");
            data = data[(12 + size)..];
            if (tag.SequenceEqual("IHDR"u8))
            {
                if (width != 0 || size != 13 || body[8] != depth || BinaryPrimitives.ReadUInt32LittleEndian(body[9..]) != 0)
                    throw new InvalidDataException("PNG 灰度格式不受支持。");
                width = BinaryPrimitives.ReadInt32BigEndian(body);
                height = BinaryPrimitives.ReadInt32BigEndian(body[4..]);
                if (width < 1 || height < 1 || width > maxWidth || height > maxHeight)
                    throw new InvalidDataException("PNG 分辨率超出范围。");
            }
            else if (tag.SequenceEqual("IDAT"u8)) buffer.Write(body);
            else if (tag.SequenceEqual("IEND"u8)) break;
        }
        if (width == 0 || !data.IsEmpty) throw new InvalidDataException("PNG 结束标记异常。");
        buffer.Position = 0;
        using var z = new ZLibStream(buffer, CompressionMode.Decompress);
        int bpp = depth / 8;
        if (validateOnly)
        {
            int stride = checked(width * bpp + 1), rows = Math.Clamp(131072 / stride, 1, height);
            var block = ArrayPool<byte>.Shared.Rent(rows * stride);
            try
            {
                for (int y = 0; y < height; y += rows)
                {
                    int count = Math.Min(rows, height - y);
                    z.ReadExactly(block.AsSpan(0, stride * count));
                    for (int j = 0; j < count; j++)
                        if (block[j * stride] != 0) throw new InvalidDataException("PRT 图层行标记异常。");
                }
                if (z.ReadByte() != -1) throw new InvalidDataException("PNG 解码长度不符。");
                return [];
            }
            finally { ArrayPool<byte>.Shared.Return(block); }
        }
        var row = new byte[checked(width * bpp)];
        var prev = new byte[row.Length];
        var result = new ushort[checked(width * height)];
        for (int y = 0; y < height; y++)
        {
            int filter = z.ReadByte();
            z.ReadExactly(row);
            if (filter != 0)
                for (int x = 0; x < row.Length; x++)
                {
                    int a = x >= bpp ? row[x - bpp] : 0, b = prev[x], c = x >= bpp ? prev[x - bpp] : 0;
                    int offset = filter switch
                    {
                        1 => a, 2 => b, 3 => (a + b) >> 1, 4 => Paeth(a, b, c),
                        _ => throw new InvalidDataException("PNG 过滤方式无效。")
                    };
                    row[x] = unchecked((byte)(row[x] + offset));
                }
            for (int x = 0; x < width; x++)
                result[y * width + x] = depth == 8 ? row[x] : BinaryPrimitives.ReadUInt16BigEndian(row.AsSpan(x * 2));
            (row, prev) = (prev, row);
        }
        if (z.ReadByte() != -1) throw new InvalidDataException("PNG 解码长度不符。");
        return result;
    }
}
