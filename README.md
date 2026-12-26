# ForgeTools · Bannerlord 场景编辑工具

**ForgeLink-Bannerlord** is the source repository for **ForgeTools**, a Windows extension for the Mount & Blade II: Bannerlord Modding Kit. Build scenes together in Steam rooms, keep rolling backups, and bake PRT lighting on the GPU. AI assistant in development.

**开发预览版 0.5.69** · 适配 Bannerlord **v1.5.7** 和 Steam Modding Kit **26566104**。用于场景制作，不给战役或联机对战添加玩法。请先在地图副本上试用。

## 能做什么

| 编辑任务 | 入口和用途 |
| --- | --- |
| [多人制作地图](docs/ForgeLink联机操作说明.md) | 顶部「ForgeTools 连接」通过 Steam 房间码邀请协作者，含房主最多 6 人。可下载房主已保存的地图副本，共享物件的创建、变换、删除和地表材质修改。房主统一存盘。地形高度暂不同步。 |
| [自动保存与备份](docs/EditorChinese.zh-CN.md) | 「保存设置」可调整单机保存间隔、空闲等待和备份。联机时由房主管理，正式成员加入后每 5 分钟保存，保留轮换历史。 |
| [烘焙光照](docs/GPU-baking.zh-CN.md) | 在 PRT Inspector 中选择快速、高质量或增量烘焙。支持边界范围、单层或全部层级、探针提取和上一次烘焙撤销。重开地图应用光照会清空编辑器撤销历史。 |
| AI 助手 | 开发中。 |
| 编辑器本地化 | 原版菜单和属性面板内置简体中文词表。保留原有资源标识和地图数据。 |

## 安装与首次使用

1. 关闭游戏和 Modding Kit，备份地图。使用构建产物 **ForgeTools.zip**，GitHub 的 **Source code** 压缩包不能直接安装。
2. 解压到游戏的 **Modules** 目录，确认路径为 **Modules/ForgeTools/SubModule.xml**。升级时保留个人地图、ModuleData 和 AutoSave。启动器启用 ForgeTools 及地图所需资源，关闭旧版 ForgeLink 和独立 EditorChinese。
3. 打开可写模组中的地图，新地图先手动另存一次。联机双方须使用相同工具版本并备齐相同素材。只与可信的人分享房间码，跨电脑协作前先按[双机清单](docs/双机最终测试清单.md)验证。

## Quick start

Use Bannerlord v1.5.7 and Steam Modding Kit build 26566104 on Windows. Extract the **built** ForgeTools.zip into the game’s Modules directory. Enable ForgeTools and your asset modules, disable legacy ForgeLink and standalone EditorChinese, then open a copy of a saved scene. For co-editing, match versions and assets on every PC. The host saves the map. Test Steam connectivity and synchronization before working on production scenes. Height edits are local. AI assistant in development.

## 从源码构建 / Build

Windows x64, .NET 8 SDK, PowerShell and the matching installed Modding Kit are required. The game and its SDK assemblies are not included. Run from the repository root, changing the game path as needed.

~~~powershell
./scripts/package-editor.ps1 -StageOnly -BannerlordDir 'F:\steam\steamapps\common\Mount & Blade II Bannerlord'
# Replace ID with the staging ID printed above
./scripts/publish-editor.ps1 -ReleaseId ID -VerifyOnly
dotnet run --project tests/ForgeLink.HistoryTests -c Release
dotnet run --project tests/ForgeLink.AutoBackupTests -c Release
~~~

The staged archive is at **work/gpu-release/ID/ForgeTools.zip**. Staging does not install the mod. The public project name is ForgeLink-Bannerlord. The module folder is ForgeTools. Internal namespaces and existing data formats retain ForgeLink for compatibility.

[Changelog](CHANGELOG.md) · [协议](docs/protocol.md) · [早期开发记录（含已过时的操作）](docs/Development-history.md) · [Third-party notices](licenses/)

