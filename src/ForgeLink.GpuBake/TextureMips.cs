using System;

// A TPAC pixel segment may contain a single level or only the last levels
// of the declared chain. A winter shrub, for example, stops at 128x128.
internal static class TextureMips
{
    internal static bool Pick(int width, int height, int unit, int declared, long size,
        out int w, out int h, out int offset, out int bytes, int maxSide = 128)
    {
        w = h = offset = bytes = 0;
        if (width < 1 || width > 16384 || height < 1 || height > 16384 ||
            (unit != 4 && unit != 8 && unit != 16) || size < 1 || maxSide < 1) return false;
        int full = 1;
        for (int n = Math.Max(width, height); n > 1; n >>= 1) full++;
        int X(int i) => Math.Max(1, width >> i);
        int Y(int i) => Math.Max(1, height >> i);
        int Length(int i) => unit == 4 ? X(i) * Y(i) * 4 : ((X(i) + 3) / 4) * ((Y(i) + 3) / 4) * unit;
        int FindTail(int end)
        {
            long sum = 0;
            for (int i = end - 1; i >= 0; i--)
            {
                sum += Length(i);
                if (sum == size) return i;
                if (sum > size) break;
            }
            return -1;
        }
        int levels = declared >= 1 && declared <= full ? declared : full;
        int start = FindTail(levels);
        // Older exporters occasionally wrote a complete pyramid even when
        // its count was absent or shorter. Keep the previously valid layout.
        if (start < 0 && levels != full)
        {
            levels = full;
            start = FindTail(levels);
        }
        if (start < 0)
        {
            start = 0;
            while (start < full && Length(start) != size) start++;
            if (start == full) return false;
            levels = start + 1;
        }
        while (start + 1 < levels && Math.Max(X(start), Y(start)) > maxSide)
            offset = checked(offset + Length(start++));
        w = X(start); h = Y(start); bytes = Length(start);
        return (long)w * h <= 16777216 && offset <= size - bytes;
    }
}
