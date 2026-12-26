using System;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace ForgeLink.Editor
{
    internal sealed class AiChatImage
    {
        internal string Path, Name, Utc, Context;
    }

    internal interface IAiAgentClient : IDisposable
    {
        event Action<string> TextDelta;
        event Action<string> Status;
        Func<string, JObject, Task<JObject>> ToolCall { get; set; }
        bool Connected { get; }
        bool Running { get; }
        Task ConnectAsync(string executable, string workingDirectory, JArray tools, bool ephemeral = false);
        Task<string> AccountStatusAsync();
        Task<AiCodexModel[]> ListModelsAsync();
        Task SendAsync(string text, string imagePath, string model = null, string effort = null, string serviceTier = null, string skillText = null);
        Task InterruptAsync();
    }
}
