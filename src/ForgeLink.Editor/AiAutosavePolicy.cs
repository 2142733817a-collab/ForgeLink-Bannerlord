namespace ForgeLink.Editor
{
    internal static class AiAutosavePolicy
    {
        // AI never starts map saves. Existing multiplayer host backup remains
        // independent of whether an assistant is connected or recording.
        public static bool ShouldRun(bool roomReady, bool roomHost, bool hasJoinedGuests)
        {
            // A relay connection can be just a map download. Only the ready
            // roster starts the five-minute clock.
            return roomReady && roomHost && hasJoinedGuests;
        }
    }
}
