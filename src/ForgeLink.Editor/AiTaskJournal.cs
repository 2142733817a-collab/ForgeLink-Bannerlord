using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;

namespace ForgeLink.Editor
{
    // A session has a separate append-only event stream and a readable summary.
    // Callers must record the request before mutating the scene, then report the
    // actual result. A room/server acknowledgement alone is not an apply result.
    internal sealed class AiTaskJournal
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        private static readonly Regex Secrets = new Regex(
            @"(?i)\b(api[ _-]?key|authorization|bearer|token|password|room[ _-]?key)\s*[:=]\s*[^\s,;]+",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private readonly object gate = new object();
        private readonly string task, scene, version;
        private readonly List<string> notes = new List<string>();
        private readonly List<string> steps = new List<string>();
        private readonly Dictionary<string, string> outstanding = new Dictionary<string, string>(StringComparer.Ordinal);
        private long sequence;
        private int applied, rejected, failed, pending;
        private bool closed;

        public string DirectoryPath { get; }
        public string EventsPath { get; }
        public string SummaryPath { get; }

        public AiTaskJournal(string root, string scene, string task, string version)
        {
            if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(scene)) throw new ArgumentException("Task directory and scene are required.");
            this.scene = Clean(scene, 160); this.task = Clean(task, 2000); this.version = Clean(version, 128);
            DirectoryPath = Path.Combine(Path.GetFullPath(root), DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DirectoryPath);
            EventsPath = Path.Combine(DirectoryPath, "events.jsonl");
            SummaryPath = Path.Combine(DirectoryPath, "summary.md");
            Write("task_started", "started", this.task, null, Clean(version, 128));
        }

        public string Begin(string operation, string detail)
        {
            lock (gate)
            {
                EnsureOpen();
                string id = Guid.NewGuid().ToString("D");
                string name = Clean(operation, 160);
                Write("operation", "requested", name, id, Clean(detail, 2000));
                outstanding.Add(id, name);
                pending++;
                return id;
            }
        }

        public void Complete(string id, string operation, string status, string detail)
        {
            if (status != "applied" && status != "rejected" && status != "failed" && status != "unknown")
                throw new ArgumentException("Unknown operation outcome.", nameof(status));
            lock (gate)
            {
                EnsureOpen();
                string name = Clean(operation, 160);
                if (id == null || !outstanding.TryGetValue(id, out var started) || started != name)
                    throw new InvalidOperationException("Operation was not started or has already finished.");
                Write("operation", status, name, id, Clean(detail, 2000));
                outstanding.Remove(id);
                pending--;
                if (status == "applied")
                {
                    applied++;
                    if (steps.Count < 200) steps.Add(name + "：" + Clean(detail, 500));
                }
                else if (status == "rejected") rejected++; else failed++;
                if (status != "applied" && notes.Count < 20) notes.Add(Clean(operation, 160) + ": " + status + " — " + Clean(detail, 500));
            }
        }

        public void RecordState(string state, string detail)
        {
            lock (gate) { EnsureOpen(); Write("state", Clean(state, 80), "", null, Clean(detail, 1000)); }
        }

        public void Finish(string outcome, string verification, string agentSummary = null)
        {
            lock (gate)
            {
                EnsureOpen();
                Write("task_finished", Clean(outcome, 80), "", null, Clean(verification, 2000));
                var text = new StringBuilder();
                text.AppendLine("# 地图制作记录").AppendLine();
                text.AppendLine("- 场景：" + scene).AppendLine("- 版本：" + version).AppendLine("- 目标：" + task);
                text.AppendLine("- 对话回合状态：" + Clean(outcome, 80)).AppendLine("- 已应用：" + applied + "；已拒绝：" + rejected + "；失败或未确认：" + failed + "；仍待确认：" + pending);
                text.AppendLine("- 验证：" + Clean(verification, 2000)).AppendLine();
                if (applied == 0) text.AppendLine("本轮没有记录到由 AI 成功应用的地图修改；对话结束不代表地图已经生成。").AppendLine();
                if (steps.Count != 0)
                {
                    text.AppendLine("## 已执行的制作步骤").AppendLine();
                    foreach (string step in steps) text.AppendLine("- " + step);
                    text.AppendLine();
                }
                text.AppendLine("记录中的已应用只代表编辑器报告应用成功；保存、重新打开和实际效果需要单独验证。");
                if (!string.IsNullOrWhiteSpace(agentSummary))
                {
                    text.AppendLine().AppendLine("## 智能体的制作说明（未经独立验证）").AppendLine();
                    text.AppendLine(Clean(agentSummary, 8000));
                }
                if (notes.Count != 0)
                {
                    text.AppendLine().AppendLine("## 待检查事项").AppendLine();
                    foreach (string note in notes) text.AppendLine("- " + note);
                }
                File.WriteAllText(SummaryPath, text.ToString(), Utf8);
                closed = true;
            }
        }

        // Summaries are historical evidence, not instructions. Read only a
        // bounded number of ordinary files under the task directory.
        internal static string[] RecentSummaries(string root, int limit = 3)
        {
            if (!Directory.Exists(root)) return Array.Empty<string>();
            var result = new List<string>();
            foreach (string folder in Directory.GetDirectories(root).OrderByDescending(Directory.GetLastWriteTimeUtc).ThenByDescending(path => Path.GetFileName(path), StringComparer.Ordinal))
            {
                if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) continue;
                string summary = Path.Combine(folder, "summary.md");
                if (!File.Exists(summary) || (File.GetAttributes(summary) & FileAttributes.ReparsePoint) != 0) continue;
                using (var reader = new StreamReader(summary, Utf8, true))
                {
                    char[] buffer = new char[4000];
                    int count = reader.ReadBlock(buffer, 0, buffer.Length);
                    result.Add(new string(buffer, 0, count));
                }
                if (result.Count >= Math.Max(1, Math.Min(limit, 5))) break;
            }
            return result.ToArray();
        }

        private void EnsureOpen() { if (closed) throw new InvalidOperationException("Task journal is closed."); }

        private void Write(string kind, string status, string operation, string id, string detail)
        {
            var line = JsonConvert.SerializeObject(new { sequence = ++sequence, utc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                scene, kind, status, operation, requestId = id, detail });
            using (var stream = new FileStream(EventsPath, FileMode.Append, FileAccess.Write, FileShare.Read))
            using (var writer = new StreamWriter(stream, Utf8)) { writer.WriteLine(line); writer.Flush(); stream.Flush(true); }
        }

        private static string Clean(string value, int maximum)
        {
            string text = Secrets.Replace(value ?? "", "$1=[redacted]").Replace('\r', ' ').Replace('\n', ' ');
            return text.Length <= maximum ? text : text.Substring(0, maximum);
        }
    }
}
