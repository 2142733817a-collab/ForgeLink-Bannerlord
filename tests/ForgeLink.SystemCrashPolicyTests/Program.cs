const string body = "The application faced a problem. We need to collect necessary files to fix this problem. Would you like to proceed?";
const string ignore = "Would you like to always ignore this failure?";
void Check(string label, int actual, int expected)
{
    if (actual != expected) throw new Exception($"{label}: expected {expected}, got {actual}");
    Console.WriteLine($"PASS {label}");
}
Check("system watchdog prompt chooses No", ForgeLinkSystemCrashDialog.Classify("csrss", "*_*", body, true, true, false, false), 7);
Check("ignore prompt chooses Yes", ForgeLinkSystemCrashDialog.Classify("csrss", "Always Ignore?", ignore, true, true, false, false), 6);
Check("ignore OK/Cancel chooses OK", ForgeLinkSystemCrashDialog.Classify("csrss", "Always Ignore?", ignore, false, false, true, true), 1);
Check("different process is ignored", ForgeLinkSystemCrashDialog.Classify("other", "*_*", body, true, true, false, false), 0);
Check("different message is ignored", ForgeLinkSystemCrashDialog.Classify("csrss", "*_*", body + " Other.", true, true, false, false), 0);
Check("different title is ignored", ForgeLinkSystemCrashDialog.Classify("csrss", "Other", body, true, true, false, false), 0);
Check("missing No is ignored", ForgeLinkSystemCrashDialog.Classify("csrss", "*_*", body, true, false, false, false), 0);
Check("ignore OK without Cancel is ignored", ForgeLinkSystemCrashDialog.Classify("csrss", "Always Ignore?", ignore, false, false, true, false), 0);
var input = typeof(ForgeLinkSystemCrashDialog).GetNestedType("Input", System.Reflection.BindingFlags.NonPublic)!;
Check("x64 SendInput structure size", System.Runtime.InteropServices.Marshal.SizeOf(input), 40);
string trialRoot = Path.Combine(Path.GetTempPath(), "forgelink-test");
string watchdog = Path.GetFullPath(Path.Combine(trialRoot, "bin", "Win64_Shipping_wEditor", "Watchdog", "Watchdog.exe"));
bool Owned(int parent, string name, string executable, string command) => ForgeLinkSystemCrashDialog.IsOwnedWatchdog(18824, trialRoot, parent, name, executable, command);
Check("owned debugger is recognized", Owned(18824, "Watchdog.exe", watchdog, "Watchdog.exe -p 18824 --pub") ? 1 : 0, 1);
Check("different parent is rejected", Owned(18825, "Watchdog.exe", watchdog, "Watchdog.exe -p 18824 --pub") ? 1 : 0, 0);
Check("different executable is rejected", Owned(18824, "Watchdog.exe", watchdog + ".other", "Watchdog.exe -p 18824 --pub") ? 1 : 0, 0);
Check("similar PID argument is rejected", Owned(18824, "Watchdog.exe", watchdog, "Watchdog.exe -p 188240 --pub") ? 1 : 0, 0);
Check("different process name is rejected", Owned(18824, "other.exe", watchdog, "other.exe -p 18824 --pub") ? 1 : 0, 0);
