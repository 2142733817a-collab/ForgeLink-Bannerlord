using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ForgeLink.Editor
{
    internal enum NavigationMode { Default, Locked, Available, Editing }

    internal static partial class NativeToolbarGuard
    {
        // The original widget AND action stay disabled pending the server's
        // grant. A checkable sibling at the same toolbar location requests the
        // lease. It has no connection to the engine's edit-mode signal.
        private const string RequestName = "ForgeTools.NavigationRequest";
        private static NavigationMode navigationMode;
        private static Action requestNavigation, finishNavigation;
        private static Func<bool> navigationToolActive;
        private static bool requestVisible, enterTool, enteredTool;
        private static long enterDeadline;
        private const string Widgets = "Qt5Widgets.dll";
        [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr malloc(UIntPtr size);
        [DllImport(Widgets, EntryPoint = "??0QToolButton@@QEAA@PEAVQWidget@@@Z")]
        private static extern IntPtr NewToolButton(IntPtr memory, IntPtr parent);
        [DllImport(Widgets, EntryPoint = "?parentWidget@QWidget@@QEBAPEAV1@XZ")]
        private static extern IntPtr ParentWidget(IntPtr widget);
        [DllImport(Widgets, EntryPoint = "?geometry@QWidget@@QEBAAEBVQRect@@XZ")]
        private static extern IntPtr Geometry(IntPtr widget);
        [DllImport(Widgets, EntryPoint = "?setGeometry@QWidget@@QEAAXAEBVQRect@@@Z")]
        private static extern void SetGeometry(IntPtr widget, IntPtr rect);
        [DllImport(Widgets, EntryPoint = "?setAutoRaise@QToolButton@@QEAAX_N@Z")]
        private static extern void AutoRaise(IntPtr widget, [MarshalAs(UnmanagedType.I1)] bool value);
        [DllImport(Widgets, EntryPoint = "?setCheckable@QAbstractButton@@QEAAX_N@Z")]
        private static extern void Checkable(IntPtr widget, [MarshalAs(UnmanagedType.I1)] bool value);
        [DllImport(Widgets, EntryPoint = "?setChecked@QAbstractButton@@QEAAX_N@Z")]
        private static extern void Check(IntPtr widget, [MarshalAs(UnmanagedType.I1)] bool value);
        [DllImport(Widgets, EntryPoint = "?icon@QAbstractButton@@QEBA?AVQIcon@@XZ")]
        private static extern IntPtr GetIcon(IntPtr widget, out IntPtr result);
        [DllImport("Qt5Gui.dll", EntryPoint = "??1QIcon@@QEAA@XZ")]
        private static extern void DestroyIcon(ref IntPtr icon);
        [DllImport(Widgets, EntryPoint = "?setIcon@QAbstractButton@@QEAAXAEBVQIcon@@@Z")]
        private static extern void SetIcon(IntPtr widget, ref IntPtr icon);
        [DllImport(Widgets, EntryPoint = "?iconSize@QAbstractButton@@QEBA?AVQSize@@XZ")]
        private static extern IntPtr GetIconSize(IntPtr widget, out long size);
        [DllImport(Widgets, EntryPoint = "?setIconSize@QAbstractButton@@QEAAXAEBVQSize@@@Z")]
        private static extern void SetIconSize(IntPtr widget, ref long size);
        [DllImport(Widgets, EntryPoint = "?isHidden@QWidget@@QEBA_NXZ")]
        [return: MarshalAs(UnmanagedType.I1)] private static extern bool Hidden(IntPtr widget);
        [DllImport(Widgets, EntryPoint = "?hide@QWidget@@QEAAXXZ")]
        private static extern void Hide(IntPtr widget);
        [DllImport(Widgets, EntryPoint = "?show@QWidget@@QEAAXXZ")]
        private static extern void Show(IntPtr widget);
        [DllImport(Widgets, EntryPoint = "?raise@QWidget@@QEAAXXZ")]
        private static extern void Raise(IntPtr widget);
        [DllImport("Qt5Core.dll", EntryPoint = "?fromUtf16@QString@@SA?AV1@PEBGH@Z", CharSet = CharSet.Unicode)]
        private static extern IntPtr FromUtf16(out IntPtr value, [MarshalAs(UnmanagedType.LPWStr)] string text, int length);
        [DllImport("Qt5Core.dll", EntryPoint = "?setObjectName@QObject@@QEAAXAEBVQString@@@Z")]
        private static extern void SetObjectName(IntPtr obj, ref IntPtr value);
        [DllImport(Widgets, EntryPoint = "?setToolTip@QWidget@@QEAAXAEBVQString@@@Z")]
        private static extern void SetTip(IntPtr widget, ref IntPtr value);

        internal static void ConfigureNavigation(NavigationMode mode, Action acquire, Action leave, Func<bool> active = null)
        {
            requestNavigation = acquire;
            finishNavigation = leave;
            navigationToolActive = mode == NavigationMode.Default ? null : active;
            if (navigationMode == mode) return;
            navigationMode = mode;
            nextCheck = 0;
            enterTool = mode == NavigationMode.Editing;
            enteredTool = false;
        }
        private static bool NavigationActive(IntPtr button) => navigationToolActive?.Invoke() ?? IsChecked(button);
        private static IntPtr FindRequest(IntPtr navigation)
        {
            var parent = ParentWidget(navigation);
            if (parent == IntPtr.Zero) return IntPtr.Zero;
            var children = Children(parent);
            if (children != IntPtr.Zero)
                foreach (var child in List(Marshal.ReadIntPtr(children)))
                    if (child != IntPtr.Zero && Inherits(child, "QToolButton") && Name(child) == RequestName)
                        return child;
            return IntPtr.Zero;
        }
        private static IntPtr CreateRequest(IntPtr navigation)
        {
            var parent = ParentWidget(navigation);
            if (parent == IntPtr.Zero) throw new InvalidOperationException("Navigation toolbar unavailable.");
            var memory = malloc((UIntPtr)4096);
            if (memory == IntPtr.Zero) throw new OutOfMemoryException();
            var result = NewToolButton(memory, parent);
            FromUtf16(out var name, RequestName, RequestName.Length);
            try { SetObjectName(result, ref name); } finally { DestroyString(ref name); }
            var tip = UiLanguage.T("申请编辑导航网格，切换工具后自动交接。");
            FromUtf16(out var label, tip, tip.Length);
            try { SetTip(result, ref label); } finally { DestroyString(ref label); }
            AutoRaise(result, true);
            Checkable(result, true);
            GetIcon(navigation, out var icon);
            try { SetIcon(result, ref icon); } finally { DestroyIcon(ref icon); }
            GetIconSize(navigation, out var size);
            if ((uint)size > 0 && (uint)size <= 256 && (size >> 32) > 0 && (size >> 32) <= 256)
                SetIconSize(result, ref size);
            return result;
        }
        private static void HideRequest(IntPtr request)
        {
            if (request == IntPtr.Zero) return;
            if (IsChecked(request)) Check(request, false);
            if (!Hidden(request)) Hide(request);
        }
        private static void PollNavigation(IntPtr navigation)
        {
            var request = FindRequest(navigation);
            if (navigationMode == NavigationMode.Available &&
                (DisabledByUs.ContainsKey(NavigationButton) || disabledNavigationAction != IntPtr.Zero) && !Hidden(navigation))
            {
                if (request == IntPtr.Zero) request = CreateRequest(navigation);
                if (IsChecked(request))
                {
                    HideRequest(request);
                    requestVisible = false;
                    requestNavigation?.Invoke();
                    return;
                }
                SetGeometry(request, Geometry(navigation));
                if (Hidden(request)) Show(request);
                Raise(request);
                requestVisible = true;
                return;
            }
            HideRequest(request);
            requestVisible = false;
            if (navigationMode != NavigationMode.Editing) return;
            if (enterTool)
            {
                enterTool = false;
                enterDeadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
                if (IsEnabled(navigation) && !NavigationActive(navigation)) Click(navigation);
                return; // A click may rebuild the toolbar.
            }
            if (NavigationActive(navigation)) enteredTool = true;
            else if (enteredTool || Stopwatch.GetTimestamp() >= enterDeadline) finishNavigation?.Invoke();
        }
    }
}
