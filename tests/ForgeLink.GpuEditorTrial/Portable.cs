using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace PrtLab {
 public partial class Trial {
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindWindow(string cls,string title);
    void CheckExport(){
        if(DateTime.UtcNow>waitForUi.AddSeconds(24))throw new TimeoutException("Native file export timed out");
        var copy=Path.Combine(root,"profile","Documents","prt_data.bin");
        if(step==81){
            // Only the isolated test's own file picker, addressed by its handle.
            var dialog=FindWindow("#32770","另存原版地图光照");
            if(dialog==IntPtr.Zero){Wait(200);return;}
            uint id;
            Check(GetWindowThreadProcessId(dialog,out id)!=0&&id==(uint)Process.GetCurrentProcess().Id,"Wrong dialog process");
            Check(!File.Exists(copy)&&Directory.Exists(Path.GetDirectoryName(copy)),"Unsafe export target");
            Check(PostMessage(dialog,273,(IntPtr)1,IntPtr.Zero),"Confirm export");
            Log("Confirmed private export");step=82;Wait(1500);return;
        }
        if(!File.Exists(copy)||!Status().Contains("已保存原版光照")){Wait(250);return;}
        Check(File.ReadAllBytes(Output).SequenceEqual(File.ReadAllBytes(copy)),"Exported bytes differ");
        Check(HashOutput()==quickHash&&Visible(Field("restore")),"Export lost undo");
        Log("Exported runtime file "+HashOutput());
        Shot(Path.Combine(root,"exported.png"),Dock());Pass();
    }
 }
}
