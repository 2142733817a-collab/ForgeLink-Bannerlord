# ForgeLink 地形只读探针 v0.1.1

这是单机诊断模组，不是 ForgeLink 联机模组的更新；它不能同步或保存地形。它只读取地形高度数据并记录摘要，用于判断编辑器有没有公开实时变化的地形数据。它不会联网、保存或修改地图。

1. 完成手上的编辑并关闭 Modding Kit。将压缩包中的 `ForgeLinkEditorProbe` 文件夹复制到游戏安装目录的 `Modules` 文件夹；如果有同名旧版探针，替换这个探针文件夹即可。不要删除或覆盖 `ForgeLink` 联机模组。
2. 启动 Modding Kit，在启动器启用 **ForgeLink Editor Probe**。这次不需要创建房间或让朋友加入。打开一张专用测试地图，确认它有地形。
3. 把鼠标放在编辑器地图视窗，按一次 **F10** 记录修改前的数据。
4. 用地形笔刷抬高一小块地面，松开鼠标，然后再按一次 **F10**；先不要手动保存。
5. 打开 `文档\Mount and Blade II Bannerlord\ForgeLink\probe.log`，复制最后几行包含 `Terrain capture` 的内容给开发者。不要发送房间码。

第二次记录中 `changedNodes` 大于零表示只读接口观察到了变化；为零或出现 `Terrain capture failed` 也请原样提供结果。无论结果如何，都不表示地形同步已经实现。测试后可以在启动器停用探针。
