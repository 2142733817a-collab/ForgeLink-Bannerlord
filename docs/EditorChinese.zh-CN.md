# ForgeTools 使用说明

把压缩包中的 ForgeTools 文件夹放入游戏的 Modules 目录，确保 SubModule.xml 直接位于 Modules\ForgeTools 下。适用版本为骑砍 2 v1.5.7 和 Steam Modding Kit 构建 26566104。

**工具只勾选 ForgeTools 一项。** 地图模组和它依赖的资源照常勾选。请关闭旧版 ForgeLink 和独立的 Editor Chinese，避免重复加载。

顶部菜单提供「保存设置」和「ForgeTools 连接」。AI 助手开发中。GPU 烘焙位于 PRT 属性面板，原版烘焙按钮保留。联机双方需要相同版本的工具和地图所需的资源。

新安装的日志、AI 记录和烘焙缓存保存在文档目录的 Mount and Blade II Bannerlord\ForgeTools 下。如果只有旧版 ForgeLink 数据目录，程序会继续使用它，无需搬动旧文件。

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

## 单机编辑

点击编辑器顶部「帮助」旁的 **保存设置**。可以关闭单机自动保存，或调整保存间隔、停止操作后的等待时间、进度条和备份。点「确定」保存，取消、Esc 或关闭窗口会放弃更改。

首次使用会读取原来 EditorChinese 目录的有效设置。已有的 ForgeTools 单机设置优先。全新安装默认每 10 分钟保存一次，等操作停下 3 秒，隐藏本次自动保存的进度条并保留上一份备份。更改间隔时可以选择 1 至 120 分钟，空闲等待可以选择 1 至 120 秒。

**单机自动保存会写回当前地图。** 新地图先手动另存到自己的可写模组。只处理游戏 Modules 文件夹下的自定义地图。原版场景、联机下载的临时地图和任务试玩会跳过。只在检测到活动后才准备保存，视角移动也可能触发计时。纯脚本修改可能无法识别，重要节点请手动另存。

烘焙、等待应用新光照、编辑器正在加载或有其他操作占用地图时会暂缓写入。备份在后台准备，原生保存时大地图可能短暂停顿。备份失败会跳过本次写回。写盘结果无法确认时会暂停该场景的自动写入，请检查地图和备份。

## 多人协同

进入联机后，**联机自动保存强制开启**，设置窗口显示当前状态并锁定开关。单机设置不改变房间规则。

- 房主在有成员正式加入后开始 5 分钟计时。只有下载连接时不会启动计时。地图传输占用写入锁时会等待。
- 连接者由房主统一保存，继续使用原有的断线恢复机制。退出、掉线及重连过程由联机模块处理。
- 最后一位成员离开时房主会尝试保存，周期计时暂停，房间仍由房主决定何时关闭。
- 完全退出联机后自动恢复之前的单机选项，包括原先关闭自动保存的选择。

## 配置和备份

以下路径相对于 Modules 文件夹中的 ForgeTools。

| 路径 | 内容 |
|---|---|
| AutoSave\Settings.xml | 个人单机配置 |
| AutoSave\AutoSave.log | 单机保存过程与异常 |
| AutoSave\Backups\模组目录名\地图名.zip | 上一次单机自动保存前的地图和编辑数据，每张地图保留一份 |
| AutoSave\Language.txt | 手动选择的本机语言 |
| ModuleData\ForgeTools.tsv | ForgeTools 面板多语词表 |
| ModuleData\zh-CN.tsv | 原版编辑器简体中文词表 |
| ModuleData 下的 ru、ja、ko、fr、de、es 词表 | 原版编辑器其他语言常用界面 |

原有的 EditorChinese 设置和历史备份保留在原位置。恢复旧图前请先退出编辑器，另存当前地图，解压备份后一起恢复对应的 SceneObj 和 SceneEditData。联机历史继续由房主单独保存。

## 组件说明

本版合入本地 EditorChinese 0.3.0 的单机保存源码，使用其中的 EditorChinese.Native.dll 0.2.15 汉化组件及 4,387 条界面翻译。ForgeTools 补充了「PRT 检查器」和「保存与加载」两条翻译。其他语言共用该翻译组件，英文沿用原版界面。翻译仅对编辑器生效，进入任务时暂停，回到编辑模式后恢复。完整独立版与 ForgeTools 同时勾选时，ForgeTools 让独立版负责对应功能，避免重复安装翻译或启动两套单机计时器。要使用新版联机锁定界面，请只保留 ForgeTools 的集成版。
