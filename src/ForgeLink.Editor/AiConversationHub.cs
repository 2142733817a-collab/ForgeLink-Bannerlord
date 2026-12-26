using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace ForgeLink.Editor
{
    // One model, client, task journal and policy per conversation. Switching
    // the visible tab never interrupts another model's running task.
    internal sealed class AiConversationHub : INativeAiModel, IDisposable
    {
        private readonly AiChatStore registry;
        private readonly Func<string, AiDockModel> createModel;
        private readonly Action<AiDockModel> selectModel;
        private readonly List<AiDockModel> models = new List<AiDockModel>();
        private int selected, nextEdit, nextUi;
        private string error;
        private bool disposed;

        internal AiConversationHub(AiChatStore registry, Func<string, AiDockModel> createModel, Action<AiDockModel> selectModel)
        {
            this.registry = registry ?? throw new ArgumentNullException(nameof(registry));
            this.createModel = createModel ?? throw new ArgumentNullException(nameof(createModel));
            this.selectModel = selectModel ?? throw new ArgumentNullException(nameof(selectModel));
            foreach (var chat in registry.Chats) models.Add(createModel(chat.Id));
            if (models.Count == 0) throw new InvalidOperationException("没有可用的对话。");
            selected = registry.Selected; this.selectModel(ActiveModel);
        }

        internal AiDockModel ActiveModel => models[selected];
        internal AiDockModel[] ModelsSnapshot => models.ToArray();
        internal bool AnyConnected => models.Any(value => value.IsConnected);
        public string Status => error ?? ActiveModel.Status;
        public string Scene => ActiveModel.Scene;
        public string Conversation => ActiveModel.Conversation;
        public string[] ConversationMessages => ActiveModel.ConversationMessages;
        public string[] ChatTitles => models.Select(value => value.PersistedChatTitle).ToArray();
        public int SelectedChat
        {
            get => selected;
            set
            {
                if (value == selected || value < 0 || value >= models.Count || disposed) return;
                int previous = selected;
                try
                {
                    registry.Select(value); selected = value;
                    _ = ActiveModel.PersistedChatTitle;
                    ActiveModel.RefreshSharedApiSettings();
                    selectModel(ActiveModel); error = null;
                }
                catch (Exception ex)
                {
                    selected = previous;
                    try { registry.Select(previous); selectModel(ActiveModel); } catch (Exception) { }
                    error = "无法切换对话：" + ex.Message;
                }
            }
        }
        public string ChatRemark { get => ActiveModel.ChatRemark; set => ActiveModel.ChatRemark = value; }
        public string Message { get => ActiveModel.Message; set => ActiveModel.Message = value; }
        public string ImagePath { get => ActiveModel.ImagePath; set => ActiveModel.ImagePath = value; }
        public string BoxMin { get => ActiveModel.BoxMin; set => ActiveModel.BoxMin = value; }
        public string BoxMax { get => ActiveModel.BoxMax; set => ActiveModel.BoxMax = value; }
        public string[] Providers => ActiveModel.Providers;
        public int SelectedProvider { get => ActiveModel.SelectedProvider; set => ActiveModel.SelectedProvider = value; }
        public string ApiBaseUrl { get => ActiveModel.ApiBaseUrl; set => ActiveModel.ApiBaseUrl = value; }
        public string ApiKey { get => ActiveModel.ApiKey; set => ActiveModel.ApiKey = value; }
        public string ApiModel { get => ActiveModel.ApiModel; set => ActiveModel.ApiModel = value; }
        public bool IsConnected => ActiveModel.IsConnected;
        public bool IsRecording => ActiveModel.IsRecording;
        public bool IsTaskRunning => ActiveModel.IsTaskRunning;
        public string RecordButtonText => ActiveModel.RecordButtonText;
        public string ActionButtonText => ActiveModel.ActionButtonText;
        public string[] Models => ActiveModel.Models;
        public int SelectedModel { get => ActiveModel.SelectedModel; set => ActiveModel.SelectedModel = value; }
        public string[] Efforts => ActiveModel.Efforts;
        public int SelectedEffort { get => ActiveModel.SelectedEffort; set => ActiveModel.SelectedEffort = value; }
        public string[] Speeds => ActiveModel.Speeds;
        public int SelectedSpeed { get => ActiveModel.SelectedSpeed; set => ActiveModel.SelectedSpeed = value; }

        public void NewChat()
        {
            if (disposed) return;
            var previousModel = ActiveModel;
            bool reconnect = previousModel.IsConnected;
            bool inheritApi = previousModel.SelectedProvider == 1;
            int previous = selected;
            try
            {
                int index = registry.Create();
                var next = createModel(registry.Active.Id);
                if (index != models.Count) throw new InvalidOperationException("对话顺序发生变化。");
                models.Add(next); selected = index; selectModel(next); error = null;
                if (inheritApi) next.InheritApiSettings(previousModel);
                if (reconnect) next.Connect();
            }
            catch (Exception ex)
            {
                try { registry.Select(previous); } catch (Exception) { }
                selected = previous; selectModel(ActiveModel); error = "无法创建对话：" + ex.Message;
            }
        }
        internal void PauseAll()
        {
            foreach (var item in models) item.Pause();
            error = "已请求暂停所有 AI 助手。";
        }
        // All model events are handled on the editor thread. Work is shared
        // round-robin, with at most one mutation between editor frames.
        internal void Tick(Action<AiDockModel, Action> inContext)
        {
            if (disposed) return;
            var snapshot = models.ToArray();
            long started = Stopwatch.GetTimestamp();
            for (int n = 0; n < snapshot.Length; n++)
            {
                int index = (nextUi + n) % snapshot.Length;
                inContext(snapshot[index], snapshot[index].DrainUi);
                // Let every conversation make progress, without draining all
                // conversations at once when many are active.
                if (Stopwatch.GetTimestamp() - started >= Stopwatch.Frequency / 250)
                { nextUi = (index + 1) % snapshot.Length; break; }
            }
            for (int n = 0; n < snapshot.Length; n++)
            {
                int index = (nextEdit + n) % snapshot.Length;
                bool ran = false;
                inContext(snapshot[index], () => ran = snapshot[index].TryTickEdit());
                if (ran) { nextEdit = (index + 1) % snapshot.Length; break; }
            }
        }
        public void Connect() { error = null; ActiveModel.Connect(); }
        public void SaveChatRemark() { error = null; ActiveModel.SaveChatRemark(); }
        public void Disconnect() { error = null; ActiveModel.Disconnect(); }
        public void SelectImage() => ActiveModel.SelectImage();
        public void PasteImage() => ActiveModel.PasteImage();
        public void AttachImage(string path) => ActiveModel.AttachImage(path);
        public void PickBox() => ActiveModel.PickBox();
        public void SelectBox() => ActiveModel.SelectBox();
        public void ClearBox() => ActiveModel.ClearBox();
        public void SetBox() => ActiveModel.SetBox();
        public void Pause() => ActiveModel.Pause();
        public void Resume() => ActiveModel.Resume();
        public void ToggleRecording() => ActiveModel.ToggleRecording();
        public void SummarizeRecording() => ActiveModel.SummarizeRecording();
        public void Send() { error = null; ActiveModel.Send(); }
        public void ActivateAction() { error = null; ActiveModel.ActivateAction(); }
        public void Dispose()
        {
            if (disposed) return; disposed = true;
            foreach (var item in models) item.Dispose();
        }
    }
}
