using System;
using System.Diagnostics;
using ForgeLink.Protocol;
using TaleWorlds.Engine;

namespace ForgeLink.Editor
{
    internal static class EditorNavigation
    {
        internal static NavigationSynchronizer Create(Scene scene, bool owner, string peer, RoomConnection connection, string prior)
        {
            long lastBusy = Stopwatch.GetTimestamp();
            bool CanAccess()
            {
                if (EditorPaintScene.Interacting() || DisconnectSave.IsWriteInProgress || AutoBackup.IsWorking ||
                    (!Session.NavigationEditing && NativePaintSurface.IsNavigationToolActive()))
                { lastBusy = Stopwatch.GetTimestamp(); return false; }
                return Stopwatch.GetTimestamp() - lastBusy >= Stopwatch.Frequency / 5;
            }
            NavigationMeshData lastRead = null;
            return new NavigationSynchronizer(owner, peer, () => lastRead = NativePaintSurface.CaptureNavigation(scene, lastRead),
                (before, target) =>
                {
                    NativePaintSurface.ApplyNavigation(scene, before, target, lastRead);
                    lastRead = target;
                },
                value => { if (!connection.Send(value)) throw new InvalidOperationException("Navigation send queue is full."); },
                () => connection.CanQueue, CanAccess, prior);
        }
    }
}
