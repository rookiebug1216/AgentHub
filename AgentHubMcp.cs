// AgentHubMcp — AgentHub 消息总线的 MCP 服务端（stdio JSON-RPC 2.0）
// 让 agent 自己收发总线消息：agents_list / msg_send / msg_inbox / msg_mark
// 编译：csc /target:exe /out:AgentHubMcp.exe /r:System.dll /r:System.Core.dll /r:System.Web.Extensions.dll /resource:skills\agenthub-bus\SKILL.md,AgentHubMcp.SKILL.md AgentHubMcp.cs
// 约定：stdout 只输出 JSON-RPC 报文，日志一律走 stderr，绝不污染协议流
// SKILL.md 编进 exe：发布包即使漏带 skills 目录，install.ps1 也能用 --skill 取出来安装
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using AgentHub.Core;

namespace AgentHubMcp
{
    class BusMsg
    {
        public string id;
        public string from;
        public string to;
        public string type;
        public string reply_to;
        public string subject;
        public string body;
        public List<string> files = new List<string>();
        public string created;
        public string state;
        // 项目与工作流关联。旧消息这些字段为空，不能据此推断项目。
        public string project_id;
        public string workspace;
        public string workflow_id;
        public string run_id;
        public string step_id;
        public string correlation_id;
        // 宿主维护的投递证据，与 Agent 任务状态 state 分开。
        public string delivery_state;
        public string delivery_error;
        public string delivered_at;
        public string task_updated_at;
        public int delivery_attempts;
        public string FilePath;

        public BusMsg()
        {
            id = ""; from = ""; to = ""; type = ""; subject = ""; body = "";
            reply_to = ""; created = ""; state = "new"; FilePath = "";
            project_id = ""; workspace = ""; workflow_id = ""; run_id = "";
            step_id = ""; correlation_id = ""; delivery_state = "pending";
            delivery_error = ""; delivered_at = ""; task_updated_at = "";
        }
    }

    static class AppPaths
    {
        public static string ExeDir
        {
            get { return Path.GetDirectoryName(Path.GetFullPath(Environment.GetCommandLineArgs()[0])); }
        }

        public static bool CanWrite(string dir)
        {
            try
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
                string probe = Path.Combine(dir, ".agenthub-write-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "1", new UTF8Encoding(false));
                File.Delete(probe);
                return true;
            }
            catch { return false; }
        }

        public static string DataDir
        {
            get
            {
                string dir = ExeDir;
                if (CanWrite(dir)) return dir;
                string local = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgentHub");
                Directory.CreateDirectory(local);
                return local;
            }
        }

        public static string BusRoot
        {
            get
            {
                string explicitRoot = Environment.GetEnvironmentVariable("AGENTHUB_BUS");
                if (!string.IsNullOrEmpty(explicitRoot)) return Path.GetFullPath(explicitRoot);
                return Path.Combine(DataDir, "bus");
            }
        }
    }

    static class Bus
    {
        public static string Root = "";
        public static JavaScriptSerializer JS = new JavaScriptSerializer();

        public static void Init()
        {
            Root = AppPaths.BusRoot;
            Directory.CreateDirectory(Root);
            Directory.CreateDirectory(Path.Combine(Root, "inbox"));
            Directory.CreateDirectory(Path.Combine(Root, "archive"));
            string[] ids = { "doubao", "trae", "workbuddy" };
            for (int i = 0; i < ids.Length; i++) Directory.CreateDirectory(Inbox(ids[i]));
        }

        public static string Inbox(string agent)
        {
            string safe = IdOf(agent);
            if (safe.Length == 0 || safe == "." || safe == "..")
                throw new ArgumentException("无效的 agent id：" + (agent ?? ""));
            return Path.Combine(Path.Combine(Root, "inbox"), safe);
        }

        public static bool ValidType(string type)
        {
            return type == "task" || type == "result" || type == "question" || type == "note";
        }

        public static bool ValidTaskState(string state)
        {
            return state == "new" || state == "read" || state == "working" ||
                state == "input_required" || state == "done" || state == "failed";
        }

        // 项目目录是宿主配置的只读投影；文件不存在表示用户尚未启用项目隔离。
        public static List<ProjectCfg> ReadProjects()
        {
            try
            {
                string path = Path.Combine(Root, "projects.json");
                if (!File.Exists(path)) return new List<ProjectCfg>();
                ProjectCatalog catalog = JS.Deserialize<ProjectCatalog>(ReadAllShared(path));
                return catalog != null && catalog.projects != null ? catalog.projects : new List<ProjectCfg>();
            }
            catch { return new List<ProjectCfg>(); }
        }

        static Mutex Gate()
        {
            return new Mutex(false, @"Local\AgentHub.Bus.v1");
        }

        public static void AtomicWriteText(string path, string text, bool overwrite = true)
        {
            string dir = Path.GetDirectoryName(path);
            Directory.CreateDirectory(dir);
            if (!overwrite && File.Exists(path)) throw new IOException("目标文件已存在：" + path);
            string tmp = Path.Combine(dir, ".tmp-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (FileStream fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (StreamWriter sw = new StreamWriter(fs, new UTF8Encoding(false)))
                {
                    sw.Write(text);
                    sw.Flush();
                    fs.Flush(true);
                }
                if (overwrite && File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        // id 在任一收件箱或归档（含 YYYY-MM 子目录）里出现过就算用过
        public static bool IdUsedAnywhere(string id)
        {
            try
            {
                string f = id + ".json";
                string inbox = Path.Combine(Root, "inbox");
                if (Directory.Exists(inbox) && Directory.GetFiles(inbox, f, SearchOption.AllDirectories).Length > 0)
                    return true;
                string arch = Path.Combine(Root, "archive");
                if (Directory.Exists(arch) && Directory.GetFiles(arch, f, SearchOption.AllDirectories).Length > 0)
                    return true;
            }
            catch { }
            return false;
        }

        public static string IdOf(string name)
        {
            if (name == null || name.Length == 0) return "";
            string n = name.ToLowerInvariant();
            if (n.IndexOf("doubao") >= 0 || n.IndexOf("豆包") >= 0) return "doubao";
            if (n.IndexOf("trae") >= 0) return "trae";
            if (n.IndexOf("workbuddy") >= 0 || n.IndexOf("work buddy") >= 0) return "workbuddy";
            string s = Regex.Replace(name, "[^0-9A-Za-z._-]+", "").ToLowerInvariant();
            return s.Length > 0 ? s : "agent";
        }

        public static string NameOf(string id)
        {
            if (id == "doubao") return "Doubao";
            if (id == "trae") return "Trae CN";
            if (id == "workbuddy") return "WorkBuddy";
            return id == null ? "" : id;
        }

        static string J(string s)
        {
            if (s == null) return "\"\"";
            StringBuilder sb = new StringBuilder("\"");
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '"') sb.Append("\\\"");
                else if (c == '\\') sb.Append("\\\\");
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\r') sb.Append("\\r");
                else if (c == '\t') sb.Append("\\t");
                else if (c < 32) sb.Append("\\u").Append(((int)c).ToString("x4"));
                else sb.Append(c);
            }
            sb.Append("\"");
            return sb.ToString();
        }

        static string Render(BusMsg m)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append("  \"id\": ").Append(J(m.id)).Append(",\n");
            sb.Append("  \"from\": ").Append(J(m.from)).Append(",\n");
            sb.Append("  \"to\": ").Append(J(m.to)).Append(",\n");
            sb.Append("  \"type\": ").Append(J(m.type)).Append(",\n");
            sb.Append("  \"reply_to\": ").Append(J(m.reply_to)).Append(",\n");
            sb.Append("  \"subject\": ").Append(J(m.subject)).Append(",\n");
            sb.Append("  \"body\": ").Append(J(m.body)).Append(",\n");
            sb.Append("  \"files\": [");
            for (int i = 0; i < m.files.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(J(m.files[i]));
            }
            sb.Append("],\n");
            sb.Append("  \"created\": ").Append(J(m.created)).Append(",\n");
            sb.Append("  \"state\": ").Append(J(m.state)).Append(",\n");
            sb.Append("  \"project_id\": ").Append(J(m.project_id)).Append(",\n");
            sb.Append("  \"workspace\": ").Append(J(m.workspace)).Append(",\n");
            sb.Append("  \"workflow_id\": ").Append(J(m.workflow_id)).Append(",\n");
            sb.Append("  \"run_id\": ").Append(J(m.run_id)).Append(",\n");
            sb.Append("  \"step_id\": ").Append(J(m.step_id)).Append(",\n");
            sb.Append("  \"correlation_id\": ").Append(J(m.correlation_id)).Append(",\n");
            sb.Append("  \"delivery_state\": ").Append(J(m.delivery_state)).Append(",\n");
            sb.Append("  \"delivery_error\": ").Append(J(m.delivery_error)).Append(",\n");
            sb.Append("  \"delivered_at\": ").Append(J(m.delivered_at)).Append(",\n");
            sb.Append("  \"task_updated_at\": ").Append(J(m.task_updated_at)).Append(",\n");
            sb.Append("  \"delivery_attempts\": ").Append(m.delivery_attempts.ToString()).Append("\n");
            sb.Append("}\n");
            return sb.ToString();
        }

        static string G(Dictionary<string, object> d, string k)
        {
            object v;
            if (d != null && d.TryGetValue(k, out v) && v != null) return v as string ?? v.ToString();
            return "";
        }

        public static string ReadAllShared(string path)
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            using (StreamReader sr = new StreamReader(fs, Encoding.UTF8))
                return sr.ReadToEnd();
        }

        public static BusMsg Load(string path)
        {
            try
            {
                string txt = ReadAllShared(path);
                Dictionary<string, object> d = JS.DeserializeObject(txt) as Dictionary<string, object>;
                if (d == null) return null;
                BusMsg m = new BusMsg();
                m.id = G(d, "id");
                m.from = G(d, "from");
                m.to = G(d, "to");
                m.type = G(d, "type");
                m.reply_to = G(d, "reply_to");
                m.subject = G(d, "subject");
                m.body = G(d, "body");
                m.created = G(d, "created");
                m.state = G(d, "state");
                if (m.state.Length == 0) m.state = "new";
                m.project_id = G(d, "project_id");
                m.workspace = G(d, "workspace");
                m.workflow_id = G(d, "workflow_id");
                m.run_id = G(d, "run_id");
                m.step_id = G(d, "step_id");
                m.correlation_id = G(d, "correlation_id");
                m.delivery_state = G(d, "delivery_state");
                m.delivery_error = G(d, "delivery_error");
                m.delivered_at = G(d, "delivered_at");
                m.task_updated_at = G(d, "task_updated_at");
                int attempts;
                if (int.TryParse(G(d, "delivery_attempts"), out attempts)) m.delivery_attempts = attempts;
                object fl;
                if (d.TryGetValue("files", out fl) && fl is object[])
                {
                    object[] arr = (object[])fl;
                    for (int i = 0; i < arr.Length; i++) if (arr[i] != null) m.files.Add(arr[i].ToString());
                }
                m.FilePath = path;
                return m;
            }
            catch { return null; }
        }

        public static BusMsg Send(string from, string to, string type, string subject, string body,
            List<string> files, string replyTo, out string err)
        {
            return Send(from, to, type, subject, body, files, replyTo, null, false, out err);
        }

        // context 仅允许宿主工作流显式传入；普通 MCP/CLI 传 null，不能自行设置 run/step。
        public static BusMsg Send(string from, string to, string type, string subject, string body,
            List<string> files, string replyTo, MessageContext context, bool trustedWorkflow, out string err)
        {
            err = "";
            if (from == null || from.Length == 0) { err = "缺少 from：请在这个 MCP 的配置里设置环境变量 AGENTHUB_AGENT（doubao|trae|workbuddy）"; return null; }
            from = IdOf(from);
            if (from == "." || from == "..") { err = "无效的 from"; return null; }
            to = IdOf(to);
            if (to.Length == 0 || to == "." || to == "..") { err = "缺少有效的 to"; return null; }
            if (from == to) { err = "不能发给自己（from=" + from + "）"; return null; }
            string msgType = type != null && type.Length > 0 ? type : "task";
            if (!ValidType(msgType)) { err = "type 只能是 task / result / question / note"; return null; }
            bool got = false;
            Mutex gate = Gate();
            try
            {
                got = gate.WaitOne(5000);
                if (!got) { err = "消息总线正忙，请稍后重试"; return null; }
                BusMsg m = new BusMsg();
                m.from = from;
                m.to = to;
                m.type = msgType;
                m.subject = subject != null ? subject : "";
                m.body = body != null ? body : "";
                m.reply_to = replyTo != null ? replyTo : "";
                m.created = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:sszzz");
                m.state = "new";
                m.delivery_state = "pending";
                m.task_updated_at = m.created;

                List<ProjectCfg> projects = ReadProjects();
                MessageContext inherited = null;
                if (m.reply_to.Length > 0)
                {
                    BusMsg original = FindMessageById(m.reply_to);
                    if (original == null) { err = "reply_to 原消息不存在：" + m.reply_to; return null; }
                    inherited = new MessageContext();
                    inherited.projectId = original.project_id;
                    inherited.workspace = original.workspace;
                    inherited.workflowId = original.workflow_id;
                    inherited.runId = original.run_id;
                    inherited.stepId = original.step_id;
                    inherited.correlationId = original.correlation_id;
                }

                string requestedProject = context != null ? (context.projectId ?? "") : "";
                if (requestedProject.Length == 0 && inherited != null)
                    requestedProject = inherited.projectId ?? "";
                if (requestedProject.Length == 0)
                {
                    // CLI 子进程的当前目录只是线索；同时命中嵌套项目时取最深目录。
                    try
                    {
                        ProjectCfg guessed = ProjectManager.FindProjectByDirectory(projects, Environment.CurrentDirectory);
                        if (guessed != null) requestedProject = guessed.id;
                    }
                    catch { }
                }

                ProjectCfg project = ProjectManager.FindProject(projects, requestedProject);
                if (requestedProject.Length > 0)
                {
                    if (project == null) { err = "project_id 不在项目注册表中：" + requestedProject; return null; }
                    m.project_id = project.id;
                    m.workspace = project.rootPath;
                }
                else if (inherited != null && inherited.workspace.Length > 0)
                {
                    // 原项目已从目录删除时，回复仍保留快照，但路由会因 project_id 为空而阻断。
                    m.workspace = inherited.workspace;
                }

                if (inherited != null)
                {
                    if (m.project_id.Length > 0 && inherited.projectId.Length > 0 && m.project_id != inherited.projectId)
                    {
                        err = "reply_to 属于另一个项目，不能把回复改发到当前 project_id";
                        return null;
                    }
                    m.workflow_id = inherited.workflowId ?? "";
                    m.run_id = inherited.runId ?? "";
                    m.step_id = inherited.stepId ?? "";
                    m.correlation_id = inherited.correlationId ?? "";
                }

                if (trustedWorkflow && context != null)
                {
                    // 宿主新建流程步骤时没有 reply_to，以下字段才允许由可信引擎直接指定。
                    if (m.workflow_id.Length == 0) m.workflow_id = context.workflowId ?? "";
                    if (m.run_id.Length == 0) m.run_id = context.runId ?? "";
                    if (m.step_id.Length == 0) m.step_id = context.stepId ?? "";
                    if (m.correlation_id.Length == 0)
                        m.correlation_id = context.correlationId.Length > 0 ? context.correlationId : m.run_id + ":" + m.step_id;
                }
                if (m.correlation_id.Length == 0 && m.run_id.Length > 0 && m.step_id.Length > 0)
                    m.correlation_id = m.run_id + ":" + m.step_id;
                if (files != null) m.files.AddRange(files);

                string dir = Inbox(to);
                Directory.CreateDirectory(dir);
                // 锁内查重 + 原子发布，避免并发发送产生同一 ID 或半截 JSON
                string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmssfff");
                for (int k = 1; k <= 200; k++)
                {
                    string id = stamp + "-" + k.ToString("0000");
                    if (IdUsedAnywhere(id)) continue;
                    m.id = id;
                    string path = Path.Combine(dir, id + ".json");
                    try
                    {
                        AtomicWriteText(path, Render(m), false);
                        m.FilePath = path;
                        return m;
                    }
                    catch (IOException) { /* 同名文件已被其他发送者发布，尝试下一个序号 */ }
                }
                err = "无法分配消息 ID，请稍后重试";
                return null;
            }
            catch (Exception ex) { err = ex.Message; return null; }
            finally
            {
                if (got) { try { gate.ReleaseMutex(); } catch { } }
                gate.Dispose();
            }
        }

        // 回复可能来自另一个 Agent 的收件箱，也可能已归档，因此按消息 ID 全局查找。
        public static BusMsg FindMessageById(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            try
            {
                string fileName = id + ".json";
                string inbox = Path.Combine(Root, "inbox");
                if (Directory.Exists(inbox))
                {
                    string[] files = Directory.GetFiles(inbox, fileName, SearchOption.AllDirectories);
                    if (files.Length > 0) return Load(files[0]);
                }
                string archive = Path.Combine(Root, "archive");
                if (Directory.Exists(archive))
                {
                    string[] files = Directory.GetFiles(archive, fileName, SearchOption.AllDirectories);
                    if (files.Length > 0) return Load(files[0]);
                }
            }
            catch { }
            return null;
        }

        public static List<BusMsg> Read(string agent, bool unreadOnly)
        {
            List<BusMsg> list = new List<BusMsg>();
            try
            {
                string dir = Inbox(agent);
                if (!Directory.Exists(dir)) return list;
                string[] fs = Directory.GetFiles(dir, "*.json");
                Array.Sort(fs, StringComparer.Ordinal);
                for (int i = 0; i < fs.Length; i++)
                {
                    BusMsg m = Load(fs[i]);
                    if (m == null) continue;
                    if (unreadOnly && m.state != "new") continue;
                    list.Add(m);
                }
            }
            catch { }
            return list;
        }

        public static int Unread(string agent) { return Read(agent, true).Count; }

        public static bool Mark(BusMsg m, string state)
        {
            if (m == null || m.FilePath == null || m.FilePath.Length == 0) return false;
            bool got = false;
            Mutex gate = Gate();
            try
            {
                got = gate.WaitOne(5000);
                if (!got) return false;
                BusMsg current = Load(m.FilePath);
                if (current == null) return false;
                if (current.state == "done" && state == "read")
                {
                    m.state = "done";
                    return true;
                }
                current.state = state;
                current.task_updated_at = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:sszzz");
                AtomicWriteText(m.FilePath, Render(current));
                m.state = state;
                m.task_updated_at = current.task_updated_at;
                // 明确同步内存中的投递证据，避免调用方误用扫描前的旧值。
                m.delivery_state = current.delivery_state;
                m.delivery_error = current.delivery_error;
                m.delivered_at = current.delivered_at;
                m.delivery_attempts = current.delivery_attempts;
                return true;
            }
            catch { return false; }
            finally
            {
                if (got) { try { gate.ReleaseMutex(); } catch { } }
                gate.Dispose();
            }
        }
    }

    static class Program
    {
        static JavaScriptSerializer JS = new JavaScriptSerializer();
        static string Self = "";

        static void Log(string s)
        {
            try { Console.Error.WriteLine("[agenthub-mcp] " + s); } catch { }
        }

        // 取编译时用 /resource 嵌进来的 skills\agenthub-bus\SKILL.md；老 exe 没嵌入时返回 null
        static string ReadSkill()
        {
            try
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("AgentHubMcp.SKILL.md"))
                {
                    if (s == null) return null;
                    using (StreamReader r = new StreamReader(s, Encoding.UTF8))
                        return r.ReadToEnd();
                }
            }
            catch { return null; }
        }

        static void Main(string[] args)
        {
            try
            {
                Console.OutputEncoding = new UTF8Encoding(false);
                Console.InputEncoding = new UTF8Encoding(false);
            }
            catch { }

            // --skill：打印内嵌的 skill 文本；带路径时直接写成 SKILL.md（install.ps1 装 skill 的兜底通道）
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] != "--skill") continue;
                string skillDest = (i + 1 < args.Length && args[i + 1].Length > 0 && args[i + 1][0] != '-') ? args[i + 1] : "";
                string skillText = ReadSkill();
                if (skillText == null)
                {
                    Console.Error.WriteLine("[agenthub-mcp] 这个 exe 没有内嵌 skill 文本，请用新版 build.ps1 重新编译");
                    Environment.ExitCode = 2;
                    return;
                }
                try
                {
                    if (skillDest.Length > 0) File.WriteAllText(skillDest, skillText, new UTF8Encoding(false));
                    else Console.Write(skillText);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("[agenthub-mcp] 写出 skill 失败：" + ex.Message);
                    Environment.ExitCode = 3;
                }
                return;
            }

            // 初始化失败必须明确退出，不能悄悄在当前工作目录创建另一套 inbox
            try { Bus.Init(); }
            catch (Exception ex)
            {
                Console.Error.WriteLine("[agenthub-mcp] 消息总线目录不可用：" + ex.Message);
                Environment.ExitCode = 4;
                return;
            }
            Self = Bus.IdOf(Environment.GetEnvironmentVariable("AGENTHUB_AGENT"));

            // 先判断是不是命令行模式（cli 模式下不往 stderr 打启动日志，免得混进 skill 的输出）
            bool cli = false;
            for (int i = 0; i < args.Length; i++) if (args[i] == "--cli" || args[i] == "--help") cli = true;
            if (!cli) Log("bus=" + Bus.Root + " self=" + (Self.Length > 0 ? Self : "(未设置 AGENTHUB_AGENT)"));

            // --config：只打印配置片段，方便手动贴进客户端的 MCP 设置（不写任何文件）
            bool printCfg = false;
            for (int i = 0; i < args.Length; i++) if (args[i] == "--config") printCfg = true;
            if (printCfg)
            {
                string exe = Path.GetFullPath(Environment.GetCommandLineArgs()[0]);
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("把下面这段加到客户端的 MCP 配置里（command 是 exe 的绝对路径，env 里指定这个客户端在总线上的身份）：");
                sb.AppendLine();
                string[] ids = { "doubao", "trae", "workbuddy" };
                for (int i = 0; i < ids.Length; i++)
                {
                    sb.AppendLine("// " + Bus.NameOf(ids[i]));
                    sb.AppendLine("{");
                    sb.AppendLine("  \"agenthub\": {");
                    sb.AppendLine("    \"command\": " + JS.Serialize(exe) + ",");
                    sb.AppendLine("    \"args\": [],");
                    sb.AppendLine("    \"env\": { \"AGENTHUB_AGENT\": \"" + ids[i] + "\" }");
                    sb.AppendLine("  }");
                    sb.AppendLine("}");
                    sb.AppendLine();
                }
                Console.WriteLine(sb.ToString());
                return;
            }

            // --cli：给没有 MCP 能力的客户端（豆包 / WorkBuddy 的 skill 体系）用的命令行入口
            if (cli)
            {
                Cli(args);
                return;
            }

            string line;
            while (true)
            {
                line = Console.ReadLine();
                if (line == null) break;
                line = line.Trim().TrimStart('\uFEFF');
                if (line.Length == 0) continue;
                try { Handle(line); }
                catch (Exception ex) { Log("handle error: " + ex.Message); }
            }
        }

        static Dictionary<string, string> Opts(string[] args)
        {
            Dictionary<string, string> o = new Dictionary<string, string>();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a.Length < 2 || a[0] != '-') continue;
                string key = a.TrimStart('-');
                string val = "";
                if (i + 1 < args.Length && args[i + 1].Length > 0 && args[i + 1][0] != '-') { val = args[i + 1]; i++; }
                o[key.ToLower()] = val;
            }
            return o;
        }

        static string Opt(Dictionary<string, string> o, string k)
        {
            string v;
            return o.TryGetValue(k, out v) ? v : "";
        }

        // 命令行模式：豆包 / WorkBuddy 这类只有 skill、没有 MCP 的客户端用它收发
        static void Cli(string[] args)
        {
            int i = 0;
            while (i < args.Length && args[i] == "--cli") i++;
            string cmd = i < args.Length ? args[i].ToLower() : "help";
            Dictionary<string, string> o = Opts(args);
            string self = Opt(o, "from");
            if (self.Length == 0) self = Opt(o, "agent");
            if (self.Length == 0) self = Environment.GetEnvironmentVariable("AGENTHUB_AGENT");

            if (cmd == "help" || cmd == "?" || cmd == "-h")
            {
                Console.WriteLine(@"AgentHubMcp.exe --cli <命令> [选项]

命令：
  agents                          看总线上的 agent、能力、未读数
  inbox  [--agent X] [--all] [--limit N]
                                  读收件箱；默认只读未读，--all 读全部
  send   --to X --body 正文 [--type task|result|question|note]
         [--subject 主题] [--files A;B] [--from X] [--reply-to ID]
         [--project-id ID]        给某个 agent 发一条消息
  mark   --id ID --state read|working|input_required|done|failed|new [--agent X]
                                  标记任务状态（不改写宿主投递证据）

身份（from / agent）：--from 或环境变量 AGENTHUB_AGENT（doubao / trae / workbuddy）
示例：
  AgentHubMcp.exe --cli agents
  AgentHubMcp.exe --cli inbox --agent doubao --all
  AgentHubMcp.exe --cli send --from doubao --to trae --type task --subject 拆页面 --body 需求在 E:\req.md
  AgentHubMcp.exe --cli mark --agent doubao --id 20261129-000942-0001 --state read");
                return;
            }

            Dictionary<string, object> a = new Dictionary<string, object>();
            if (cmd == "agents")
            {
                Console.WriteLine(DoAgentsList(a));
                return;
            }
            if (cmd == "inbox")
            {
                string ag = Opt(o, "agent");
                if (ag.Length > 0) a["agent"] = ag;
                a["unread_only"] = Opt(o, "all").Length > 0 ? "false" : "true";
                string lim = Opt(o, "limit");
                if (lim.Length > 0) a["limit"] = lim;
                Console.WriteLine(DoInbox(a));
                return;
            }
            if (cmd == "send")
            {
                a["to"] = Opt(o, "to");
                a["body"] = Opt(o, "body");
                string t = Opt(o, "type");
                if (t.Length > 0) a["type"] = t;
                string s = Opt(o, "subject");
                if (s.Length > 0) a["subject"] = s;
                string rt = Opt(o, "reply-to");
                if (rt.Length > 0) a["reply_to"] = rt;
                string pid = Opt(o, "project-id");
                if (pid.Length > 0) a["project_id"] = pid;
                if (self.Length > 0) a["from"] = self;
                string fs = Opt(o, "files");
                if (fs.Length > 0)
                {
                    // 保留空项给 DoSend 校验为非法绝对路径，不能悄悄删掉用户填写的文件
                    a["files"] = new List<object>(fs.Split(';'));
                }
                Console.WriteLine(DoSend(a));
                return;
            }
            if (cmd == "mark")
            {
                a["id"] = Opt(o, "id");
                a["state"] = Opt(o, "state");
                if (self.Length > 0) a["agent"] = self;
                Console.WriteLine(DoMark(a));
                return;
            }
            Console.WriteLine("不认识的命令：" + cmd + "（运行 --cli help 看用法）");
        }

        static string S(Dictionary<string, object> d, string k)
        {
            object v;
            if (d != null && d.TryGetValue(k, out v) && v != null)
            {
                // JavaScriptSerializer 会把 JSON 布尔/整数还原成 bool/int，不能只依赖 as string
                if (v is bool) return (bool)v ? "true" : "false";
                return v as string ?? Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);
            }
            return "";
        }

        static void Write(object payload)
        {
            string s = JS.Serialize(payload);
            Console.Out.WriteLine(s);
            Console.Out.Flush();
        }

        static void Reply(object id, Dictionary<string, object> result)
        {
            Dictionary<string, object> r = new Dictionary<string, object>();
            r["jsonrpc"] = "2.0";
            r["id"] = id;
            r["result"] = result;
            Write(r);
        }

        static void Fail(object id, int code, string message)
        {
            Dictionary<string, object> e = new Dictionary<string, object>();
            e["code"] = code;
            e["message"] = message;
            Dictionary<string, object> r = new Dictionary<string, object>();
            r["jsonrpc"] = "2.0";
            r["id"] = id;
            r["error"] = e;
            Write(r);
        }

        static void Handle(string line)
        {
            Dictionary<string, object> req = null;
            try { req = JS.DeserializeObject(line) as Dictionary<string, object>; }
            catch { return; }
            if (req == null) return;

            object id = req.ContainsKey("id") ? req["id"] : null;
            string method = S(req, "method");
            Dictionary<string, object> p = null;
            if (req.ContainsKey("params") && req["params"] is Dictionary<string, object>)
                p = (Dictionary<string, object>)req["params"];

            if (id == null)
            {
                // 通知类（notifications/initialized 等）：不需要回包
                return;
            }

            if (method == "initialize")
            {
                string pv = p != null ? S(p, "protocolVersion") : "";
                if (pv.Length == 0) pv = "2024-11-05";
                Dictionary<string, object> caps = new Dictionary<string, object>();
                caps["tools"] = new Dictionary<string, object>();
                Dictionary<string, object> info = new Dictionary<string, object>();
                info["name"] = "agenthub-bus";
                info["version"] = "1.0.0";
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["protocolVersion"] = pv;
                res["capabilities"] = caps;
                res["serverInfo"] = info;
                res["instructions"] = "本地消息总线：用 agents_list 看有哪些 agent，msg_send 发任务/结论，msg_inbox 读自己的收件，msg_mark 标记已读/完成。消息只在本机统一数据目录的 bus 中流转（默认 exe 同级；目录不可写时回退到 %LOCALAPPDATA%\\AgentHub\\bus），不联网。";
                Reply(id, res);
                return;
            }

            if (method == "ping") { Reply(id, new Dictionary<string, object>()); return; }

            if (method == "tools/list")
            {
                List<object> tools = new List<object>();
                tools.Add(Tool("agents_list",
                    "列出总线上的 agent、各自能力与未读数。发消息前先看这里确认 to 的 id。",
                    new string[] { }));
                List<string> sendProps = new List<string> { "to", "type", "subject", "body", "reply_to", "files", "from", "project_id" };
                Dictionary<string, object> sendSchema = PropMap(
                    "to", "目标 agent 的 id：doubao | trae | workbuddy",
                    "type", "消息类型：task | result | question | note，默认 task",
                    "subject", "一句话主题，收件人先看这个",
                    "body", "正文，纯文本，可带 markdown",
                    "reply_to", "回复某条消息时填对方消息的 id；自动继承项目和工作流关联",
                    "from", "发送者 id（一般不用填，服务端用 AGENTHUB_AGENT）",
                    "project_id", "目标项目 id；可从 agents_list 的项目列表或原消息获取。不传时尝试 reply_to 继承或当前目录匹配");
                Dictionary<string, object> filesProp = Prop("array", "绝对路径字符串数组（可选）");
                filesProp["items"] = Prop("string", "文件或目录的绝对路径");
                sendSchema["files"] = filesProp;
                tools.Add(Tool("msg_send",
                    "把一条消息写进目标 agent 的收件箱（task=派活，result=交结果，question=要澄清，note=纯通知）。文件只传绝对路径，不放二进制内容。",
                    new string[] { "to", "body" }, sendProps, sendSchema));

                Dictionary<string, object> inboxSchema = PropMap(
                    "agent", "要读谁的收件箱，默认就是本服务端身份（AGENTHUB_AGENT）");
                inboxSchema["unread_only"] = Prop("boolean", "是否只读未读，默认 true");
                inboxSchema["limit"] = Prop("integer", "最多返回几条（默认 10，最多 50）");
                tools.Add(Tool("msg_inbox",
                    "读收件箱（默认只读未读的）。返回每条消息的 id / 发送者 / 类型 / 状态 / 主题 / 正文。本机可信环境允许用 agent 指定邮箱。",
                    new string[] { }, new List<string> { "agent", "unread_only", "limit" }, inboxSchema));
                tools.Add(Tool("msg_mark",
                    "更新任务状态：read（看过）、working（处理中）、input_required（需要补充信息）、done（完成）、failed（失败）或 new（重新待处理）。这不会修改宿主的投递证据；done 不会被普通 read 回退。",
                    new string[] { "id", "state" }, new List<string> { "id", "state", "agent" }, PropMap(
                        "id", "消息 id，例如 20261128-234820-0001",
                        "state", "read / working / input_required / done / failed / new",
                        "agent", "消息在谁的收件箱里，默认本服务端身份")));

                Dictionary<string, object> res = new Dictionary<string, object>();
                res["tools"] = tools;
                Reply(id, res);
                return;
            }

            if (method == "tools/call")
            {
                string name = p != null ? S(p, "name") : "";
                Dictionary<string, object> a = null;
                if (p != null && p.ContainsKey("arguments") && p["arguments"] is Dictionary<string, object>)
                    a = (Dictionary<string, object>)p["arguments"];
                string text = "";
                bool isErr = false;
                try
                {
                    if (name == "agents_list") text = DoAgentsList(a);
                    else if (name == "msg_send") text = DoSend(a);
                    else if (name == "msg_inbox") text = DoInbox(a);
                    else if (name == "msg_mark") text = DoMark(a);
                    else { text = "未知工具：" + name; isErr = true; }
                }
                catch (Exception ex) { text = "执行失败：" + ex.Message; isErr = true; }

                Dictionary<string, object> c = new Dictionary<string, object>();
                c["type"] = "text";
                c["text"] = text;
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["content"] = new object[] { c };
                if (isErr) res["isError"] = true;
                Reply(id, res);
                return;
            }

            if (method == "resources/list")
            {
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["resources"] = new object[0];
                Reply(id, res);
                return;
            }

            Fail(id, -32601, "不支持的方法：" + method);
        }

        static Dictionary<string, object> Tool(string name, string desc, string[] required)
        {
            return Tool(name, desc, required, new List<string>(), null);
        }

        static Dictionary<string, object> Prop(string type, string description)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["type"] = type;
            d["description"] = description;
            return d;
        }

        static Dictionary<string, object> PropMap(params string[] kv)
        {
            Dictionary<string, object> m = new Dictionary<string, object>();
            for (int i = 0; i + 1 < kv.Length; i += 2)
            {
                m[kv[i]] = Prop("string", kv[i + 1]);
            }
            return m;
        }

        static Dictionary<string, object> Tool(string name, string desc, string[] required, List<string> props, Dictionary<string, object> propMap)
        {
            Dictionary<string, object> schema = new Dictionary<string, object>();
            schema["type"] = "object";
            Dictionary<string, object> properties = new Dictionary<string, object>();
            if (propMap != null)
            {
                foreach (KeyValuePair<string, object> e in propMap) properties[e.Key] = e.Value;
            }
            else
            {
                for (int i = 0; i < props.Count; i++)
                {
                    Dictionary<string, object> d = new Dictionary<string, object>();
                    d["type"] = "string";
                    properties[props[i]] = d;
                }
            }
            schema["properties"] = properties;
            schema["required"] = required;
            Dictionary<string, object> t = new Dictionary<string, object>();
            t["name"] = name;
            t["description"] = desc;
            t["inputSchema"] = schema;
            return t;
        }

        static string Who(Dictionary<string, object> a)
        {
            string fromArg = a != null ? S(a, "from") : "";
            if (fromArg.Length > 0) return Bus.IdOf(fromArg);
            return Self;
        }

        static string DoAgentsList(Dictionary<string, object> a)
        {
            List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
            string path = Path.Combine(Bus.Root, "agents.json");
            if (File.Exists(path))
            {
                try
                {
                    Dictionary<string, object> d = JS.DeserializeObject(File.ReadAllText(path, Encoding.UTF8)) as Dictionary<string, object>;
                    object ags;
                    if (d != null && d.TryGetValue("agents", out ags) && ags is object[])
                    {
                        object[] arr = (object[])ags;
                        for (int i = 0; i < arr.Length; i++)
                        {
                            if (arr[i] is Dictionary<string, object>)
                                list.Add((Dictionary<string, object>)arr[i]);
                        }
                    }
                }
                catch { }
            }
            StringBuilder sb = new StringBuilder();
            if (list.Count == 0)
            {
                sb.AppendLine("总线里没有 agents.json，按默认三条处理：doubao / trae / workbuddy");
            }
            string[] def = { "doubao", "trae", "workbuddy" };
            if (list.Count == 0)
            {
                for (int i = 0; i < def.Length; i++)
                {
                    sb.AppendLine("- " + def[i] + " (" + Bus.NameOf(def[i]) + ")  未读=" + Bus.Unread(def[i]));
                }
            }
            else
            {
                for (int i = 0; i < list.Count; i++)
                {
                    Dictionary<string, object> g = list[i];
                    string aid = S(g, "id");
                    sb.AppendLine("- " + aid + " (" + S(g, "name") + ")  未读=" + Bus.Unread(aid) +
                        "  能力=" + DescribeSupports(g));
                }
            }
            List<ProjectCfg> projects = Bus.ReadProjects();
            if (projects.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine();
                sb.AppendLine("已注册项目（跨项目发送时必须带 project_id）：");
                for (int i = 0; i < projects.Count; i++)
                    sb.AppendLine("- " + projects[i].id + " | " + projects[i].name + " | " + projects[i].rootPath);
            }
            sb.AppendLine();
            sb.Append("（你自己是 " + (Self.Length > 0 ? Self : "未设置 AGENTHUB_AGENT") + "；发消息时 to 必须用上面这些 id）");
            return sb.ToString();
        }

        static string DescribeSupports(Dictionary<string, object> g)
        {
            object s;
            if (!g.TryGetValue("supports", out s) || s == null) return "";
            if (s is object[])
            {
                object[] arr = (object[])s;
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < arr.Length; i++)
                {
                    if (i > 0) sb.Append(",");
                    sb.Append(arr[i] == null ? "" : arr[i].ToString());
                }
                return sb.ToString();
            }
            return s.ToString();
        }

        static string DoSend(Dictionary<string, object> a)
        {
            if (a == null) return "缺少参数";
            string from = Who(a);
            string to = Bus.IdOf(S(a, "to"));
            string type = S(a, "type");
            string subject = S(a, "subject");
            string body = S(a, "body");
            string replyTo = S(a, "reply_to");
            string projectId = S(a, "project_id");
            List<string> files = new List<string>();
            object fv;
            if (a.TryGetValue("files", out fv) && fv != null)
            {
                // 标准 MCP 传数组；部分客户端/旧 CLI 传单个或分号分隔字符串，也不能静默忽略
                IEnumerable<object> values = fv as IEnumerable<object>;
                if (fv is string)
                {
                    string text = (string)fv;
                    values = text.Split(';');
                }
                else if (values == null)
                {
                    System.Collections.IEnumerable raw = fv as System.Collections.IEnumerable;
                    if (raw != null)
                    {
                        List<object> normalized = new List<object>();
                        foreach (object item in raw) normalized.Add(item);
                        values = normalized;
                    }
                    else values = new object[] { fv };
                }
                foreach (object item in values)
                    if (item != null) files.Add(item.ToString());
            }
            for (int i = 0; i < files.Count; i++)
            {
                if (!Path.IsPathRooted(files[i]))
                    return "files 里必须是绝对路径：" + files[i];
            }
            if (body == null || body.Trim().Length == 0)
                return "body 不能为空";

            string err;
            MessageContext context = new MessageContext();
            context.projectId = projectId;
            BusMsg m = Bus.Send(from, to, type, subject, body, files, replyTo, context, false, out err);
            if (m == null) return "发送失败：" + err;
            return "已发送\nid: " + m.id + "\nfrom: " + m.from + " → to: " + m.to +
                "\ntype: " + m.type + "\nproject_id: " + (m.project_id.Length > 0 ? m.project_id : "(未分配，自动投递将等待确认)") +
                "\nworkflow: " + (m.workflow_id.Length > 0 ? m.workflow_id + " / " + m.run_id + " / " + m.step_id : "(无)") +
                "\nsubject: " + (m.subject.Length > 0 ? m.subject : "(无)") +
                "\n文件: " + (files.Count > 0 ? string.Join("; ", files.ToArray()) : "(无)") +
                "\n落在: " + m.FilePath;
        }

        static string DoInbox(Dictionary<string, object> a)
        {
            string who = a != null ? S(a, "agent") : "";
            who = who.Length > 0 ? Bus.IdOf(who) : Self;
            if (who.Length == 0) return "不知道读谁：请设置 AGENTHUB_AGENT 或传 agent 参数";
            bool unreadOnly = true;
            if (a != null && a.ContainsKey("unread_only"))
            {
                string uv = S(a, "unread_only").ToLower();
                unreadOnly = !(uv == "false" || uv == "0" || uv == "no");
            }
            int limit = 10;
            if (a != null && a.ContainsKey("limit"))
            {
                try { limit = int.Parse(S(a, "limit")); } catch { limit = 10; }
            }
            if (limit <= 0) limit = 10;
            if (limit > 50) limit = 50;

            List<BusMsg> all = Bus.Read(who, unreadOnly);
            if (all.Count == 0)
                return "收件箱（" + who + "）没有" + (unreadOnly ? "未读" : "") + "消息。";

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("收件箱 " + who + "：" + all.Count + " 条" + (unreadOnly ? "未读" : "") +
                "，下面显示最近 " + Math.Min(limit, all.Count) + " 条（新的在前）");
            int start = all.Count - 1;
            int shown = 0;
            for (int i = start; i >= 0 && shown < limit; i--, shown++)
            {
                BusMsg m = all[i];
                sb.AppendLine();
                sb.AppendLine("--- " + m.id + " | from " + m.from + " | " + m.type + " | state " + m.state);
                if (m.subject != null && m.subject.Length > 0) sb.AppendLine("主题: " + m.subject);
                if (m.reply_to != null && m.reply_to.Length > 0) sb.AppendLine("回复: " + m.reply_to);
                if (m.project_id.Length > 0) sb.AppendLine("项目: " + m.project_id + " | 目录: " + m.workspace);
                else sb.AppendLine("项目: 未分配（不要猜测目录；请让用户在 AgentHub 中确认）");
                if (m.workflow_id.Length > 0)
                    sb.AppendLine("工作流: " + m.workflow_id + " | run " + m.run_id + " | step " + m.step_id);
                sb.AppendLine("投递: " + (m.delivery_state.Length > 0 ? m.delivery_state : "unknown") +
                    (m.delivery_error.Length > 0 ? " | " + m.delivery_error : ""));
                if (m.files.Count > 0) sb.AppendLine("文件: " + string.Join("; ", m.files.ToArray()));
                sb.AppendLine("正文:");
                sb.AppendLine(m.body);
            }
            sb.AppendLine();
            sb.Append("开始处理时标 working；需要补充信息标 input_required；完成标 done；无法完成标 failed。");
            return sb.ToString();
        }

        static string DoMark(Dictionary<string, object> a)
        {
            if (a == null) return "缺少参数";
            string id = S(a, "id");
            string state = S(a, "state").ToLower();
            if (id.Length == 0) return "缺少 id";
            if (!Bus.ValidTaskState(state)) return "state 只能是 read / working / input_required / done / failed / new";
            string who = S(a, "agent");
            who = who.Length > 0 ? Bus.IdOf(who) : Self;
            if (who.Length == 0) return "不知道消息在谁的收件箱里：请设置 AGENTHUB_AGENT 或传 agent";

            List<BusMsg> all = Bus.Read(who, false);
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i].id != id) continue;
                if (all[i].state == "done" && state == "read") return "这条已经是 done 了，不回退。";
                if (!Bus.Mark(all[i], state)) return "改状态失败（文件可能被占用）：" + all[i].FilePath;
                return "已标记 " + id + " → " + state + "（" + who + "）";
            }
            return "在 " + who + " 的收件箱里没找到 " + id;
        }
    }
}
