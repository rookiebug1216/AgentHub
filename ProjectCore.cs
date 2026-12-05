// AgentHub 项目与窗口绑定核心：不依赖 WinForms，便于宿主和 MCP 共用。
// 设计原则：HWND 只是当前证据的一部分，不是持久项目身份；任何不确定都必须阻断路由。
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace AgentHub.Core
{
    // 一个已注册的本地项目。projectId 一经创建不再随目录或显示名变化。
    public class ProjectCfg
    {
        public string id { get; set; }
        public string name { get; set; }
        public string rootPath { get; set; }
        public bool deliveryPaused { get; set; }
        public string createdAt { get; set; }
        public string updatedAt { get; set; }

        public ProjectCfg()
        {
            id = "";
            name = "";
            rootPath = "";
            deliveryPaused = false;
            createdAt = "";
            updatedAt = "";
        }
    }

    // 窗口级项目绑定。agentConfigId 对应 AgentCfg.id；hwnd/title/processPath 都是恢复时的证据。
    // 不把项目直接挂在 AgentCfg 上，因为同一个配置条目运行时可能切换到不同 HWND。
    public class WindowBindingCfg
    {
        public string id { get; set; }
        public string agentConfigId { get; set; }
        public string clientType { get; set; }
        public long hwnd { get; set; }
        public string processPath { get; set; }
        public string windowTitle { get; set; }
        public string projectId { get; set; }
        public string confirmedAt { get; set; }

        public WindowBindingCfg()
        {
            id = "";
            agentConfigId = "";
            clientType = "";
            processPath = "";
            windowTitle = "";
            projectId = "";
            confirmedAt = "";
        }
    }

    // 宿主发布到总线的只读项目目录，供 MCP/CLI 校验 project_id 和补全 workspace。
    public class ProjectCatalog
    {
        public List<ProjectCfg> projects { get; set; }

        public ProjectCatalog()
        {
            projects = new List<ProjectCfg>();
        }
    }

    // 发送消息时的显式关联。回复消息可从 reply_to 继承其中大部分字段。
    public class MessageContext
    {
        public string projectId = "";
        public string workspace = "";
        public string workflowId = "";
        public string runId = "";
        public string stepId = "";
        public string correlationId = "";
    }

    // 某一时刻从操作系统读取到的窗口证据。
    public class WindowEvidence
    {
        public long Hwnd;
        public bool Exists;
        public bool Visible;
        public string ProcessPath = "";
        public string Title = "";
    }

    // 由宿主实现；测试可提供确定性的证据集合，不操作真实窗口。
    public interface IProjectWindowProvider
    {
        WindowEvidence Inspect(long hwnd);
        IList<WindowEvidence> EnumerateClientWindows(string clientType);
    }

    public class ProjectResolveResult
    {
        public bool Ok;
        // ok / project_missing / project_directory_missing / target_unbound /
        // target_ambiguous / binding_stale / window_not_found / process_mismatch /
        // title_changed / title_ambiguous / invalid_request
        public string Code = "";
        public string Error = "";
        public ProjectCfg Project;
        public WindowBindingCfg Binding;
        public WindowEvidence Evidence;
    }

    // 队列策略的最小消息视图，不依赖 WinForms，可直接做确定性验证。
    public class QueueTask
    {
        public string Id = "";
        public string ProjectId = "";
        public string Type = "task";
        public string State = "new";
        public string DeliveryState = "pending";
        public long CreatedTicks;
    }

    public static class DeliveryQueuePolicy
    {
        public static bool IsTerminal(string taskState)
        {
            return taskState == "done" || taskState == "failed";
        }

        public static bool IsOpen(string taskState)
        {
            return taskState == "new" || taskState == "read" || taskState == "working" ||
                taskState == "input_required";
        }

        public static string Key(string clientType, string projectId)
        {
            return ProjectManager.NormalizeClient(clientType) + "|" + (projectId ?? "");
        }

        // 同项目只要还有一条“已回车且未终结”的任务，就不能插入下一条。
        // 已读、处理中、等待输入都算未终结；只有明确 done/failed 才释放队列。
        public static bool HasRunningTask(IList<QueueTask> tasks, string projectId, string excludeId)
        {
            if (tasks == null) return false;
            for (int i = 0; i < tasks.Count; i++)
            {
                QueueTask t = tasks[i];
                if (t == null || t.Id == excludeId) continue;
                if ((t.ProjectId ?? "") != (projectId ?? "")) continue;
                if (t.DeliveryState != "submitted") continue;
                // 结果、提问和通知不是新的执行任务，不能占住同一项目的 FIFO。
                if (!string.IsNullOrEmpty(t.Type) && t.Type != "task") continue;
                if (IsOpen(t.State)) return true;
            }
            return false;
        }
    }

    public static class ProjectManager
    {
        public static string NowText()
        {
            return DateTime.Now.ToString("yyyy-MM-ddTHH:mm:sszzz");
        }

        public static string NormalizeClient(string value)
        {
            string n = (value ?? "").Trim().ToLowerInvariant();
            if (n.IndexOf("doubao", StringComparison.Ordinal) >= 0 || n.IndexOf("豆包", StringComparison.Ordinal) >= 0)
                return "doubao";
            if (n.IndexOf("trae", StringComparison.Ordinal) >= 0) return "trae";
            if (n.IndexOf("workbuddy", StringComparison.Ordinal) >= 0 || n.IndexOf("work buddy", StringComparison.Ordinal) >= 0)
                return "workbuddy";
            string safe = Regex.Replace(n, "[^0-9a-z._-]+", "");
            return safe;
        }

        // 统一目录大小写规则由调用方决定；这里只规范化绝对路径和末尾分隔符，避免擅自改变大小写。
        public static string NormalizeDirectory(string path)
        {
            if (path == null) return "";
            string p = path.Trim();
            if (p.Length == 0) return "";
            p = Path.GetFullPath(p);
            string root = Path.GetPathRoot(p);
            if (p.Length > (root == null ? 0 : root.Length))
                p = p.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return p;
        }

        public static bool IsSamePath(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            try
            {
                return string.Equals(NormalizeDirectory(a), NormalizeDirectory(b), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public static bool IsPathInside(string candidate, string root)
        {
            if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(root)) return false;
            try
            {
                string c = NormalizeDirectory(candidate);
                string r = NormalizeDirectory(root);
                if (string.Equals(c, r, StringComparison.OrdinalIgnoreCase)) return true;
                string prefix = r;
                if (!prefix.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                    prefix += Path.DirectorySeparatorChar;
                return c.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public static ProjectCfg FindProject(IList<ProjectCfg> projects, string projectId)
        {
            if (projects == null || string.IsNullOrEmpty(projectId)) return null;
            for (int i = 0; i < projects.Count; i++)
                if (projects[i] != null && projects[i].id == projectId) return projects[i];
            return null;
        }

        // CLI 当前目录只能作为线索：若同时位于嵌套项目中，选择最深、最具体的项目。
        public static ProjectCfg FindProjectByDirectory(IList<ProjectCfg> projects, string directory)
        {
            if (projects == null || string.IsNullOrEmpty(directory)) return null;
            ProjectCfg best = null;
            for (int i = 0; i < projects.Count; i++)
            {
                ProjectCfg p = projects[i];
                if (p == null || string.IsNullOrEmpty(p.rootPath)) continue;
                if (!IsPathInside(directory, p.rootPath)) continue;
                if (best == null || NormalizeDirectory(p.rootPath).Length > NormalizeDirectory(best.rootPath).Length)
                    best = p;
            }
            return best;
        }

        public static bool CreateProject(IList<ProjectCfg> projects, string name, string rootPath,
            out ProjectCfg project, out string error)
        {
            project = null;
            error = "";
            if (projects == null) { error = "项目列表未初始化"; return false; }
            if (name == null || name.Trim().Length == 0) { error = "请填写项目名称"; return false; }
            string normalized;
            try { normalized = NormalizeDirectory(rootPath); }
            catch (Exception ex) { error = "项目路径无效：" + ex.Message; return false; }
            if (normalized.Length == 0) { error = "请选择项目目录"; return false; }
            if (!Directory.Exists(normalized)) { error = "项目目录不存在：" + normalized; return false; }
            for (int i = 0; i < projects.Count; i++)
            {
                if (projects[i] != null && IsSamePath(projects[i].rootPath, normalized))
                {
                    error = "该目录已经注册为项目：" + projects[i].name;
                    return false;
                }
            }
            ProjectCfg p = new ProjectCfg();
            p.id = "p" + Guid.NewGuid().ToString("N").Substring(0, 12);
            p.name = name.Trim();
            p.rootPath = normalized;
            p.createdAt = NowText();
            p.updatedAt = p.createdAt;
            projects.Add(p);
            project = p;
            return true;
        }

        public static bool UpdateProject(IList<ProjectCfg> projects, string projectId, string name,
            string rootPath, out string error)
        {
            error = "";
            ProjectCfg p = FindProject(projects, projectId);
            if (p == null) { error = "项目不存在"; return false; }
            if (name == null || name.Trim().Length == 0) { error = "项目名称不能为空"; return false; }
            string normalized;
            try { normalized = NormalizeDirectory(rootPath); }
            catch (Exception ex) { error = "项目路径无效：" + ex.Message; return false; }
            if (!Directory.Exists(normalized)) { error = "项目目录不存在：" + normalized; return false; }
            for (int i = 0; i < projects.Count; i++)
            {
                ProjectCfg other = projects[i];
                if (other == null || other.id == projectId) continue;
                if (IsSamePath(other.rootPath, normalized)) { error = "该目录已属于另一个项目：" + other.name; return false; }
            }
            p.name = name.Trim();
            p.rootPath = normalized;
            p.updatedAt = NowText();
            return true;
        }

        public static bool RemoveProject(IList<ProjectCfg> projects, IList<WindowBindingCfg> bindings,
            string projectId, out string error)
        {
            error = "";
            if (FindProject(projects, projectId) == null) { error = "项目不存在"; return false; }
            if (bindings != null)
            {
                for (int i = 0; i < bindings.Count; i++)
                    if (bindings[i] != null && bindings[i].projectId == projectId)
                    {
                        error = "仍有窗口绑定到该项目，请先解除全部绑定";
                        return false;
                    }
            }
            for (int i = projects.Count - 1; i >= 0; i--)
                if (projects[i] != null && projects[i].id == projectId) projects.RemoveAt(i);
            return true;
        }

        public static WindowBindingCfg FindWindowBinding(IList<WindowBindingCfg> bindings,
            string clientType, long hwnd)
        {
            if (bindings == null || hwnd == 0) return null;
            string client = NormalizeClient(clientType);
            for (int i = 0; i < bindings.Count; i++)
            {
                WindowBindingCfg b = bindings[i];
                if (b == null || b.hwnd != hwnd) continue;
                if (NormalizeClient(b.clientType) == client) return b;
            }
            return null;
        }

        public static List<WindowBindingCfg> FindProjectBindings(IList<WindowBindingCfg> bindings,
            string clientType, string projectId)
        {
            List<WindowBindingCfg> result = new List<WindowBindingCfg>();
            if (bindings == null || string.IsNullOrEmpty(projectId)) return result;
            string client = NormalizeClient(clientType);
            for (int i = 0; i < bindings.Count; i++)
            {
                WindowBindingCfg b = bindings[i];
                if (b == null || b.projectId != projectId) continue;
                if (NormalizeClient(b.clientType) != client) continue;
                result.Add(b);
            }
            return result;
        }

        // 绑定是用户明确确认的动作。replaceExisting=false 时，遇到“同项目其他窗口”或
        // “同窗口其他项目”返回冲突；UI 必须解释并取得第二次确认后才允许强制替换。
        public static bool BindWindow(IList<WindowBindingCfg> bindings, string agentConfigId,
            string clientType, WindowEvidence evidence, string projectId, bool replaceExisting,
            out WindowBindingCfg binding, out string error)
        {
            binding = null;
            error = "";
            if (bindings == null) { error = "绑定列表未初始化"; return false; }
            string client = NormalizeClient(clientType);
            if (client.Length == 0) { error = "无法识别客户端类型"; return false; }
            if (string.IsNullOrEmpty(projectId)) { error = "请选择要绑定的项目"; return false; }
            if (evidence == null || !evidence.Exists || evidence.Hwnd == 0) { error = "目标窗口已失效，请重新选择"; return false; }
            if (string.IsNullOrEmpty(evidence.ProcessPath)) { error = "无法读取窗口进程路径，不能安全绑定"; return false; }
            if (string.IsNullOrEmpty(evidence.Title)) { error = "窗口标题为空，无法形成完整的恢复证据"; return false; }

            for (int i = 0; i < bindings.Count; i++)
            {
                WindowBindingCfg b = bindings[i];
                if (b == null || b.id == "") continue;
                bool sameWindow = b.hwnd == evidence.Hwnd && NormalizeClient(b.clientType) == client;
                bool sameProject = b.projectId == projectId && NormalizeClient(b.clientType) == client;
                if ((sameWindow && b.projectId != projectId) || (sameProject && b.hwnd != evidence.Hwnd))
                {
                    if (!replaceExisting)
                    {
                        error = sameWindow
                            ? "该窗口已绑定到另一个项目；继续将解除旧项目绑定。"
                            : "该项目在此客户端已有其他绑定窗口；继续将替换旧窗口。";
                        return false;
                    }
                }
            }

            // 强制替换时同时清理同窗口旧项目和同项目旧窗口，维持一个窗口最多一个项目、
            // 一个（客户端，项目）最多一个有效绑定。
            for (int i = bindings.Count - 1; i >= 0; i--)
            {
                WindowBindingCfg b = bindings[i];
                if (b == null) { bindings.RemoveAt(i); continue; }
                bool removeWindow = b.hwnd == evidence.Hwnd && NormalizeClient(b.clientType) == client;
                bool removeProject = b.projectId == projectId && NormalizeClient(b.clientType) == client;
                if (removeWindow || removeProject) bindings.RemoveAt(i);
            }

            WindowBindingCfg item = new WindowBindingCfg();
            item.id = "b" + Guid.NewGuid().ToString("N").Substring(0, 12);
            item.agentConfigId = agentConfigId ?? "";
            item.clientType = client;
            item.hwnd = evidence.Hwnd;
            item.processPath = evidence.ProcessPath;
            item.windowTitle = evidence.Title;
            item.projectId = projectId;
            item.confirmedAt = NowText();
            bindings.Add(item);
            binding = item;
            return true;
        }

        public static bool UnbindWindow(IList<WindowBindingCfg> bindings, string clientType, long hwnd)
        {
            if (bindings == null) return false;
            WindowBindingCfg b = FindWindowBinding(bindings, clientType, hwnd);
            if (b == null) return false;
            return bindings.Remove(b);
        }

        // 严格解析投递目标。provider 只读取窗口证据，不负责选择“最近窗口”。
        public static ProjectResolveResult ResolveTarget(IList<ProjectCfg> projects,
            IList<WindowBindingCfg> bindings, string clientType, string projectId,
            IProjectWindowProvider provider)
        {
            ProjectResolveResult result = new ProjectResolveResult();
            string client = NormalizeClient(clientType);
            if (string.IsNullOrEmpty(projectId))
            {
                result.Code = "project_missing";
                result.Error = "消息没有项目归属，已阻止跨项目自动投递";
                return result;
            }
            result.Project = FindProject(projects, projectId);
            if (result.Project == null)
            {
                result.Code = "project_missing";
                result.Error = "项目不存在或已被删除：" + projectId;
                return result;
            }
            if (!Directory.Exists(result.Project.rootPath))
            {
                result.Code = "project_directory_missing";
                result.Error = "项目目录不存在：" + result.Project.rootPath;
                return result;
            }

            List<WindowBindingCfg> candidates = FindProjectBindings(bindings, client, projectId);
            if (candidates.Count == 0)
            {
                result.Code = "target_unbound";
                result.Error = "该项目还没有绑定 " + client + " 窗口";
                return result;
            }
            if (candidates.Count > 1)
            {
                result.Code = "target_ambiguous";
                result.Error = "该项目存在多个窗口绑定，需在协同中心保留唯一目标";
                return result;
            }
            result.Binding = candidates[0];
            if (provider == null)
            {
                result.Code = "invalid_request";
                result.Error = "窗口证据提供器未初始化";
                return result;
            }

            WindowEvidence ev = provider.Inspect(result.Binding.hwnd);
            result.Evidence = ev;
            if (ev == null || !ev.Exists)
            {
                result.Code = "window_not_found";
                result.Error = "绑定窗口已关闭或 HWND 已失效，请重新选择项目窗口";
                return result;
            }
            if (!SameProcessPath(result.Binding.processPath, ev.ProcessPath))
            {
                result.Code = "process_mismatch";
                result.Error = "当前 HWND 所属进程与绑定时不一致，可能发生了句柄复用";
                return result;
            }
            if (!string.Equals(result.Binding.windowTitle, ev.Title, StringComparison.Ordinal))
            {
                result.Code = "title_changed";
                result.Error = "窗口标题已变化，请确认当前聊天窗口后重新绑定项目";
                return result;
            }

            // 即使 HWND 和标题自洽，也要排除同客户端另一个窗口拥有完全相同标题的歧义。
            IList<WindowEvidence> peers = null;
            try { peers = provider.EnumerateClientWindows(client); }
            catch { peers = null; }
            if (peers != null)
            {
                int sameTitle = 0;
                for (int i = 0; i < peers.Count; i++)
                {
                    WindowEvidence p = peers[i];
                    if (p == null || !p.Exists || !p.Visible) continue;
                    if (!string.Equals(p.Title, result.Binding.windowTitle, StringComparison.Ordinal)) continue;
                    if (!SameProcessPath(result.Binding.processPath, p.ProcessPath)) continue;
                    sameTitle++;
                }
                if (sameTitle > 1)
                {
                    result.Code = "title_ambiguous";
                    result.Error = "存在多个进程路径和标题相同的窗口，无法唯一确认目标，请重新手动选择";
                    return result;
                }
            }

            result.Ok = true;
            result.Code = "ok";
            return result;
        }

        static bool SameProcessPath(string expected, string actual)
        {
            if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(actual)) return false;
            try
            {
                return string.Equals(NormalizeDirectory(expected), NormalizeDirectory(actual),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
    }
}
