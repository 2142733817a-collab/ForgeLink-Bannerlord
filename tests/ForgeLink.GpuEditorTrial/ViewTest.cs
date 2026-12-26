using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;
using TaleWorlds.Library;
using Path=System.IO.Path;

namespace PrtLab {
 public partial class Trial {
    [DllImport(W,EntryPoint="?winId@QWidget@@QEBA_KXZ")]static extern IntPtr WindowId(IntPtr w);
    [DllImport(W,EntryPoint="?setFixedSize@QWidget@@QEAAXHH@Z")]static extern void ViewSize(IntPtr w,int width,int height);
    [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr w,out uint id);
    [DllImport("user32.dll")]static extern bool PostMessage(IntPtr w,uint msg,IntPtr wp,IntPtr lp);
    // Post H only to this test's own QEditWindow. Never use global keyboard input.
    void HelperKey(bool down){
        var rootWidget=Editor();
        Check(Text(rootWidget,Name)=="QEditWindow","Unexpected test window");
        var window=WindowId(rootWidget);
        uint pid;
        Check(GetWindowThreadProcessId(window,out pid)!=0 && pid==(uint)Process.GetCurrentProcess().Id,"Not our window");
        Check(PostMessage(window,down?256u:257u,(IntPtr)72,(IntPtr)(down?0x230001:unchecked((int)0xc0230001))),"Post H");
    }
    bool hidingHelpers;
    void HideHelpers(){
        MBEditor.GetEditorSceneView().SetAcceptGlobalDebugRenderObjects(false);
        hidingHelpers=MBEditor.HelpersEnabled();
        if(hidingHelpers)HelperKey(true);
    }
    void EndHide(){
        if(hidingHelpers){HelperKey(false);hidingHelpers=false;}
        Check(!MBEditor.HelpersEnabled(),"Expected helper-free screenshot");
    }
    int frameIndex,scenario;
    bool warmed;
    readonly Vec3[] eyes={ new Vec3(8,27,3), new Vec3(6.169f,22.038f,2.2f), new Vec3(12.5f,30,3.7f) };
    void ViewChecks(){
        var s=MBEditor._editorScene;
        switch(step){
            case 5:
                if(!warmed){
                    warmed=true;
                    // Opening the inspector changes dock size. Load a second
                    // time to put all four screenshots in the same layout.
                    ViewSize(Editor(),1580,950);
                    Check(MBTestRun.OpenScene(scene),"Cannot reopen comparison");
                    Wait(4000);return;
                }
                HideHelpers();step=6;Wait(400);return;
            case 6:
                EndHide();
                MBEditor.ApplyDeltaToEditorCamera(eyes[frameIndex]-s.LastFinalRenderCameraPosition);
                step=7;Wait(3500);return;
            case 7:
                Log("Capture "+scene+" "+frameIndex+" camera "+s.LastFinalRenderCameraPosition+" back "+s.LastFinalRenderCameraFrame.rotation.u+
                    " helpers "+MBEditor.HelpersEnabled()+" PRT "+(File.Exists(Output)?HashOutput():"none"));
                Utilities.TakeScreenshot(Path.Combine(root,scene+"_"+frameIndex+".bmp"));
                step=8;Wait(1300);return;
            case 8:
                if(++frameIndex<eyes.Length){step=6;return;}
                var scenes=File.ReadAllLines(Path.Combine(root,"cases.txt"));
                if(++scenario==scenes.Length){Pass();return;}
                scene=scenes[scenario];
                Check(scene.StartsWith("prt_lab_"),"Expected a local comparison copy");
                Utilities.PairSceneNameToModuleName(scene,"PrtLab");
                Check(MBTestRun.OpenScene(scene),"Cannot load "+scene);
                frameIndex=0;step=5;Wait(3800);return;
        }
    }
 }
}
