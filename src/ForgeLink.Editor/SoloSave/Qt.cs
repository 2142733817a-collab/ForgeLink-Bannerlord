using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using static System.IntPtr;

namespace ForgeLink.Editor.SoloSave
{
    internal static partial class Qt
    {
        [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr malloc(UIntPtr bytes);
        [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern void free(IntPtr pointer);
        [DllImport("kernel32.dll")] internal static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string library);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint id, WindowVisitor visit, IntPtr arg);
        private delegate bool WindowVisitor(IntPtr hwnd, IntPtr arg);

        internal static bool Ready => GetModuleHandle(Core) != Zero && GetModuleHandle(Widgets) != Zero;

        internal static void Verify(string bin)
        {
            if (IntPtr.Size != 8) throw new NotSupportedException("仅支持 64 位编辑器");
            VerifyFile(Path.Combine(bin, Core), "35F7E20E8E0A58A9C6C7D4D9821E1511D82BEB5C3D5D0B4931E3B4A009F7A5EF");
            VerifyFile(Path.Combine(bin, Widgets), "400263BC067522C37BF01694277846BC747FA50C01849B2EE5B4E2B37CEACA97");
        }

        private static void VerifyFile(string path, string expected)
        {
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(path))
                if (BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "") != expected)
                    throw new NotSupportedException("编辑器 Qt 版本不匹配，已停用自动保存组件");
        }

        internal static bool GuiThread()
        {
            IntPtr app = Application();
            return app != Zero && OwnerThread(app) == CurrentThread();
        }

        // Qt children own their allocation after construction. Qt's release build and
        // the editor both use the dynamic Universal CRT. No managed Qt wrappers or
        // native widget pointers are cached across event-loop iterations.
        internal static IntPtr Create(Func<IntPtr, IntPtr> ctor)
        {
            var block = malloc((UIntPtr)4096);
            if (block == Zero) throw new OutOfMemoryException();
            try
            {
                var obj = ctor(block);
                if (obj == Zero) throw new InvalidOperationException("Qt 控件初始化失败");
                return obj;
            }
            catch { free(block); throw; }
        }

        internal delegate void Setter(IntPtr obj, ref IntPtr text);
        internal delegate IntPtr Getter(IntPtr obj, out IntPtr text);

        internal static void Set(IntPtr obj, string text, Setter write)
        {
            FromUtf16(out var value, text, text.Length);
            try { write(obj, ref value); }
            finally { DestroyString(ref value); }
        }

        internal static string Get(IntPtr obj, Getter read)
        {
            read(obj, out var data);
            if (data == Zero) return "";
            try
            {
                int length = Marshal.ReadInt32(data, 4);
                if (length == 0) return "";
                if (length < 0 || length > 65536) throw new InvalidDataException("Qt 字符串长度异常");
                return Marshal.PtrToStringUni(new IntPtr(data.ToInt64() + Marshal.ReadInt64(data, 16)), length);
            }
            finally { DestroyString(ref data); }
        }

        internal static void Connect(IntPtr sender, string signal, IntPtr receiver, string slot)
        {
            ConnectRaw(out var connection, sender, "2" + signal, receiver, "1" + slot, 0);
            if (connection == Zero) throw new InvalidOperationException(signal + " → " + slot);
            DestroyConnection(ref connection); // Connections themselves belong to sender/receiver.
        }

        internal static IEnumerable<IntPtr> Children(IntPtr obj)
        {
            var list = ChildrenRef(obj);
            if (list == Zero) yield break;
            var data = Marshal.ReadIntPtr(list);
            if (data == Zero) yield break;
            int first = Marshal.ReadInt32(data, 8), end = Marshal.ReadInt32(data, 12);
            if (first < 0 || end < first || end > Marshal.ReadInt32(data, 4) || end - first > 8192)
                throw new InvalidDataException("Qt 子控件列表异常");
            for (int i = first; i < end; ++i)
            {
                var child = Marshal.ReadIntPtr(data, 16 + i * IntPtr.Size);
                if (child != Zero) yield return child;
            }
        }

        internal static IntPtr Child(IntPtr parent, string type, string name = null)
        {
            foreach (var child in Children(parent))
                if (Inherits(child, type) && (name == null || Get(child, ObjectName) == name)) return child;
            return Zero;
        }

        private static IntPtr MenuBar(IntPtr root)
        {
            var menu = MenuWidget(root); // menuBar() could replace the editor's custom host.
            if (menu == Zero) return Zero;
            if (Inherits(menu, "QMenuBar")) return menu;
            var queue = new Queue<IntPtr>();
            queue.Enqueue(menu);
            for (int i = 0; i < 256 && queue.Count > 0; ++i)
                foreach (var child in Children(queue.Dequeue()))
                {
                    if (Inherits(child, "QMenuBar")) return child;
                    if (Inherits(child, "QWidget") && !Inherits(child, "QMenu")) queue.Enqueue(child);
                }
            return Zero;
        }

        // Read the actual visual order. A QAction may be parented to a QMenu or
        // a plugin, so QObject::children order need not equal the menu order.
        internal static List<IntPtr> Actions(IntPtr bar)
        {
            var result = new List<IntPtr>();
            var p = new Point { Y = Height(bar) / 2 };
            int width = Math.Min(Width(bar), 16384);
            for (; p.X < width; p.X += 5)
            {
                var action = ActionAt(bar, ref p);
                if (action != Zero && (result.Count == 0 || action != result[result.Count - 1])) result.Add(action);
            }
            return result;
        }

        internal static int HelpIndex(List<IntPtr> actions)
        {
            for (int i = 0; i < actions.Count; ++i)
            {
                string text = Get(actions[i], ActionText).Replace("&", "").Trim();
                if (text.EndsWith("(H)", StringComparison.OrdinalIgnoreCase))
                    text = text.Substring(0, text.Length - 3).TrimEnd();
                if (UiLanguage.Matches(text, "Help", "帮助") || text.Equals("Help", StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }

        // Only an HWND is retained. Resolve Qt's current object graph each time.
        private static IntPtr lastWindow;
        internal static bool Editor(out IntPtr root, out IntPtr bar)
        {
            root = bar = Zero;
            if (!GuiThread()) return false;
            uint thread = GetCurrentThreadId();
            if (lastWindow != Zero && GetWindowThreadProcessId(lastWindow, out _) == thread
                && FromHandle(lastWindow, out root, out bar)) return true;

            var handles = new List<IntPtr>();
            EnumThreadWindows(thread, (h, _) => { handles.Add(h); return true; }, Zero);
            foreach (var h in handles)
                if (FromHandle(h, out root, out bar) && HelpIndex(Actions(bar)) >= 0)
                {
                    lastWindow = h;
                    return true;
                }
            lastWindow = root = bar = Zero;
            return false;
        }

        private static bool FromHandle(IntPtr h, out IntPtr root, out IntPtr bar)
        {
            root = FindWidget(new UIntPtr(unchecked((ulong)h.ToInt64())));
            bar = Zero;
            if (root == Zero || !Inherits(root, "QMainWindow") || !Visible(root)) return false;
            bar = MenuBar(root);
            return bar != Zero && Visible(bar);
        }

        internal static void Warn(IntPtr root, string message)
        {
            var status = Child(root, "QStatusBar");
            if (status != Zero) Set(status, UiLanguage.T(message), (IntPtr obj, ref IntPtr text) => Status(obj, ref text, 12000));
        }
    }
}
