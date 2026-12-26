using System;
using System.Threading;
using HarmonyLib;
using TaleWorlds.DotNet;

namespace ForgeLink.Editor
{
    // Bannerlord v1.5.7 finalizes NativeObject by unconditionally decrementing
    // its native pointer unless manually invalidated. A zero pointer has no
    // reference to release and the native decrement dereferences address 0x8.
    // Restrict this fallback to an active ForgeLink room; valid pointers keep
    // the game's original lifetime handling.
    [HarmonyPatch(typeof(NativeObject), "Finalize")]
    internal static class NativeFinalizerGuard
    {
        private static int skipped;

        [HarmonyPrefix]
        private static bool Prefix(NativeObject __instance)
        {
            if (!Session.IsActive || ReferenceEquals(__instance, null) || __instance.Pointer != UIntPtr.Zero) return true;
            Interlocked.Increment(ref skipped);
            return false;
        }

        internal static void Report()
        {
            int count = Interlocked.Exchange(ref skipped, 0);
            if (count != 0) Log.FileOnly("联机期间跳过了 " + count + " 个空地址原生对象的释放。");
        }
    }
}
