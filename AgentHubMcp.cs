// AgentHubMcp — AgentHub 消息总线的 MCP 服务端（stdio JSON-RPC 2.0）
// 让 agent 自己收发总线消息：agents_list / msg_send / msg_inbox / msg_mark
// 编译：csc /target:exe /out:AgentHubMcp.exe /r:System.dll /r:System.Core.dll /r:System.Web.Extensions.dll /resource:skills\agenthub-bus\SKILL.md,AgentHubMcp.SKILL.md AgentHubMcp.cs
// 约定：stdout 只输出 JSON-RPC 报文，日志一律走 stderr，绝不污染协议流
// SKILL.md 编进 exe：发布包即使漏带 skills 目录，install.ps1 也能用 --skill 取出来安装
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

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
        public string FilePath;
    }

    static class Bus
    {
        public static string Root = "";
        public static JavaScriptSerializer JS = new JavaScriptSerializer();

        public static void Init(string hubDir)
        {
            Root = Path.Combine(hubDir, "bus");
            Directory.CreateDirectory(Root);
            Directory.CreateDirectory(Path.Combine(Root, "inbox"));
            Directory.CreateDirectory(Path.Combine(Root, "archive"));
            string[] ids = { "doubao", "trae", "workbuddy" };
            for (int i = 0; i < ids.Length; i++) Directory.CreateDirectory(Inbox(ids[i]));
        }

        public static string Inbox(string agent)
        {
            return Path.Combine(Path.Combine(Root, "inbox"), agent);
        }

        // id 在任一收件箱或归档里出现过就算用过（id 跨目录全局唯一）
        public static bool IdUsedAnywhere(string id)
        {
            try
            {
                string f = id + ".json";
                string inbox = Path.Combine(Root, "inbox");
                if (Directory.Exists(inbox))
                    foreach (string d in Directory.GetDirectories(inbox))
                        if (File.Exists(Path.Combine(d, f))) return true;
                string arch = Path.Combine(Root, "archive");
                if (Directory.Exists(arch) && File.Exists(Path.Combine(arch, f))) return true;
            }
            catch { }
            return false;
        }

        public static string IdOf(string name)
        {
            if (name == null || name.Length == 0) return "";
            string n = name.ToLower();
            if (n.IndexOf("doubao") >= 0 || n.IndexOf("豆包") >= 0) return "doubao";
            if (n.IndexOf("trae") >= 0) return "trae";
            if (n.IndexOf("workbuddy") >= 0) return "workbuddy";
            string s = Regex.Replace(name, "[^0-9A-Za-z]+", "").ToLower();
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
            sb.Append("  \"state\": ").Append(J(m.state)).Append("\n");
            sb.Append("}\n");
            return sb.ToString();
        }

        static string G(Dictionary<string, object> d, string k)
        {
            object v;
            if (d != null && d.TryGetValue(k, out v) && v != null) return v as string ?? v.ToString();
            return "";
        }

        public static BusMsg Load(string path)
        {
            try
            {
                string txt = File.ReadAllText(path, Encoding.UTF8);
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
            err = "";
            if (from == null || from.Length == 0) { err = "缺少 from：请在这个 MCP 的配置里设置环境变量 AGENTHUB_AGENT（doubao|trae|workbuddy）"; return null; }
            if (to == null || to.Length == 0) { err = "缺少 to"; return null; }
            if (from == to) { err = "不能发给自己（from=" + from + "）"; return null; }
            try
            {
                BusMsg m = new BusMsg();
                m.from = from;
                m.to = to;
                m.type = type != null && type.Length > 0 ? type : "task";
                m.subject = subject != null ? subject : "";
                m.body = body != null ? body : "";
                m.reply_to = replyTo != null ? replyTo : "";
                m.created = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:sszzz");
                m.state = "new";
                if (files != null) m.files.AddRange(files);

                Directory.CreateDirectory(Inbox(to));
                // 带毫秒：同一秒给不同 agent 发消息也不会撞 id（id 跨目录当成全局唯一）
                string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmssfff");
                string id = stamp + "-0001";
                int k = 1;
                while (IdUsedAnywhere(id) && k < 200)
                {
                    k++;
                    id = stamp + "-" + k.ToString("0000");
                }
                m.id = id;
                string path = Path.Combine(Inbox(to), id + ".json");
                File.WriteAllText(path, Render(m), new UTF8Encoding(false));
                m.FilePath = path;
                return m;
            }
            catch (Exception ex) { err = ex.Message; return null; }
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
            try
            {
                m.state = state;
                File.WriteAllText(m.FilePath, Render(m), new UTF8Encoding(false));
                return true;
            }
            catch { return false; }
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

            string busDir = Environment.GetEnvironmentVariable("AGENTHUB_BUS");
            string root = (busDir != null && busDir.Length > 0) ? busDir : Path.GetDirectoryName(Path.GetFullPath(Environment.GetCommandLineArgs()[0]));
            Bus.Init(root);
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
                                  给某个 agent 发一条消息
  mark   --id ID --state read|done [--agent X]
                                  标记消息状态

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
                if (self.Length > 0) a["from"] = self;
                string fs = Opt(o, "files");
                if (fs.Length > 0) a["files"] = fs.Split(new char[] { ';' });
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
            if (d != null && d.TryGetValue(k, out v) && v != null) return v as string ?? v.ToString();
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
                res["instructions"] = "本地消息总线：用 agents_list 看有哪些 agent，msg_send 发任务/结论，msg_inbox 读自己的收件，msg_mark 标记已读/完成。消息只在本机 AgentHubMcp.exe 同级的 bus 目录里流转，不联网。";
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
                List<string> sendProps = new List<string> { "to", "type", "subject", "body", "reply_to", "files", "from" };
                tools.Add(Tool("msg_send",
                    "把一条消息写进目标 agent 的收件箱（task=派活，result=交结果，question=要澄清，note=纯通知）。文件只传绝对路径，不放二进制内容。",
                    new string[] { "to", "body" }, sendProps, PropMap(
                        "to", "目标 agent 的 id：doubao | trae | workbuddy",
                        "type", "消息类型：task | result | question | note，默认 task",
                        "subject", "一句话主题，收件人先看这个",
                        "body", "正文，纯文本，可带 markdown",
                        "reply_to", "回复某条消息时填对方消息的 id",
                        "files", "绝对路径数组（可选）",
                        "from", "发送者 id（一般不用填，服务端用 AGENTHUB_AGENT）")));
                tools.Add(Tool("msg_inbox",
                    "读自己的收件箱（默认只读未读的）。返回每条消息的 id / 发送者 / 类型 / 状态 / 主题 / 正文。",
                    new string[] { }, new List<string> { "agent", "unread_only", "limit" }, PropMap(
                        "agent", "要读谁的收件箱，默认就是本服务端身份（AGENTHUB_AGENT）",
                        "unread_only", "true/false，默认 true",
                        "limit", "最多返回几条（默认 10，最多 50）")));
                tools.Add(Tool("msg_mark",
                    "把一条消息标记成 read（看过）或 done（处理完）。只能在读完之后改自己收到的消息。",
                    new string[] { "id", "state" }, new List<string> { "id", "state", "agent" }, PropMap(
                        "id", "消息 id，例如 20261128-234820-0001",
                        "state", "read 或 done",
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

        static Dictionary<string, object> PropMap(params string[] kv)
        {
            Dictionary<string, object> m = new Dictionary<string, object>();
            for (int i = 0; i + 1 < kv.Length; i += 2)
            {
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["type"] = "string";
                d["description"] = kv[i + 1];
                m[kv[i]] = d;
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
            List<string> files = new List<string>();
            object fv;
            if (a.TryGetValue("files", out fv) && fv is object[])
            {
                object[] arr = (object[])fv;
                for (int i = 0; i < arr.Length; i++) if (arr[i] != null) files.Add(arr[i].ToString());
            }
            for (int i = 0; i < files.Count; i++)
            {
                if (!Path.IsPathRooted(files[i]))
                    return "files 里必须是绝对路径：" + files[i];
            }
            if (body == null || body.Trim().Length == 0)
                return "body 不能为空";

            string err;
            BusMsg m = Bus.Send(from, to, type, subject, body, files, replyTo, out err);
            if (m == null) return "发送失败：" + err;
            return "已发送\nid: " + m.id + "\nfrom: " + m.from + " → to: " + m.to +
                "\ntype: " + m.type + "\nsubject: " + (m.subject.Length > 0 ? m.subject : "(无)") +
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
                if (m.files.Count > 0) sb.AppendLine("文件: " + string.Join("; ", m.files.ToArray()));
                sb.AppendLine("正文:");
                sb.AppendLine(m.body);
            }
            sb.AppendLine();
            sb.Append("处理完记得用 msg_mark 把消息标成 read（看过）或 done（做完）。");
            return sb.ToString();
        }

        static string DoMark(Dictionary<string, object> a)
        {
            if (a == null) return "缺少参数";
            string id = S(a, "id");
            string state = S(a, "state").ToLower();
            if (id.Length == 0) return "缺少 id";
            if (state != "read" && state != "done" && state != "new") return "state 只能是 read / done / new";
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
