# 原版地图研究：范围与方法

该资料依据本机 Bannerlord 1.5.7 / Modding Kit 26566104 的 Native 资源标识和场景数据生成，记录的是一次安装下的事实，不替代当前场景或实时可用性检查。`assets.tsv` 列出 Native `Prefabs/*.xml` 顶层预制体名称、网格、源文件与静态分类；不含模型、贴图或场景文件。重复、模组覆盖、加载状态和复杂组件仍由运行时确认。`simple-candidate` 是 XML 结构筛选结果，不保证可创建；`editor-only` 是定义中的可见性标记。

## 六文化和常用杂物

按建筑文件统计的顶层定义分别是：阿塞莱 202、巴旦尼亚 205、帝国 505、库赛特 114、斯特吉亚 126、瓦兰迪亚 248。城堡相关文件是另一组，分别含 77、59、88、100、62、68 条。它们是文件定义数量，不是经过运行时筛选的可放置数量。

从实际定义中可查询：`aserai_village_house_a`、`battania_wall_a`、`tents_pict_a`、`empire_village_house_a`、`khuzait_house_a`、`sturgia_house_a`、`european_village_house_a`。名字含 `fake` 的资源可能是远景，不应当作完整建筑。

家具 156 条（如 `bd_table_small_a`、`bd_chest_a`）、食物与厨房 128 条（如 `foods_bread`、`kitchen_spoon`）、货物 217 条（如 `merchandise_cheese_a`、`merchandise_wool`）、其他道具 154 条；自然目录包含树 117、岩石 118、植物 73 条。数量以具体 Native XML 文件归类，不代表其物理、脚本或碰撞特性。查真实地图时优先按实际功能挑选，结合现场空间判断。

## 人形参考与距离

`Native/Prefabs/editor_helpers_&_tests.xml` 中的 `adam_0` 用 `body_male_a`、`feet_male_a`、`head_male_a`、`hands_male_a`，并设置 `visible_only_when_editing=true`；`adam2` 也有相同可见性标记。隔离编辑器中读取 `adam_0` 四个网格的局部包围盒并取并集，测得约宽 1.600、深 0.297、高 1.812 场景单位。该值不是活动角色的胶囊体、穿戴装备后的尺度或可通行净宽；变换及缩放会改变实际外框。原版实体列表里的 `adam_0` 可以是场景根实体或复合预制件内部实体。

`scenes.tsv` 的 `origin-spacing` 以各 `.xscene` 顶层同名预制件的 XY 原点计算最近邻；排除不超过 0.05 的重合点，给出实例数、中位数、10% 和 90% 分位。例：`Native/mp_battle_map_002` 中 `bd_barrel_a` 中位数约 0.99、`crate_b` 约 0.80、`european_city_house_c` 约 24.25 场景单位。这些样本包括聚堆、远近分布和关卡语境，**不是**表面间距、通道净宽或建筑规格。物件的旋转、子项、模型边界和人物碰撞需要另行检查。

## 原始地形与植被

以下六个原版村庄均有 `SceneEditData/<场景>/terrain_ed.bin`，本机以只读方式检查了编辑数据中的高度样本及图层权重记录。节点数、范围与数量只描述对应地图，未按相同图层 ID 假定跨图名称相同。

| 文化与场景 | 节点 | 高度样本范围（场景单位） | 图层 ID / 节点—图层记录 |
| --- | --- | --- | --- |
| 帝国 `SandBoxCore/empire_village_003` | 8×8 | 0–86.49 | 14 / 431 |
| 巴旦尼亚 `SandBoxCore/battania_village_k` | 10×10 | 0–81.73 | 15 / 646 |
| 斯特吉亚 `SandBoxCore/sturgia_village_l` | 5×5 | 54.16–248.05 | 10 / 183 |
| 库赛特 `SandBox/khuzait_village_g` | 5×5 | 16.20–171.22 | 11 / 190 |
| 阿塞莱 `SandBox/aserai_village_m_navalraid` | 8×8 | −35.32–193.55 | 14 / 359 |
| 帝国 `SandBox/empire_village_x_navalraid` | 5×5 | 0–118.51 | 12 / 185 |

最后两个是海袭场景。权重记录不表示每个图层在每个节点都存在；地形范围、建筑文化和实际用途应结合当前地图判断，不是某文化的固定地形规则。

从上述编辑文件的高度网格进一步估算，可得到下面的局部坡度和节点高差。表中数值分别为中位数 / 90% 分位；例如前一项中位数表示约一半的采样位置不高于该估算坡度。

| 文化和样本 | 局部坡度估算（度） | 每节点高度差（场景单位） |
| --- | --- | --- |
| 帝国 `empire_village_003` | 7.3 / 26.6 | 11.36 / 49.08 |
| 巴旦尼亚 `battania_village_k` | 6.3 / 22.4 | 12.40 / 22.96 |
| 斯特吉亚 `sturgia_village_l` | 22.6 / 40.9 | 73.74 / 113.15 |
| 库赛特 `khuzait_village_g` | 16.3 / 44.3 | 66.32 / 103.36 |
| 阿塞莱 `aserai_village_m_navalraid` | 23.4 / 46.0 | 48.41 / 92.07 |
| 帝国 `empire_village_x_navalraid` | 9.2 / 27.7 | 45.78 / 63.64 |
| 瓦兰迪亚风格多人样本 `mp_battle_map_002` | 0.0 / 14.1 | 9.99 / 18.51 |

计算以 `.xscene` 的节点尺寸和编辑文件的高度网格尺寸假设网格等距，用每个节点内相邻两方向的高度差估算局部坡度；不跨节点接缝采样。节点高差是每个节点的最高与最低样本之差，节点尺寸在本组样本中有 100 和 200 场景单位，不能直接忽略尺寸比较。统计包括可能位于水下、地图边缘或远景的网格，未区分玩家实际活动区域，不代表碰撞、行走难度或人工笔刷参数。它们说明这些具体样本的地形有平缓和陡峭的不同区域，不应把整图数字机械套进当前 Box。

瓦兰迪亚风格可补充参考 `Native/mp_battle_map_002`：场景包含来自瓦兰迪亚建筑或城堡目录的 `vlandia_arena_wall_c`、`european_city_house_c` 等预制体，且有原始地形编辑数据。它是多人场景，风格依据素材推断，并非官方的单人村庄文化标签。该场景有 6×6 节点、11 个图层 ID、93 个节点—图层记录，高度样本约 −2.69–29.56。另一张含瓦兰迪亚风格建筑的 `Native/mp_skirmish_map_002f` 有原始地形文件和可读的 `.xscene` 层定义，但本次严格权重读取遇到异常值而拒绝，不能声称其原始地表权重已经分析。

示例场景的 summer 层：巴旦尼亚村庄包含 base、grass、rock、flow、river、dirt、flora_grass、flora_forest、flora_shrub、agri 等；斯特吉亚村庄包含 base、rock、flora、farm、road、mud、trees、snow 等；阿塞莱海袭村庄包含 sand、drydirt、cliff、flora_bush、flora_dry、flora_palm 等；上述瓦兰迪亚风格多人样本包含 field、mud、road、straw、flora 等。`SandBoxCore/aserai_village_e` 与 `SandBoxCore/vlandia_village_g` 的 `.xscene` 可用于查看图层定义和物件布局，但本次安装中这两张村庄未发现对应原始 `terrain_ed.bin`，不能据此声称已分析它们的地形权重。

`terrain.tsv` 来自 `Native/ModuleData/terrain_materials.xml`，包含贴图、UV 缩放、物理材质及可见的植被引用。`flora.tsv` 来自 `flora_layer_sets.xml` 和 `flora_kinds.xml`，包含定义中的密度、随机种子、群落半径、大小及季节/标志；这些是引擎配置值，不是每平方米实例数。`scenes.tsv` 的 `layer-flora` 记录样本场景分季节显式写出的散射条目；未列出可能是继承或空值，不能直接视为不存在。

例如 `G_forest_foliage` 集合中，`flora_fern_a` 的定义包括 density=20、seed_index=5、size_min=1 和 size_max=2；这些数值只说明该集合的原版配置，不是其他植被的推荐默认值。`flora_habitat_a` 材质模板的 `is_flora_layer=false`，但仍引用多个植被网格，说明不能只凭这个开关判断图层是否包含植被。

## 原版编辑器里的手工操作

- 物件：在实体添加界面搜索预制体并放置；选中后用 T、R、Y 切换移动、旋转、缩放控制柄，按住 P 可辅助贴合地形，按住 Shift 拖动移动控制柄可复制。具体资源是否包含脚本、子物件、碰撞和交互，应在属性及场景中检查。
- 地形：选择地形节点或生成地形后，进入高度编辑或图层绘制模式；原版快捷键中 Alt+8 进入高度绘制，Alt+9 进入地表图层绘制。在对应笔刷模式中，Alt 可切换抬高/降低，Ctrl 可用于平整，Shift 可用于平滑。编辑器的这些人工操作并不代表 AI 已具备相应工具。
- 地表和植被：先在地形绘制面板确认或添加层并检查属性，再画权重。层属性可引用不同季节的贴图、物理材质和植被网格；独立的 Flora Paint 与图层关联散射分别配置。TaleWorlds 文档说明勾选 Flora Layer 后可单独查看植被，而保留未勾选可同时查看层纹理与植被；实际结果仍应按版本检查。
- 持久化：`SceneObj/<场景>/scene.xscene` 记录场景实体和地形图层配置，`SceneObj/<场景>/terrain.bin` 是运行时地形数据，`SceneEditData/<场景>/terrain_ed.bin` 是地形编辑数据；植被也可能涉及 `flora.bin`。不要仅复制其中一个文件就认定场景已经完整保存，保存与重新打开需要分别核对。

TaleWorlds 的[植被文档](https://moddocs.bannerlord.com/asset-management/implementing_flora/)描述了独立 Flora Paint 和地表图层关联植被两条路径；[场景编辑器文档](https://moddocs.bannerlord.com/editor/scene-editor/)列出地形抬高、降低、平整、平滑及物件变换操作。这些是人工编辑器能力，ForgeTools AI 实际能力以 `forgelink_scene_status` 和工具结果为准。
