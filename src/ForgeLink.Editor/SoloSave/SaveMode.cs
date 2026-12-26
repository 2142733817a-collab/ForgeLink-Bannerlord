namespace ForgeLink.Editor.SoloSave
{
    internal enum SaveMode { Solo, RoomWaiting, RoomHost, Guest, Transfer, Recovery }

    // Personal preferences never enter the multiplayer decision. Only a
    // confirmed host with a guest is eligible for the existing room timer.
    internal static class SaveModes
    {
        internal static SaveMode Resolve(bool host, bool connected, bool ready, bool guests,
            bool transfer, bool recovering, bool relay)
        {
            if (recovering) return SaveMode.Recovery;
            if (transfer) return SaveMode.Transfer;
            if (host) return AiAutosavePolicy.ShouldRun(ready, host, guests)
                ? SaveMode.RoomHost : SaveMode.RoomWaiting;
            if (connected || ready || relay) return SaveMode.Guest;
            return SaveMode.Solo;
        }

        internal static string Describe(SaveMode mode)
        {
            switch (mode)
            {
                case SaveMode.RoomWaiting: return "房主正在等待成员加入。成员正式加入后开始计时。";
                case SaveMode.RoomHost: return "房主每 5 分钟自动保存。传输占用地图时会等待。";
                case SaveMode.Guest: return "房主统一保存地图。本机保留断线恢复功能。";
                case SaveMode.Transfer: return "正在下载或切换联机地图，暂停单机写入。";
                case SaveMode.Recovery: return "正在同步、保存或重连。完成后按连接状态恢复。";
                default: return null;
            }
        }
    }
}
