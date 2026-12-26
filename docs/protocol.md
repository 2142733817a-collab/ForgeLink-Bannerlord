# ForgeLink 房间协议 v2（实验）

当前协议已由实验版编辑器客户端接入，但还没有在真实编辑器中验证。每个 TCP 消息是一行 UTF-8 JSON，以换行符结束；客户端单行上限 32768 字节。房间只维护一个场景的**共享新增物件**，不会加载原场景文件。

连接后 10 秒内发送 `hello`：

```json
{"type":"hello","protocol":2,"modVersion":"0.5.13","gameVersion":"v1.5.7","key":"room-secret","scene":"my_test_scene"}
```

成功返回 `snapshot`，含协议、模组及游戏版本、全局递增 `revision` 和 `entities` 数组。房主本机进程还使用未包含在房间码中的独立随机凭据识别房主；加入者不持有该凭据。客户端和房间必须使用完全相同的 ForgeLink 版本与游戏目标版本。之后每次接收 `change`，按顺序应用；收到操作错误或丢失连接时可以重新连接并重新获取快照。版本、密码或场景名不匹配都返回 `handshake_rejected`。

`snapshot` 还包含本连接的 `peerId` 和其他人的 `presence`。客户端发送 `{"type":"presence","id":"物件 GUID","mode":"move"}`，可用 `move`、`rotate`、`scale`，或用 `id:null` 清除选中状态。房间向其他人广播对应 `peerId`、`id` 和 `mode`；断线或对象删除时清除状态。该状态只是辅助显示，不修改地图，不同步 H 键。

房间最多六人（包括房主）。房间为每位连接者从 `crowd_man_a/b/c`、`crowd_woman_a/b/c` 随机分配唯一外观，退出时释放。客户端发送 `{"type":"camera","pose":[...]}`，其中 `pose` 使用与 `frame` 一致的 12 数顺序。房间将带 `peerId`、`prefab`、`pose` 的消息转发给其他人，不回传给本人；新加入者的 `snapshot.avatars` 包含其他在线用户最近的位置，掉线广播 `camera_remove`。客户端不保存这些人物实体到场景。旧协议客户端不能连接 v2 房间，所有参与者必须更新。

物件 ID 和请求 ID 是小写标准格式、非零 GUID。每个物件的 `frame` 是 12 个有限数值，顺序为 Bannerlord `MatrixFrame` 的 `rotation.s`、`rotation.f`、`rotation.u`、`origin`，每组 x/y/z；三组基向量保留缩放。示例：

```json
{"type":"create","id":"11111111-1111-4111-8111-111111111111","requestId":"22222222-2222-4222-8222-222222222222","prefab":"barrel_a","frame":[1,0,0,0,1,0,0,0,1,10,20,30]}
```

创建成功广播 `change`，包含 `operation`、`requestId`、全局 `revision` 和完整 `entity`。`update` 使用同样的 ID、最新物件 `revision`、新的 `frame` 和新的 `requestId`；`delete` 包含 ID、最新物件 `revision` 和新 `requestId`。旧版本会返回 `revision_conflict`，不会广播或覆盖其他人的更改。客户端可发送 `{"type":"snapshot"}` 请求完整快照。

当前每房间最多 6 个已认证客户端和 5000 个物件，慢客户端可能被断开。服务不持久化、不去重请求、不提供加密；不保证异常终止时数据恢复。客户端会尝试通过对象标签匹配快照，发现重复标签或已有对象与房间不一致时停止，而不是自动覆盖本地修改。场景和资源一致性、部分应用失败时的回滚仍未解决。

房间码方案将此明文 TCP 协议限制在各自电脑的回环地址，跨电脑部分使用 Steam Networking Sockets 的可靠消息，按顺序分片和重组。`FL4-...` 房间码包含房主 Steam 身份和随机房间密钥，应视为秘密。Steam P2P 的真实异地连接和编辑器回调尚未实测。
