using System;
using System.Runtime.InteropServices;

namespace ForgeLink.Editor.SoloSave
{
    internal static partial class Qt
    {
        [DllImport(Widgets, EntryPoint = "??0QComboBox@@QEAA@PEAVQWidget@@@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr ComboCtor(IntPtr self, IntPtr parent);
        [DllImport(Widgets, EntryPoint = "?addItem@QComboBox@@QEAAXAEBVQString@@AEBVQVariant@@@Z", CallingConvention = CallingConvention.Cdecl)]
        private static extern void AddItem(IntPtr combo, ref IntPtr text, IntPtr variant);
        [DllImport(Widgets, EntryPoint = "?currentIndex@QComboBox@@QEBAHXZ", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int CurrentIndex(IntPtr combo);
        [DllImport(Widgets, EntryPoint = "?setCurrentIndex@QComboBox@@QEAAXH@Z", CallingConvention = CallingConvention.Cdecl)]
        internal static extern void SetCurrentIndex(IntPtr combo, int index);
        [DllImport(Core, EntryPoint = "??0QVariant@@QEAA@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr VariantCtor(IntPtr value);
        [DllImport(Core, EntryPoint = "??1QVariant@@QEAA@XZ", CallingConvention = CallingConvention.Cdecl)]
        private static extern void DestroyVariant(IntPtr value);

        internal static IntPtr LanguageBox(IntPtr parent)
        {
            var combo = Create(p => ComboCtor(p, parent));
            var variant = Marshal.AllocHGlobal(64);
            try
            {
                VariantCtor(variant);
                try
                {
                    foreach (var name in UiLanguage.Names)
                        Set(combo, name, (IntPtr obj, ref IntPtr text) => AddItem(obj, ref text, variant));
                }
                finally { DestroyVariant(variant); }
            }
            finally { Marshal.FreeHGlobal(variant); }
            return combo;
        }
    }
}
