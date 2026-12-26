using System;
using System.Runtime.InteropServices;
using static System.IntPtr;

namespace ForgeLink.Editor.SoloSave
{
    // The native save owns its task, modal wait, event pump and error reporting.
    // Only the visual presentation of its progress widget changes. Never detach
    // the editor's task, dismiss a dialog or resume editing during serialization.
    internal static class QuietProgress
    {
        private const int EventNotify = 0, Polish = 75, Show = 17;
        internal const int DontShowOnScreen = 103;
        private const int ShowWithoutActivating = 98;
        private static readonly Qt.Notify Observer = Observe;
        private static volatile uint owner;
        private static bool hidden, unavailable;
        [ThreadStatic] private static bool inspecting;

        internal static bool Save(bool quiet, Func<bool> request, out bool suppressed)
        {
            suppressed = false;
            if (!quiet || unavailable || owner != 0 || !Qt.GuiThread()) return request();
            hidden = false;
            bool registered = Qt.RegisterCallback(EventNotify, Observer);
            if (!registered) return request();
            owner = Qt.GetCurrentThreadId();
            try { return request(); }
            finally
            {
                owner = 0;
                if (!Qt.UnregisterCallback(EventNotify, Observer)) unavailable = true;
                suppressed = hidden;
            }
        }

        private static bool Observe(IntPtr args)
        {
            if (owner == 0 || owner != Qt.GetCurrentThreadId() || inspecting || hidden || args == Zero) return false;
            try
            {
                inspecting = true;
                var evt = Marshal.ReadIntPtr(args, IntPtr.Size);
                if (evt == Zero) return false;
                int type = Qt.EventType(evt);
                if (type != Polish && type != Show) return false;
                var widget = Marshal.ReadIntPtr(args);
                if (widget == Zero || !Qt.Inherits(widget, "QDialog") || Qt.Inherits(widget, "QMessageBox")) return false;
                string title = Qt.Get(widget, Qt.WindowTitle).Trim();
                if (!UiLanguage.Matches(title, "Scene Saving", "正在保存场景")) return false;
                if (Qt.Child(widget, "QProgressBar") == Zero) return false;
                Qt.SetAttribute(widget, ShowWithoutActivating, true);
                Qt.SetAttribute(widget, DontShowOnScreen, true);
                hidden = Qt.TestAttribute(widget, DontShowOnScreen);
            }
            catch (Exception) { /* An unknown dialog must remain visible. */ }
            finally { inspecting = false; }
            return false; // Never consume Qt events.
        }
    }
}
