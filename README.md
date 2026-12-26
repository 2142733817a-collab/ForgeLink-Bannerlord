# ForgeTools · Bannerlord 场景编辑工具

**ForgeLink-Bannerlord** is the source repository for **ForgeTools**, a Windows extension for the Mount & Blade II: Bannerlord Modding Kit. Build scenes together in Steam rooms, keep rolling backups, and bake PRT lighting on the GPU. AI assistant in development.

**多语言预览版 0.5.69-i18n** · 适配 Bannerlord **v1.5.7** 和 Steam Modding Kit **26566104**。用于场景制作，不给战役或联机对战添加玩法。请先在地图副本上试用。

[下载 ForgeTools.zip / Download](https://github.com/2142733817a-collab/ForgeLink-Bannerlord/releases/download/v0.5.69-i18n/ForgeTools.zip) · [所有版本 / Releases](https://github.com/2142733817a-collab/ForgeLink-Bannerlord/releases) · [English changelog](CHANGELOG.md)

## 能做什么

| 编辑任务 | 入口和用途 |
| --- | --- |
| [多人制作地图](docs/ForgeLink联机操作说明.md) | 顶部「ForgeTools 连接」通过 Steam 房间码邀请协作者，含房主最多 6 人。可下载房主已保存的地图副本，共享物件的创建、变换、删除和地表材质修改。房主统一存盘。地形高度暂不同步。 |
| [自动保存与备份](docs/EditorChinese.zh-CN.md) | 「保存设置」可调整单机保存间隔、空闲等待和备份。联机时由房主管理，正式成员加入后每 5 分钟保存，保留轮换历史。 |
| [烘焙光照](docs/GPU-baking.zh-CN.md) | 在 PRT Inspector 中选择快速、高质量或增量烘焙。支持边界范围、单层或全部层级、探针提取和上一次烘焙撤销。重开地图应用光照会清空编辑器撤销历史。 |
| AI 助手 | 开发中。 |
| 编辑器本地化 | 八种界面语言，覆盖常用菜单、联机、保存和 GPU 烘焙面板。切换语言保留原有资源标识和地图数据。 |

## 安装与首次使用

1. 关闭游戏和 Modding Kit，备份地图。使用构建产物 **ForgeTools.zip**，GitHub 的 **Source code** 压缩包不能直接安装。
2. 解压到游戏的 **Modules** 目录，确认路径为 **Modules/ForgeTools/SubModule.xml**。升级时先备份个人地图和设置，合并文件夹，用新包中的词表更新 ModuleData，保留自己的地图数据和 AutoSave。启动器启用 ForgeTools 及地图所需资源，关闭旧版 ForgeLink 和独立 EditorChinese。
3. 打开可写模组中的地图，新地图先手动另存一次。联机双方须使用相同工具版本并备齐相同素材。只与可信的人分享房间码，跨电脑协作前先按[双机清单](docs/双机最终测试清单.md)验证。

## Quick start

Use Bannerlord v1.5.7 and Steam Modding Kit build 26566104 on Windows. Extract the **built** ForgeTools.zip into the game’s Modules directory. Enable ForgeTools and your asset modules, disable legacy ForgeLink and standalone EditorChinese, then open a copy of a saved scene. For co-editing, match versions and assets on every PC. The host saves the map. Test Steam connectivity and synchronization before working on production scenes. Height edits are local. AI assistant in development.

## 界面语言 / Language

打开顶部「保存设置」，在第一个下拉框选择语言，点「确定」，完全退出并重启编辑器。取消或按 Esc 会放弃选择。默认 Auto 跟随 Windows 显示语言，未支持的语言使用英语。协作者可选择不同语言。

Choose a language from the first list in the autosave dialog, confirm with OK and restart the editor. Auto follows your Windows display language and falls back to English. A language change does not alter scene assets or require other players to switch.

| Language | Menu | Code |
| --- | --- | --- |
| 简体中文 | 保存设置 | zh-CN |
| English | Autosave | en |
| Русский | Автосейв | ru |
| 日本語 | 自動保存 | ja |
| 한국어 | 자동 저장 | ko |
| Français | Sauvegarde | fr |
| Deutsch | Autosave | de |
| Español | Autoguardado | es |

若无法识别当前菜单，可关闭编辑器，将语言代码单独写入 `Modules/ForgeTools/AutoSave/Language.txt`。写入 `auto` 可恢复自动选择。请保留安装包内的 ModuleData 词表。部分原版高级属性仍使用英文，未覆盖的动态状态或错误可能保留中文。悬停可查看紧凑按钮的说明。

If you cannot find the menu, close the editor and put a single code in `Modules/ForgeTools/AutoSave/Language.txt`. Use `auto` to reset. Keep the packaged ModuleData files. Some advanced native properties remain in English and some diagnostic or dynamic messages remain in Chinese. Hover over compact controls for details.

<details>
<summary>联机面板预览 / Room panel previews</summary>

以下截图来自独立 Qt 测试，使用示例地图名。四个面板均为 420 像素宽。编辑器主题和系统缩放可能影响显示。

These standalone Qt tests use a sample scene name and the same 420-pixel panel width. Your editor theme and display scaling may differ.

| Русский | Français |
| --- | --- |
| ![Russian room panel](docs/ui/ru-room.png) | ![French room panel](docs/ui/fr-room.png) |
| **日本語** | **한국어** |
| ![Japanese room panel](docs/ui/ja-room.png) | ![Korean room panel](docs/ui/ko-room.png) |

</details>

## 从源码构建 / Build

Windows x64, .NET 8 SDK, PowerShell and the matching installed Modding Kit are required. The game and its SDK assemblies are not included. Run from the repository root, changing the game path as needed.

~~~powershell
./scripts/package-editor.ps1 -StageOnly -BannerlordDir 'F:\steam\steamapps\common\Mount & Blade II Bannerlord'
# Replace ID with the staging ID printed above
./scripts/publish-editor.ps1 -ReleaseId ID -VerifyOnly
dotnet build tests/ForgeLink.SoloSaveTests -c Release
./scripts/run-hidden-qt-tests.ps1 -LanguageModule 'work/gpu-release/ID/extracted/ForgeTools'
dotnet run --project tests/ForgeLink.HistoryTests -c Release
dotnet run --project tests/ForgeLink.AutoBackupTests -c Release
~~~

The staged archive is at **work/gpu-release/ID/ForgeTools.zip**. Staging does not install the mod. The public project name is ForgeLink-Bannerlord. The module folder is ForgeTools. Internal namespaces and existing data formats retain ForgeLink for compatibility.

[Changelog](CHANGELOG.md) · [协议](docs/protocol.md) · [早期开发记录（含已过时的操作）](docs/Development-history.md) · [Third-party notices](licenses/)

