using System;
using System.IO;
using System.Linq;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;
using Path=System.IO.Path;

namespace PrtLab {
 public partial class Trial {
    UIntPtr openPtr;
    DateTime oldWrite;
    byte[] oldScene;
    bool HasFlag(bool enabled){
        return File.ReadLines(LightingFile).First(x=>x.Contains("gi_data_exists")).Contains(enabled?"value=\"true\"":"value=\"false\"");
    }
    void Photo(string name){
        var s=MBEditor._editorScene;
        Check((s.LastFinalRenderCameraPosition-lightingEyes[1]).Length<.002f,"Camera moved");
        Log("Photo "+name+" camera "+s.LastFinalRenderCameraPosition+" back "+s.LastFinalRenderCameraFrame.rotation.u+" helpers "+MBEditor.HelpersEnabled());
        Utilities.TakeScreenshot(Path.Combine(root,name+".bmp"));
    }
    void ApplyLighting(){
        bool bake=task=="apply-bake";
        switch(step){
            case 5:
                oldScene=File.ReadAllBytes(LightingFile);
                Check(HasFlag(false),"Expected initial disabled flag");
                Check(File.Exists(Output)!=bake,"Unexpected initial file");
                ViewSize(Editor(),1660,930);
                ViewSize(Dock(),470,816);
                openPtr=MBEditor._editorScene.Pointer;
                initialLayer=MBEditor._editorScene.GetUpgradeLevelMask();
                PrintSceneFiles("Opened");
                LightingGroups();
                step=6;Wait(1200);return;
            case 6:
                if(MBEditor.HelpersEnabled()&&hideAttempts<3){
                    hideAttempts++;HideHelpers();step=7;Wait(260);return;
                }
                MBEditor.GetEditorSceneView().SetAcceptGlobalDebugRenderObjects(false);
                MBEditor.ApplyDeltaToEditorCamera(lightingEyes[1]-MBEditor._editorScene.LastFinalRenderCameraPosition);
                step=8;Wait(3400);return;
            case 7:
                if(hidingHelpers){HelperKey(false);hidingHelpers=false;}
                step=6;Wait(350);return;
            case 8:
                Photo("before");
                Check(Visible(Field("fileNote")) && Text(Field("fileNote"),Label).Contains("原版探针"),"Missing explanation under Save-Load");
                Shot(Path.Combine(root,"entry.png"),Dock());
                if(!bake){
                    Check(Visible(Field("reload"))&&Status().Contains("无需重算"),"Legacy repair not offered "+Status());
                    step=12;Wait(1000);return;
                }
                Check(!Visible(Field("reload")),"No data to apply");
                Press("quality");step=9;Wait(850);return;
            case 9:
                BeginBake("all",10);return;
            case 10:
                if(!Finished("已烘焙"))return;
                Check(HasFlag(true),"First bake did not activate");
                var expected=System.Text.Encoding.UTF8.GetString(oldScene).Replace("name=\"gi_data_exists\" value=\"false\"","name=\"gi_data_exists\" value=\"true\"");
                Check(File.ReadAllBytes(LightingFile).SequenceEqual(System.Text.Encoding.UTF8.GetBytes(expected)),"Unrelated XML bytes changed");
                Check(Status().Contains("应用光照"),"No pending notice");
                Shot(Path.Combine(root,"baked.png"),Dock());
                quickHash=HashOutput();Press("incremental");step=11;Wait(600);return;
            case 11:
                BeginBake("all",35);return;
            case 35:
                if(!Finished("已复用缓存"))return;
                Check(HashOutput()==quickHash&&Status().Contains("应用光照"),"Cache hid pending refresh "+Status());
                step=12;Wait(550);return;
            case 12:
                originalPrt=HashOutput();
                File.Copy(Output,Path.Combine(root,"generated.bin"));
                oldWrite=File.GetLastWriteTimeUtc(LightingFile);
                PrintSceneFiles("Before confirmation");
                Shot(Path.Combine(root,"ready.png"),Dock());
                Press("reload");step=bake?16:13;Wait(bake?4300:500);return;
            case 13:
                Check(!Enabled(Field("all"))&&Visible(Field("confirmReload"))&&Status().Contains("撤销历史"),"No explicit consent");
                Shot(Path.Combine(root,"confirm.png"),Dock());
                Press("cancelReload");step=14;Wait(500);return;
            case 14:
                Check(MBEditor._editorScene.Pointer==openPtr&&HashOutput()==originalPrt&&oldWrite==File.GetLastWriteTimeUtc(LightingFile),"Cancel modified scene");
                Check(Visible(Field("reload"))&&Enabled(Field("all")),"Cancel left locked");
                Press("reload");step=15;Wait(600);return;
            case 15:
                Press("confirmReload");step=16;Wait(4300);return;
            case 16:
                PrintSceneFiles("Reloaded");
                Check(MBEditor._editorScene.Pointer!=openPtr,"No reload after save. See product log.");
                Check(HasFlag(true)&&HashOutput()==originalPrt,"Application changed lighting results");
                if(!Walk(Dock()).Any(x=>Is(x,"QWidget")&&Text(x,Name)=="ForgeLink_Prt_panel"&&Visible(x)))
                    Click(Toolbar("precomputed_radiance_transfer"));
                step=17;Wait(1750);return;
            case 17:
                Check(Status().Contains("已保存并重开地图"),"Reopen did not complete "+Status());
                Shot(Path.Combine(root,"loaded.png"),Dock());
                MBEditor.GetEditorSceneView().SetAcceptGlobalDebugRenderObjects(false);
                hideAttempts=0;step=18;Wait(900);return;
            case 18:
                if(MBEditor.HelpersEnabled()&&hideAttempts<3){
                    hideAttempts++;HideHelpers();step=19;Wait(260);return;
                }
                step=20;Wait(2500);return;
            case 19:
                if(hidingHelpers){HelperKey(false);hidingHelpers=false;}
                step=18;Wait(350);return;
            case 20:
                Photo("after");
                step=21;Wait(1250);return;
            case 21:
                if(!bake){Pass();return;}
                oldScene=File.ReadAllBytes(LightingFile);
                Press("restore");step=22;waitForUi=DateTime.UtcNow.AddSeconds(15);Wait(500);return;
            case 22:
                if(!Status().Contains("已撤销")&&DateTime.UtcNow<waitForUi)return;
                Check(Status().Contains("已撤销")&&!File.Exists(Output)&&HasFlag(false),"Failed to undo activation "+Status());
                PrintSceneFiles("Restored");
                string saved=System.Text.Encoding.UTF8.GetString(oldScene).Replace("name=\"gi_data_exists\" value=\"true\"","name=\"gi_data_exists\" value=\"false\"");
                Check(File.ReadAllBytes(LightingFile).SequenceEqual(System.Text.Encoding.UTF8.GetBytes(saved)),"Undo lost later save");
                Press("reload");step=23;Wait(650);return;
            case 23:
                Press("confirmReload");step=24;Wait(5200);return;
            case 24:
                Check(HasFlag(false)&&!File.Exists(Output),"Saved undo failed");
                if(!Walk(Dock()).Any(x=>Is(x,"QWidget")&&Text(x,Name)=="ForgeLink_Prt_panel"&&Visible(x)))
                    Click(Toolbar("precomputed_radiance_transfer"));
                step=25;Wait(1800);return;
            case 25:
                Check(Status().Contains("已恢复无烘焙状态"),"Undo reload failed "+Status());
                Photo("undo");step=26;Wait(1200);return;
            case 26:
                Pass();return;
        }
        throw new InvalidOperationException("Unexpected activation test step "+step);
    }
 }
}
