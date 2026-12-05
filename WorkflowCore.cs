// AgentHub 确定性流程核心：YAML 仅用于本机可信流程定义，不执行动态表达式。
// 该文件不依赖 WinForms，可由宿主和隔离验证程序共同编译。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;
using Cronos;
using AgentHub.Core;

namespace AgentHub.Workflow
{
    public class TriggerDefinition
    {
        public string type { get; set; }
        public string cron { get; set; }
        public bool enabled { get; set; }
        public TriggerDefinition() { type = "manual"; cron = ""; enabled = true; }
    }

    // 结构化条件，不使用 NCalc、Roslyn 或任意 JavaScript。
    public class ConditionDefinition
    {
        public string left { get; set; }
        public string op { get; set; }
        public string right { get; set; }
        public ConditionDefinition() { left = ""; op = "equals"; right = ""; }
    }

    public class AiCallDefinition
    {
        public string client { get; set; }
        public string prompt { get; set; }
        public string wait { get; set; }
        public string resultFile { get; set; }
        public AiCallDefinition() { client = ""; prompt = ""; wait = "completion"; resultFile = ""; }
    }

    public class CommandDefinition
    {
        public string executable { get; set; }
        public string arguments { get; set; }
        public string workingDirectory { get; set; }
        public bool useShellExecute { get; set; }
        public CommandDefinition() { executable = ""; arguments = ""; workingDirectory = ""; useShellExecute = false; }
    }

    public class WorkflowStep
    {
        public string id { get; set; }
        public string type { get; set; }
        public string name { get; set; }
        public List<string> depends_on { get; set; }
        public string when { get; set; }
        public int timeoutSeconds { get; set; }
        public string onFail { get; set; }
        public int retry { get; set; }
        public string projectId { get; set; }
        public AiCallDefinition ai { get; set; }
        public CommandDefinition command { get; set; }
        public ConditionDefinition condition { get; set; }
        public string sourceFile { get; set; }

        public WorkflowStep()
        {
            id = ""; type = ""; name = ""; depends_on = new List<string>(); when = "";
            timeoutSeconds = 600; onFail = "stop"; retry = 0; projectId = ""; sourceFile = "";
        }
    }

    public class WorkflowDefinition
    {
        public string id { get; set; }
        public string name { get; set; }
        public bool enabled { get; set; }
        public string project_id { get; set; }
        public TriggerDefinition trigger { get; set; }
        public List<WorkflowStep> steps { get; set; }
        public string sourceFile { get; set; }
        public string loadError { get; set; }
        public List<string> topologicalOrder { get; set; }

        public WorkflowDefinition()
        {
            id = ""; name = ""; enabled = true; project_id = "";
            trigger = new TriggerDefinition(); steps = new List<WorkflowStep>();
            sourceFile = ""; loadError = ""; topologicalOrder = new List<string>();
        }
    }

    public class WorkflowLoadIssue
    {
        public string File = "";
        public string WorkflowId = "";
        public string StepId = "";
        public string Message = "";
        public override string ToString()
        {
            string where = File;
            if (WorkflowId.Length > 0) where += " / " + WorkflowId;
            if (StepId.Length > 0) where += " / " + StepId;
            return where + "：" + Message;
        }
    }

    public class WorkflowLoadResult
    {
        public List<WorkflowDefinition> Workflows = new List<WorkflowDefinition>();
        public List<WorkflowLoadIssue> Errors = new List<WorkflowLoadIssue>();
    }

    public class WorkflowRunEvent
    {
        public string at { get; set; }
        public string stepId { get; set; }
        public string type { get; set; }
        public string message { get; set; }
    }

    public class StepRunState
    {
        public string id { get; set; }
        public string type { get; set; }
        public string state { get; set; }
        public int attempts { get; set; }
        public string startedAt { get; set; }
        public string finishedAt { get; set; }
        public int? exitCode { get; set; }
        public string outputSummary { get; set; }
        public string outputJson { get; set; }
        public string error { get; set; }
        public string messageId { get; set; }
        public string resultMessageId { get; set; }
        public string targetHwnd { get; set; }
        public string projectId { get; set; }
        public string deliveredAt { get; set; }
        public string lastResumedAt { get; set; }
        public string completionMode { get; set; }
        public bool cancelRequested { get; set; }
        public List<string> previousMessageIds { get; set; }

        public StepRunState()
        {
            id = ""; type = ""; state = "pending"; startedAt = ""; finishedAt = "";
            outputSummary = ""; outputJson = ""; error = ""; messageId = ""; resultMessageId = "";
            targetHwnd = ""; projectId = ""; deliveredAt = ""; lastResumedAt = "";
            completionMode = ""; cancelRequested = false; previousMessageIds = new List<string>();
        }
    }

    public class WorkflowRun
    {
        public string id { get; set; }
        public string workflowId { get; set; }
        public string workflowName { get; set; }
        public string projectId { get; set; }
        public string trigger { get; set; }
        public string scheduledAt { get; set; }
        public string state { get; set; }
        public string startedAt { get; set; }
        public string finishedAt { get; set; }
        public string error { get; set; }
        public bool cancelRequested { get; set; }
        public List<WorkflowRunEvent> events { get; set; }
        public List<StepRunState> steps { get; set; }

        public WorkflowRun()
        {
            id = ""; workflowId = ""; workflowName = ""; projectId = ""; trigger = "manual"; scheduledAt = "";
            state = "queued"; startedAt = ""; finishedAt = ""; error = ""; cancelRequested = false;
            events = new List<WorkflowRunEvent>();
            steps = new List<StepRunState>();
        }

        public StepRunState Step(string id)
        {
            for (int i = 0; i < steps.Count; i++) if (steps[i].id == id) return steps[i];
            return null;
        }
    }

    public static class WorkflowLoader
    {
        // YamlDotNet 8 的 UnderscoredNamingConvention 会把 on_fail 映射到 onFail。
        public static WorkflowLoadResult LoadDirectory(IList<ProjectCfg> projects, string directory)
        {
            WorkflowLoadResult result = new WorkflowLoadResult();
            if (!Directory.Exists(directory)) return result;
            string[] files;
            try { files = Directory.GetFiles(directory, "*.yaml", SearchOption.TopDirectoryOnly); }
            catch (Exception ex)
            {
                result.Errors.Add(new WorkflowLoadIssue { File = directory, Message = ex.Message });
                return result;
            }
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (string file in files)
            {
                try
                {
                    string yaml = File.ReadAllText(file, Encoding.UTF8);
                    IDeserializer deserializer = new DeserializerBuilder()
                        .WithNamingConvention(UnderscoredNamingConvention.Instance)
                        .Build();
                    WorkflowDefinition wf = deserializer.Deserialize<WorkflowDefinition>(yaml);
                    if (wf == null) throw new Exception("流程内容为空");
                    wf.sourceFile = file;
                    Normalize(wf);
                    List<WorkflowLoadIssue> errors = Validate(wf, projects);
                    if (errors.Count > 0) result.Errors.AddRange(errors);
                    else result.Workflows.Add(wf);
                }
                catch (Exception ex)
                {
                    result.Errors.Add(new WorkflowLoadIssue { File = Path.GetFileName(file), Message = ex.Message });
                }
            }
            return result;
        }

        static void Normalize(WorkflowDefinition wf)
        {
            if (wf.id == null) wf.id = "";
            if (wf.name == null) wf.name = "";
            if (wf.project_id == null) wf.project_id = "";
            if (wf.trigger == null) wf.trigger = new TriggerDefinition();
            if (wf.trigger.type == null) wf.trigger.type = "manual";
            if (wf.trigger.cron == null) wf.trigger.cron = "";
            if (wf.steps == null) wf.steps = new List<WorkflowStep>();
            for (int i = 0; i < wf.steps.Count; i++)
            {
                WorkflowStep s = wf.steps[i];
                if (s == null) continue;
                if (s.id == null) s.id = "";
                if (s.type == null) s.type = "";
                if (s.name == null) s.name = "";
                if (s.when == null) s.when = "";
                if (s.onFail == null) s.onFail = "stop";
                if (s.projectId == null) s.projectId = "";
                if (s.depends_on == null) s.depends_on = new List<string>();
                if (s.timeoutSeconds <= 0) s.timeoutSeconds = 600;
                if (s.retry < 0) s.retry = 0;
            }
        }

        public static List<WorkflowLoadIssue> Validate(WorkflowDefinition wf, IList<ProjectCfg> projects)
        {
            List<WorkflowLoadIssue> errors = new List<WorkflowLoadIssue>();
            string file = Path.GetFileName(wf.sourceFile);
            if (wf.id.Trim().Length == 0)
                errors.Add(Issue(file, wf.id, "", "缺少 id"));
            if (wf.name.Trim().Length == 0)
                errors.Add(Issue(file, wf.id, "", "缺少 name"));
            if (wf.trigger.type != "manual" && wf.trigger.type != "cron")
                errors.Add(Issue(file, wf.id, "", "trigger.type 只能是 manual 或 cron"));
            if (wf.trigger.type == "cron")
            {
                try
                {
                    if (string.IsNullOrEmpty(wf.trigger.cron)) throw new Exception("cron 不能为空");
                    CronExpression.Parse(wf.trigger.cron);
                }
                catch (Exception ex) { errors.Add(Issue(file, wf.id, "", "非法 Cron：" + ex.Message)); }
            }
            ProjectCfg defaultProject = null;
            if (wf.project_id.Length > 0)
            {
                defaultProject = ProjectManager.FindProject(projects, wf.project_id);
                if (defaultProject == null) errors.Add(Issue(file, wf.id, "", "默认 project_id 不在项目注册表：" + wf.project_id));
            }
            if (wf.steps.Count == 0) errors.Add(Issue(file, wf.id, "", "至少需要一个步骤"));

            Dictionary<string, WorkflowStep> byId = new Dictionary<string, WorkflowStep>(StringComparer.Ordinal);
            for (int i = 0; i < wf.steps.Count; i++)
            {
                WorkflowStep s = wf.steps[i];
                if (s == null) { errors.Add(Issue(file, wf.id, "#" + (i + 1), "步骤不能为 null")); continue; }
                if (s.id.Trim().Length == 0) { errors.Add(Issue(file, wf.id, "#" + (i + 1), "步骤缺少 id")); continue; }
                if (byId.ContainsKey(s.id)) { errors.Add(Issue(file, wf.id, s.id, "步骤 id 重复")); continue; }
                byId[s.id] = s;
                if (s.type != "ai_call" && s.type != "command" && s.type != "condition")
                    errors.Add(Issue(file, wf.id, s.id, "type 只能是 ai_call / command / condition"));
                if (s.retry > 3) errors.Add(Issue(file, wf.id, s.id, "retry 最大为 3；AI 步骤成功回车后不会自动重投"));
                if (s.onFail != "stop" && s.onFail != "continue" && s.onFail != "skip_branch")
                    errors.Add(Issue(file, wf.id, s.id, "on_fail 只能是 stop / continue / skip_branch"));
                string projectId = s.projectId.Length > 0 ? s.projectId : wf.project_id;
                if (s.type == "command" && projectId.Length == 0)
                    errors.Add(Issue(file, wf.id, s.id, "command 步骤必须显式或通过流程默认值指定 project_id"));
                if (s.projectId.Length > 0 && ProjectManager.FindProject(projects, s.projectId) == null)
                    errors.Add(Issue(file, wf.id, s.id, "project_id 不在项目注册表：" + s.projectId));

                if (s.type == "ai_call")
                {
                    if (s.ai == null) errors.Add(Issue(file, wf.id, s.id, "缺少 ai 配置"));
                    else
                    {
                        string client = ProjectManager.NormalizeClient(s.ai.client);
                        if (client != "trae" && client != "doubao" && client != "workbuddy")
                            errors.Add(Issue(file, wf.id, s.id, "ai.client 只能是 trae / doubao / workbuddy"));
                        if (s.ai.prompt == null || s.ai.prompt.Trim().Length == 0)
                            errors.Add(Issue(file, wf.id, s.id, "ai.prompt 不能为空"));
                        if (s.ai.wait != "completion" && s.ai.wait != "result" && s.ai.wait != "result_file" && s.ai.wait != "none")
                            errors.Add(Issue(file, wf.id, s.id, "ai.wait 只能是 completion / result / result_file / none"));
                        if (s.ai.wait == "result_file" && (s.ai.resultFile == null || s.ai.resultFile.Trim().Length == 0))
                            errors.Add(Issue(file, wf.id, s.id, "wait=result_file 时必须配置 ai.result_file"));
                    }
                }
                else if (s.type == "command")
                {
                    if (s.command == null || s.command.executable == null || s.command.executable.Trim().Length == 0)
                        errors.Add(Issue(file, wf.id, s.id, "command.executable 不能为空"));
                }
                else if (s.type == "condition")
                {
                    if (s.condition == null) errors.Add(Issue(file, wf.id, s.id, "缺少 condition 配置"));
                    else
                    {
                        string[] allowed = { "equals", "not_equals", "exists", "gt", "gte", "lt", "lte", "contains" };
                        if (Array.IndexOf(allowed, s.condition.op) < 0)
                            errors.Add(Issue(file, wf.id, s.id, "不支持的 condition.op：" + s.condition.op));
                        if (s.condition.left == null || s.condition.left.Length == 0)
                            errors.Add(Issue(file, wf.id, s.id, "condition.left 不能为空"));
                    }
                }
            }

            // 依赖校验放在全部 ID 收集之后，允许依赖后面的步骤，但不允许自依赖和环。
            foreach (KeyValuePair<string, WorkflowStep> pair in byId)
            {
                WorkflowStep s = pair.Value;
                for (int i = 0; i < s.depends_on.Count; i++)
                {
                    string dep = s.depends_on[i];
                    if (dep == s.id) errors.Add(Issue(file, wf.id, s.id, "步骤不能依赖自身"));
                    else if (!byId.ContainsKey(dep)) errors.Add(Issue(file, wf.id, s.id, "依赖的步骤不存在：" + dep));
                }
            }
            if (errors.Count == 0)
            {
                List<string> order;
                string cycleError;
                if (!TryTopologicalOrder(wf.steps, out order, out cycleError))
                    errors.Add(Issue(file, wf.id, "", cycleError));
                else wf.topologicalOrder = order;
            }
            return errors;
        }

        static WorkflowLoadIssue Issue(string file, string wf, string step, string message)
        {
            return new WorkflowLoadIssue { File = file, WorkflowId = wf, StepId = step, Message = message };
        }

        // Kahn 拓扑排序；每轮按 YAML 原顺序选择就绪节点，保证稳定可重复。
        public static bool TryTopologicalOrder(IList<WorkflowStep> steps, out List<string> order, out string error)
        {
            order = new List<string>();
            error = "";
            Dictionary<string, WorkflowStep> byId = new Dictionary<string, WorkflowStep>();
            Dictionary<string, int> indegree = new Dictionary<string, int>();
            Dictionary<string, List<string>> children = new Dictionary<string, List<string>>();
            for (int i = 0; i < steps.Count; i++)
            {
                WorkflowStep s = steps[i];
                byId[s.id] = s;
                indegree[s.id] = 0;
                children[s.id] = new List<string>();
            }
            for (int i = 0; i < steps.Count; i++)
            {
                WorkflowStep s = steps[i];
                for (int k = 0; k < s.depends_on.Count; k++)
                {
                    string dep = s.depends_on[k];
                    if (!byId.ContainsKey(dep)) { error = "缺失依赖：" + dep; return false; }
                    indegree[s.id]++;
                    children[dep].Add(s.id);
                }
            }
            while (order.Count < steps.Count)
            {
                string ready = null;
                for (int i = 0; i < steps.Count; i++)
                {
                    string id = steps[i].id;
                    if (indegree[id] == 0 && !order.Contains(id)) { ready = id; break; }
                }
                if (ready == null) { error = "依赖图存在循环"; return false; }
                order.Add(ready);
                List<string> next = children[ready];
                for (int i = 0; i < next.Count; i++) indegree[next[i]]--;
            }
            return true;
        }

        public static DateTime? NextOccurrence(string cron, DateTime fromLocal)
        {
            CronExpression expr = CronExpression.Parse(cron);
            DateTimeOffset? next = expr.GetNextOccurrence(new DateTimeOffset(fromLocal), TimeZoneInfo.Local);
            return next.HasValue ? next.Value.LocalDateTime : (DateTime?)null;
        }
    }

    public static class WorkflowValues
    {
        // 支持 {{ steps.fetch.exit_code }}、{{ steps.fetch.output.count }} 和 {{ run.project_id }}。
        // 缺失变量抛异常，避免把“没取到结果”误当成空参数执行命令。
        public static string Expand(string template, WorkflowRun run)
        {
            if (template == null) return "";
            StringBuilder sb = new StringBuilder();
            int cursor = 0;
            while (cursor < template.Length)
            {
                int start = template.IndexOf("{{", cursor, StringComparison.Ordinal);
                if (start < 0) { sb.Append(template.Substring(cursor)); break; }
                sb.Append(template.Substring(cursor, start - cursor));
                int end = template.IndexOf("}}", start + 2, StringComparison.Ordinal);
                if (end < 0) throw new Exception("模板缺少结束符 }}：" + template);
                string key = template.Substring(start + 2, end - start - 2).Trim();
                sb.Append(Resolve(key, run));
                cursor = end + 2;
            }
            return sb.ToString();
        }

        static string ResolveValue(string expression, WorkflowRun run)
        {
            if (expression.StartsWith("{{", StringComparison.Ordinal)) return Expand(expression, run);
            if (expression.Length >= 2 &&
                (expression[0] == '\'' && expression[expression.Length - 1] == '\'' ||
                 expression[0] == '"' && expression[expression.Length - 1] == '"'))
                return expression.Substring(1, expression.Length - 2);
            // YAML 中纯数字、true/false 是字面量；只有 steps.* / run.* 才作为变量路径解析。
            double number;
            if (double.TryParse(expression, NumberStyles.Any, CultureInfo.InvariantCulture, out number)) return expression;
            if (expression == "true" || expression == "false" || expression == "null") return expression;
            if (expression.StartsWith("steps.", StringComparison.Ordinal) || expression.StartsWith("run.", StringComparison.Ordinal))
                return Resolve(expression, run);
            // 兼容旧流程：非变量字符串按字面量比较，避免把 "succeeded" 等常量误当路径。
            return expression;
        }

        public static string Resolve(string key, WorkflowRun run)
        {
            if (key == "run.project_id") return run.projectId;
            if (key == "run.id") return run.id;
            string[] parts = key.Split('.');
            if (parts.Length < 3 || parts[0] != "steps") throw new Exception("不支持的模板变量：" + key);
            StepRunState step = run.Step(parts[1]);
            if (step == null) throw new Exception("模板引用了不存在的步骤：" + parts[1]);
            if (parts[2] == "exit_code")
            {
                if (!step.exitCode.HasValue) throw new Exception("步骤尚无退出码：" + parts[1]);
                return step.exitCode.Value.ToString(CultureInfo.InvariantCulture);
            }
            if (parts[2] == "state") return step.state;
            if (parts[2] == "output")
            {
                if (string.IsNullOrEmpty(step.outputJson)) throw new Exception("步骤没有 JSON 输出：" + parts[1]);
                object root = new JavaScriptSerializer().DeserializeObject(step.outputJson);
                object current = root;
                for (int i = 3; i < parts.Length; i++)
                {
                    Dictionary<string, object> map = current as Dictionary<string, object>;
                    if (map == null || !map.ContainsKey(parts[i]))
                        throw new Exception("JSON 输出路径不存在：" + key);
                    current = map[parts[i]];
                }
                if (current == null) return "";
                return Convert.ToString(current, CultureInfo.InvariantCulture);
            }
            throw new Exception("不支持的步骤变量：" + key);
        }

        public static bool Evaluate(ConditionDefinition condition, WorkflowRun run)
        {
            string op = condition.op;
            string left;
            string leftExpression = (condition.left ?? "").Trim();
            if (op == "exists")
            {
                try
                {
                    left = leftExpression.StartsWith("{{", StringComparison.Ordinal)
                        ? Expand(leftExpression, run) : Resolve(leftExpression, run);
                    return true;
                }
                catch { return false; }
            }
            left = ResolveValue(leftExpression, run);
            string right = ResolveValue((condition.right ?? "").Trim(), run);
            if (op == "equals") return string.Equals(left, right, StringComparison.Ordinal);
            if (op == "not_equals") return !string.Equals(left, right, StringComparison.Ordinal);
            if (op == "contains") return left.IndexOf(right, StringComparison.OrdinalIgnoreCase) >= 0;
            double a, b;
            if (!double.TryParse(left, NumberStyles.Any, CultureInfo.InvariantCulture, out a) ||
                !double.TryParse(right, NumberStyles.Any, CultureInfo.InvariantCulture, out b))
                throw new Exception("数值条件无法解析：" + left + " / " + right);
            if (op == "gt") return a > b;
            if (op == "gte") return a >= b;
            if (op == "lt") return a < b;
            if (op == "lte") return a <= b;
            throw new Exception("不支持的条件操作符：" + op);
        }
    }

    public class CommandResult
    {
        public int ExitCode;
        public string Summary = "";
        public string OutputJson = "";
        public bool TimedOut;
        // 只有进程尚未启动的异常才允许按 retry 自动重试；非零退出/超时可能已有副作用。
        public bool ProcessStarted;
    }

    public static class CommandStepRunner
    {
        static readonly object processGate = new object();
        static readonly HashSet<int> OwnedProcessIds = new HashSet<int>();
        static readonly Dictionary<string, int> OwnedProcessByKey = new Dictionary<string, int>();

        public static void KillOwned(string ownershipKey)
        {
            int pid;
            lock (processGate)
            {
                if (string.IsNullOrEmpty(ownershipKey) || !OwnedProcessByKey.TryGetValue(ownershipKey, out pid)) return;
                OwnedProcessByKey.Remove(ownershipKey);
            }
            KillProcessTree(pid);
        }

        public static void KillAllOwnProcesses()
        {
            int[] pids;
            lock (processGate) { pids = new List<int>(OwnedProcessIds).ToArray(); }
            for (int i = 0; i < pids.Length; i++) KillProcessTree(pids[i]);
        }

        // 真实启动进程。stdout/stderr 直接写文件，避免大量输出占满内存。
        public static CommandResult Run(CommandDefinition def, string workingDirectory,
            string logPath, int timeoutSeconds, Action<string> log, string ownershipKey,
            out bool processStarted)
        {
            processStarted = false;
            if (!Directory.Exists(workingDirectory)) throw new DirectoryNotFoundException("命令工作目录不存在：" + workingDirectory);
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = def.executable;
            psi.Arguments = def.arguments ?? "";
            psi.WorkingDirectory = workingDirectory;
            psi.UseShellExecute = def.useShellExecute;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = !def.useShellExecute;
            psi.RedirectStandardError = !def.useShellExecute;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;

            using (FileStream logStream = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
            using (StreamWriter writer = new StreamWriter(logStream, new UTF8Encoding(false)))
            {
                writer.AutoFlush = true;
                writer.WriteLine("[{0}] $ {1} {2}", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), psi.FileName, psi.Arguments);
                StringBuilder lastStdout = new StringBuilder();
                using (Process process = new Process())
                {
                    bool started = false;
                    process.StartInfo = psi;
                    try
                    {
                    if (!process.Start()) throw new Exception("命令进程未能启动");
                    started = true;
                    processStarted = true;
                    lock (processGate)
                    {
                        OwnedProcessIds.Add(process.Id);
                        if (!string.IsNullOrEmpty(ownershipKey)) OwnedProcessByKey[ownershipKey] = process.Id;
                    }
                    if (!def.useShellExecute)
                    {
                        process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e)
                        {
                            if (e.Data != null)
                            {
                                lock (writer) { writer.WriteLine(e.Data); }
                                lock (lastStdout) { lastStdout.Length = 0; lastStdout.Append(e.Data); }
                            }
                        };
                        process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                        {
                            if (e.Data != null) lock (writer) { writer.WriteLine("[stderr] " + e.Data); }
                        };
                        process.BeginOutputReadLine();
                        process.BeginErrorReadLine();
                    }
                    int timeoutMs = Math.Max(1, timeoutSeconds) * 1000;
                    if (!process.WaitForExit(timeoutMs))
                    {
                        KillProcessTree(process.Id);
                        try { process.WaitForExit(5000); } catch { }
                        if (log != null) log("命令超时，已终止进程树 PID=" + process.Id);
                        return new CommandResult { ExitCode = -1, TimedOut = true, ProcessStarted = true, Summary = "命令超时，已终止进程树" };
                    }
                    if (!def.useShellExecute)
                    {
                        // 无参 WaitForExit 会等待异步输出事件处理完毕，避免退出后漏掉最后一行 JSON。
                        process.WaitForExit();
                        System.Threading.Thread.Sleep(50);
                    }
                    CommandResult result = new CommandResult();
                    result.ProcessStarted = true;
                    result.ExitCode = process.ExitCode;
                    result.Summary = "退出码 " + result.ExitCode;
                    string candidate;
                    lock (lastStdout) { candidate = lastStdout.ToString().Trim(); }
                    result.OutputJson = ParseJsonLine(candidate);
                    if (result.OutputJson.Length == 0) result.OutputJson = TryReadJsonSummary(logPath);
                    return result;
                    }
                    finally
                    {
                        if (started)
                        {
                            try { if (process.HasExited) UnregisterProcess(process.Id, ownershipKey); }
                            catch { }
                        }
                    }
                }
            }
        }

        static void UnregisterProcess(int pid, string ownershipKey = null)
        {
            lock (processGate)
            {
                OwnedProcessIds.Remove(pid);
                if (!string.IsNullOrEmpty(ownershipKey)) OwnedProcessByKey.Remove(ownershipKey);
            }
        }

        static string ParseJsonLine(string line)
        {
            try
            {
                line = (line ?? "").Trim();
                if (!line.StartsWith("{", StringComparison.Ordinal) || !line.EndsWith("}", StringComparison.Ordinal)) return "";
                JavaScriptSerializer js = new JavaScriptSerializer();
                object obj = js.DeserializeObject(line);
                if (obj is Dictionary<string, object>) return line;
            }
            catch { }
            return "";
        }

        static string TryReadJsonSummary(string logPath)
        {
            try
            {
                // 兼容 useShellExecute 或旧日志：从末尾寻找最后一个完整 JSON 对象。
                string[] lines = File.ReadAllLines(logPath, Encoding.UTF8);
                for (int i = lines.Length - 1; i >= 0; i--)
                {
                    string json = ParseJsonLine(lines[i]);
                    if (json.Length > 0) return json;
                }
            }
            catch { }
            return "";
        }

        // taskkill /T /F 会终止指定进程及其子进程；只用于宿主自己启动的命令进程树。
        public static void KillProcessTree(int pid)
        {
            try
            {
                ProcessStartInfo ki = new ProcessStartInfo("taskkill.exe", "/PID " + pid + " /T /F");
                ki.CreateNoWindow = true;
                ki.UseShellExecute = false;
                ki.RedirectStandardOutput = true;
                ki.RedirectStandardError = true;
                using (Process killer = Process.Start(ki))
                {
                    if (killer != null) killer.WaitForExit(8000);
                }
            }
            catch { }
        }
    }

    // Run JSON 的原子持久化。状态写入失败必须向上报告，不能让内存状态与磁盘长期不一致。
    public static class RunStore
    {
        static long runSequence;
        static readonly JavaScriptSerializer JS = new JavaScriptSerializer();

        public static string RunsRoot(string dataDirectory)
        {
            return Path.Combine(dataDirectory, "runs");
        }

        public static WorkflowRun Create(string dataDirectory, WorkflowDefinition wf, string trigger)
        {
            WorkflowRun run = new WorkflowRun();
            // 时间戳后附加进程内递增序号，避免手动/Cron 同毫秒创建 Run 时互相覆盖。
            long sequence = System.Threading.Interlocked.Increment(ref runSequence);
            run.id = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + sequence.ToString("0000");
            run.workflowId = wf.id;
            run.workflowName = wf.name;
            run.projectId = wf.project_id;
            run.trigger = trigger ?? "manual";
            run.startedAt = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:sszzz");
            for (int i = 0; i < wf.steps.Count; i++)
            {
                StepRunState s = new StepRunState();
                s.id = wf.steps[i].id;
                s.type = wf.steps[i].type;
                s.projectId = wf.steps[i].projectId.Length > 0 ? wf.steps[i].projectId : wf.project_id;
                run.steps.Add(s);
            }
            Save(dataDirectory, run);
            return run;
        }

        public static string RunDirectory(string dataDirectory, string runId)
        {
            return Path.Combine(RunsRoot(dataDirectory), runId);
        }

        public static void AddEvent(WorkflowRun run, string stepId, string type, string message)
        {
            if (run.events == null) run.events = new List<WorkflowRunEvent>();
            run.events.Add(new WorkflowRunEvent
            {
                at = NowText(), stepId = stepId ?? "", type = type ?? "state", message = message ?? ""
            });
            // 只保留最近 300 条关键事件，避免长流程的 run.json 无限膨胀。
            if (run.events.Count > 300) run.events.RemoveRange(0, run.events.Count - 300);
        }

        public static void Save(string dataDirectory, WorkflowRun run)
        {
            Save(dataDirectory, run, null, "");
        }

        public static void Save(string dataDirectory, WorkflowRun run, string eventType, string eventMessage)
        {
            if (!string.IsNullOrEmpty(eventType)) AddEvent(run, "", eventType, eventMessage);
            string dir = RunDirectory(dataDirectory, run.id);
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "run.json");
            // 与磁盘上一次快照比较，只在状态变化时追加事件；轮询本身不制造重复日志。
            try
            {
                if (File.Exists(path))
                {
                    WorkflowRun previous = Load(dir);
                    if (previous != null)
                    {
                        if (previous.state != run.state)
                        {
                            string message = string.IsNullOrEmpty(run.error) ? previous.state + " → " + run.state : run.error;
                            AddEvent(run, "", "run_" + run.state, message);
                            AppendRunLog(dir, NowText(), "run", run.state, message);
                        }
                        for (int i = 0; i < run.steps.Count; i++)
                        {
                            StepRunState now = run.steps[i];
                            StepRunState old = previous.Step(now.id);
                            if (old == null || old.state == now.state) continue;
                            string detail = now.error;
                            if (string.IsNullOrEmpty(detail) && now.exitCode.HasValue) detail = "退出码 " + now.exitCode.Value;
                            if (string.IsNullOrEmpty(detail)) detail = now.outputSummary;
                            string message = (old == null ? "" : old.state + " → ") + now.state + (string.IsNullOrEmpty(detail) ? "" : "：" + detail);
                            AddEvent(run, now.id, "step_" + now.state, message);
                            AppendRunLog(dir, NowText(), now.id, now.state, message);
                        }
                    }
                }
            }
            catch { /* 快照比较失败不应阻塞状态保存 */ }
            string temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp, JS.Serialize(run), new UTF8Encoding(false));
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        if (File.Exists(path)) File.Replace(temp, path, null);
                        else File.Move(temp, path);
                        break;
                    }
                    catch (IOException)
                    {
                        if (attempt >= 8) throw;
                        System.Threading.Thread.Sleep(40 * (attempt + 1));
                    }
                }
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }

        // 返回需要重新纳入调度的 Run。命令一律中断且不自动重跑；AI 步骤按原消息 ID 恢复，
        // 已 submitted 的消息只恢复监听，未提交的消息仍可由严格路由继续投递。
        public static List<WorkflowRun> RecoverOnStartup(string dataDirectory)
        {
            List<WorkflowRun> recovered = new List<WorkflowRun>();
            List<WorkflowRun> runs = LoadRecent(dataDirectory, 500);
            for (int i = 0; i < runs.Count; i++)
            {
                WorkflowRun run = runs[i];
                bool wasActive = run.state == "running" || run.state == "queued" || run.state == "waiting_input";
                bool changed = false;
                bool hasInterruptedCommand = false;
                DateTime now = DateTime.Now;
                for (int k = 0; k < run.steps.Count; k++)
                {
                    StepRunState s = run.steps[k];
                    if (s.state != "running" && s.state != "queued") continue;
                    bool isAi = s.type == "ai_call" && !string.IsNullOrEmpty(s.messageId);
                    if (isAi)
                    {
                        // 保留 queued/running，引擎随后通过 FindMessage 读取真实投递和任务状态。
                        s.error = "宿主重启后已按原消息恢复跟踪，不会重新创建消息";
                        changed = true;
                        continue;
                    }
                    s.state = "interrupted";
                    s.finishedAt = NowText();
                    s.error = "宿主退出导致命令/调度中断；不会自动重跑，需人工确认后重试";
                    changed = true;
                    hasInterruptedCommand = true;
                }
                if (hasInterruptedCommand)
                {
                    run.state = "interrupted";
                    run.finishedAt = NowText();
                    run.error = "包含中断的命令步骤；请人工确认现场后重试或继续后续步骤";
                    changed = true;
                }
                else if (wasActive)
                {
                    run.state = "running";
                    run.error = "宿主重启后恢复 AI 消息跟踪";
                    changed = true;
                    recovered.Add(run);
                }
                if (changed)
                {
                    try { Save(dataDirectory, run); } catch { }
                }
            }
            return recovered;
        }

        static void AppendRunLog(string dir, string at, string stepId, string state, string message)
        {
            try
            {
                string line = at + " [" + (string.IsNullOrEmpty(stepId) ? "run" : stepId) + "] " + state + " " + (message ?? "").Replace("\r", " ").Replace("\n", " ") + "\r\n";
                File.AppendAllText(Path.Combine(dir, "run.log"), line, new UTF8Encoding(false));
            }
            catch { /* 日志追加失败不能阻断状态保存 */ }
        }

        static string NowText() { return DateTime.Now.ToString("yyyy-MM-ddTHH:mm:sszzz"); }

        public static WorkflowRun Load(string runDirectory)
        {
            string path = Path.Combine(runDirectory, "run.json");
            IOException lastIo = null;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                try
                {
                    using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                        return JS.Deserialize<WorkflowRun>(reader.ReadToEnd());
                }
                catch (IOException ex)
                {
                    lastIo = ex;
                    System.Threading.Thread.Sleep(40 * (attempt + 1));
                }
            }
            if (lastIo != null) throw lastIo;
            return null;
        }

        public static List<WorkflowRun> LoadRecent(string dataDirectory, int limit)
        {
            List<WorkflowRun> runs = new List<WorkflowRun>();
            string root = RunsRoot(dataDirectory);
            if (!Directory.Exists(root)) return runs;
            string[] dirs = Directory.GetDirectories(root);
            Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
            Array.Reverse(dirs);
            for (int i = 0; i < dirs.Length && runs.Count < limit; i++)
            {
                try
                {
                    WorkflowRun run = Load(dirs[i]);
                    if (run != null) runs.Add(run);
                }
                catch (IOException)
                {
                    // 活动 Run 可能正在原子替换；不能把暂时占用当成 JSON 损坏移走。
                }
                catch (UnauthorizedAccessException)
                {
                    // 同上：权限/占用不确定时保留原目录，等待下次读取。
                }
                catch (Exception ex)
                {
                    QuarantineCorruptRun(dataDirectory, dirs[i], ex);
                }
            }
            return runs;
        }

        static void QuarantineCorruptRun(string dataDirectory, string runDirectory, Exception error)
        {
            try
            {
                string quarantineRoot = Path.Combine(dataDirectory, "runs-corrupt");
                Directory.CreateDirectory(quarantineRoot);
                string target = Path.Combine(quarantineRoot, Path.GetFileName(runDirectory.TrimEnd('\\')));
                if (Directory.Exists(target)) target += "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                Directory.Move(runDirectory, target);
                File.WriteAllText(Path.Combine(target, "load-error.txt"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\r\n" + error, Encoding.UTF8);
            }
            catch
            {
                // 文件被占用时保留原目录，下一次扫描再尝试；不能删除或覆盖损坏证据。
            }
        }
    }
}
