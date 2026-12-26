using System;
using System.Globalization;
using System.Runtime.InteropServices;

namespace ForgeLink.Editor
{
    // Measure with the same Qt font and logical pixels used by the editor.
    // The layout can grow. A long translation must not force its minimum width.
    internal static class QtCaption
    {
        [DllImport("Qt5Widgets.dll", EntryPoint = "?font@QWidget@@QEBAAEBVQFont@@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr Font(IntPtr widget);
        [DllImport("Qt5Gui.dll", EntryPoint = "??0QFontMetrics@@QEAA@AEBVQFont@@@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr Init(IntPtr metrics, IntPtr font);
        [DllImport("Qt5Gui.dll", EntryPoint = "??1QFontMetrics@@QEAA@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern void Destroy(IntPtr metrics);
        [DllImport("Qt5Gui.dll", EntryPoint = "?horizontalAdvance@QFontMetrics@@QEBAHAEBVQString@@H@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern int Advance(IntPtr metrics, ref IntPtr text, int length);
        [DllImport("Qt5Core.dll", EntryPoint = "?fromUtf16@QString@@SA?AV1@PEBGH@Z", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
        private static extern IntPtr FromUtf16(out IntPtr result, [MarshalAs(UnmanagedType.LPWStr)] string text, int length);
        [DllImport("Qt5Core.dll", EntryPoint = "??1QString@@QEAA@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern void DestroyString(ref IntPtr value);

        [DllImport("Qt5Gui.dll", EntryPoint = "??0QFont@@QEAA@AEBV0@@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr CopyFont(IntPtr target, IntPtr source);
        [DllImport("Qt5Gui.dll", EntryPoint = "??1QFont@@QEAA@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern void ReleaseFont(IntPtr font);
        [DllImport("Qt5Gui.dll", EntryPoint = "?setFamily@QFont@@QEAAXAEBVQString@@@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void Family(IntPtr font, ref IntPtr family);
        [DllImport("Qt5Widgets.dll", EntryPoint = "?setFont@QWidget@@QEAAXAEBVQFont@@@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void SetFont(IntPtr widget, IntPtr font);

        // Chinese Windows may select a fixed-width CJK fallback for Cyrillic.
        // Set the family on our own containers only, retaining the editor size.
        internal static void UseUiFont(IntPtr widget)
        {
            if (UiLanguage.Active == "zh-CN" || UiLanguage.Active == "ko" || UiLanguage.Active == "ja") return;
            var font = Marshal.AllocHGlobal(64);
            try
            {
                CopyFont(font, Font(widget));
                try
                {
                    const string face = "Segoe UI";
                    FromUtf16(out var name, face, face.Length);
                    try { Family(font, ref name); }
                    finally { DestroyString(ref name); }
                    SetFont(widget, font);
                }
                finally { ReleaseFont(font); }
            }
            finally { Marshal.FreeHGlobal(font); }
        }

        internal static string Fit(IntPtr widget, string text, int pixels)
        {
            return string.IsNullOrEmpty(text) ? "" : Measure(widget, w => Shorten(text, pixels, w));
        }

        internal static T Measure<T>(IntPtr widget, Func<Func<string, int>, T> measure)
        {
            IntPtr metrics = Marshal.AllocHGlobal(64);
            try
            {
                Init(metrics, Font(widget));
                try
                {
                    int Width(string value)
                    {
                        FromUtf16(out var s, value, value.Length);
                        try { return Advance(metrics, ref s, -1); }
                        finally { DestroyString(ref s); }
                    }
                    return measure(Width);
                }
                finally { Destroy(metrics); }
            }
            finally { Marshal.FreeHGlobal(metrics); }
        }

        // QLabel wraps at spaces. Give long file names and unbroken words
        // extra break opportunities without changing the underlying model.
        internal static string Wrap(IntPtr widget, string text, int pixels)
        {
            if (string.IsNullOrEmpty(text)) return text;
            return Measure(widget, width => System.Text.RegularExpressions.Regex.Replace(text, @"\S+", match =>
            {
                string token = match.Value;
                if (width(token) <= pixels) return token;
                var result = new System.Text.StringBuilder();
                var glyphs = StringInfo.GetTextElementEnumerator(token);
                int start = 0;
                while (glyphs.MoveNext())
                {
                    string glyph = glyphs.GetTextElement();
                    int index = glyphs.ElementIndex;
                    // Measure the shaped run too. Kerning and fallback glyphs
                    // can make a short word wider than this particular label.
                    if (index > start && width(token.Substring(start, index + glyph.Length - start)) > pixels)
                    {
                        result.Append('\u200B');
                        start = index;
                    }
                    result.Append(glyph);
                }
                return result.ToString();
            }));
        }

        internal static string Shorten(string text, int pixels, Func<string, int> width)
        {
            if (width(text) <= pixels) return text;
            if (width("…") > pixels) return "";
            var starts = StringInfo.ParseCombiningCharacters(text);
            int lo = 0, hi = starts.Length;
            while (lo + 1 < hi)
            {
                int mid = (lo + hi) / 2;
                if (width(text.Substring(0, starts[mid]) + "…") <= pixels) lo = mid;
                else hi = mid;
            }
            return text.Substring(0, starts[lo]) + "…";
        }
    }
}
