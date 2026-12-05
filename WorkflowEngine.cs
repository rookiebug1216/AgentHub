// 工作流调度器：确定性状态推进，不依赖 AI 自觉报告。
// 命令在后台线程执行；AI 投递通过宿主委托回到 UI 线程。
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using AgentHub.Core;

namespace AgentHub.Workflow
{
    public class WorkflowEngineHost
    {
        public IList<ProjectCfg> Projects;
        public string DataDirectory = "";
        public Func<WorkflowStep, WorkflowRun, string, string> SendAiStep;
        public Func<string, string, BusMessageSnapshot> FindMessage;
        public Func<string, string, string, BusMessageSnapshot> FindResult;
        public Func<string, string, bool> SetMessageState;
        public Func<string, string> CancelMessage;
        public Func<string, bool> RequeueMessage;
        public Action<string> Log;
    }

    // 宿主侧消息快照，避免流程核心直接依赖 WinForms 版本的 BusMsg。
    public class BusMessageSnapshot
    {
        public string Id = "";
        public string State = "new";
        public string DeliveryState = "";
        public string DeliveryError = "";
        public string ProjectId = "";
        public string RunId = "";
        public string StepId = "";
        public string ResultBody = "";
        public string DeliveredAt = "";
        public string TaskUpdatedAt = "";
    }

    public class WorkflowEngine
    {
        readonly WorkflowEngineHost host;
        readonly object gate = new object();
        readonly Dictionary<string, WorkflowDefinition> definitions = new Dictionary<string, WorkflowDefinition>();
        readonly Dictionary<string, WorkflowRun> active = new Dictionary<string, WorkflowRun>();
        readonly Dictionary<string, DateTime> nextCron = new Dictionary<string, DateTime>();
        string runningCommandKey = "";
        string runningCommandRunId = "";
        readonly System.Threading.Timer timer;
        int ticking;

        public WorkflowEngine(WorkflowEngineHost host)
        {
            this.host = host;
            timer = new System.Threading.Timer(delegate { TickSafe(); }, null, Timeout.Infinite, Timeout.Infinite);
        }

        public void Start()
        {
            List<WorkflowRun> recovered = RunStore.RecoverOnStartup(host.DataDirectory);
            Reload();
            lock (gate)
            {
                for (int i = 0; i < recovered.Count; i++)
                {
                    WorkflowRun run = recovered[i];
                    if (IsActive(run.state)) active[run.id] = run;
                }
            }
            timer.Change(3000, 3000);
        }

        public void Stop()
        {
            timer.Change(Timeout.Infinite, Timeout.Infinite);
        }

        public List<WorkflowLoadIssue> Reload()
        {
            WorkflowLoadResult loaded = WorkflowLoader.LoadDirectory(host.Projects,
                Path.Combine(host.DataDirectory, "workflows"));
            lock (gate)
            {
                Dictionary<string, DateTime> recalculated = new Dictionary<string, DateTime>();
                for (int i = 0; i < loaded.Workflows.Count; i++)
                {
                    WorkflowDefinition wf = loaded.Workflows[i];
                    WorkflowDefinition old;
                    DateTime existingNext;
                    bool sameSchedule = definitions.TryGetValue(wf.id, out old) && old != null &&
                        old.enabled == wf.enabled && old.trigger.type == wf.trigger.type &&
                        old.trigger.cron == wf.trigger.cron;
                    if (wf.enabled && wf.trigger.type == "cron")
                    {
                        if (sameSchedule && nextCron.TryGetValue(wf.id, out existingNext))
                            recalculated[wf.id] = existingNext;
                        else
                        {
                            try
                            {
                                DateTime? next = WorkflowLoader.NextOccurrence(wf.trigger.cron, DateTime.Now);
                                if (next.HasValue) recalculated[wf.id] = next.Value;
                            }
                            catch { /* 加载阶段已报告非法 Cron */ }
                        }
                    }
                }
                definitions.Clear();
                for (int i = 0; i < loaded.Workflows.Count; i++) definitions[loaded.Workflows[i].id] = loaded.Workflows[i];
                nextCron.Clear();
                foreach (KeyValuePair<string, DateTime> pair in recalculated) nextCron[pair.Key] = pair.Value;
            }
            return loaded.Errors;
        }

        public List<WorkflowDefinition> Definitions()
        {
            lock (gate) { return new List<WorkflowDefinition>(definitions.Values); }
        }

        public WorkflowRun StartRun(string workflowId, string trigger)
        {
            WorkflowRun run;
            lock (gate)
            {
                WorkflowDefinition wf;
                if (!definitions.TryGetValue(workflowId, out wf)) throw new Exception("流程不存在或未通过校验：" + workflowId);
                foreach (WorkflowRun existing in active.Values)
                    if (existing.workflowId == workflowId && IsActive(existing.state))
                        throw new Exception("该流程已有运行实例，默认禁止重叠执行");
                // 检查、创建和登记必须在同一临界区，避免 Cron 与手动点击同时绕过重叠限制。
                run = RunStore.Create(host.DataDirectory, wf, trigger);
                run.state = "running";
                run.scheduledAt = Now();
                RunStore.Save(host.DataDirectory, run);
                active[run.id] = run;
            }
            TickSafe();
            return run;
        }

        static bool IsActive(string state)
        {
            // blocked/timed_out/interrupted 必须等待人工处置，不能由定时器自动推进或重发。
            return state == "running" || state == "queued" || state == "waiting_input" || state == "cancelling";
        }

        public void TickSafe()
        {
            // Timer 线程、命令回调和 UI 可能同时请求调度；原子占位防止同一步骤被推进两次。
            if (Interlocked.CompareExchange(ref ticking, 1, 0) != 0) return;
            try
            {
                // CheckCron 内部会调用 StartRun；可重入锁允许同线程进入，但 TickSafe 不再递归。
                CheckCron();
                List<WorkflowRun> runs;
                lock (gate)
                {
                    runs = new List<WorkflowRun>(active.Values);
                    // 整个状态推进持锁；内部 Save 的 lock(gate) 对同一线程可重入。
                    for (int i = 0; i < runs.Count; i++) Advance(runs[i]);
                }
            }
            catch (Exception ex)
            {
                if (host.Log != null) host.Log("workflow tick error: " + ex.Message);
            }
            finally { Interlocked.Exchange(ref ticking, 0); }
        }

        void CheckCron()
        {
            DateTime now = DateTime.Now;
            List<WorkflowDefinition> due = new List<WorkflowDefinition>();
            lock (gate)
            {
                foreach (WorkflowDefinition wf in definitions.Values)
                {
                    if (!wf.enabled || wf.trigger.type != "cron") continue;
                    DateTime next;
                    if (!nextCron.TryGetValue(wf.id, out next)) continue;
                    if (next <= now)
                    {
                        due.Add(wf);
                        try
                        {
                            DateTime? following = WorkflowLoader.NextOccurrence(wf.trigger.cron, now);
                            nextCron[wf.id] = following.HasValue ? following.Value : now.AddYears(100);
                        }
                        catch { nextCron[wf.id] = now.AddYears(100); }
                    }
                }
            }
            for (int i = 0; i < due.Count; i++)
            {
                try { StartRun(due[i].id, "cron"); }
                catch (Exception ex)
                {
                    // 重叠触发也要有可见记录；不能只写日志后永远丢失这次计划时间。
                    try
                    {
                        WorkflowRun skipped = RunStore.Create(host.DataDirectory, due[i], "cron");
                        skipped.state = "skipped";
                        skipped.scheduledAt = Now();
                        skipped.finishedAt = Now();
                        skipped.error = ex.Message;
                        RunStore.Save(host.DataDirectory, skipped);
                    }
                    catch { }
                    if (host.Log != null) host.Log("cron skipped " + due[i].id + ": " + ex.Message);
                }
            }
        }

        void Advance(WorkflowRun run)
        {
            if (!IsActive(run.state)) return;
            WorkflowDefinition wf;
            lock (gate)
            {
                if (!definitions.TryGetValue(run.workflowId, out wf))
                {
                    FailRun(run, "流程定义已被删除或变为无效");
                    return;
                }
            }

            if (run.cancelRequested || run.state == "cancelling")
            {
                ApplyCancellation(run);
                return;
            }

            // 先回收正在等待的 AI 消息，再选择下一个就绪步骤。
            for (int i = 0; i < run.steps.Count; i++)
            {
                StepRunState s = run.steps[i];
                if (s.type == "ai_call" && (s.state == "running" || s.state == "queued" || s.state == "waiting_input"))
                    PollAiStep(run, s, wf);
            }

            for (int i = 0; i < wf.steps.Count; i++)
            {
                WorkflowStep step = wf.steps[i];
                StepRunState state = run.Step(step.id);
                if (state == null) continue;
                if (state.state == "queued" && state.type == "command")
                {
                    // 已进入全局命令队列，下一轮在命令槽空闲时启动。
                }
                else if (state.state != "pending") continue;
                if (!DependenciesSatisfied(step, run)) continue;

                bool whenMatched = true;
                if (!string.IsNullOrEmpty(step.when))
                {
                    try
                    {
                        ConditionDefinition cond = ParseConditionExpression(step.when);
                        whenMatched = WorkflowValues.Evaluate(cond, run);
                    }
                    catch (Exception ex)
                    {
                        state.state = "failed";
                        state.finishedAt = Now();
                        state.error = "when 条件无效或变量缺失：" + ex.Message;
                        Save(run);
                        continue;
                    }
                    if (!whenMatched)
                    {
                        state.state = "skipped";
                        state.finishedAt = Now();
                        state.outputSummary = "when 条件不成立";
                        Save(run);
                        continue;
                    }
                }

                if (step.type == "condition")
                {
                    bool result = WorkflowValues.Evaluate(step.condition, run);
                    // condition 本身已完成求值；0/1 供后续 when 选择分支。
                    // 没有显式 when 的后继步骤会因 1 被视为“未走该分支”而跳过。
                    state.state = "succeeded";
                    state.exitCode = result ? 0 : 1;
                    state.outputSummary = result ? "条件成立" : "条件不成立";
                    state.finishedAt = Now();
                    Save(run);
                    continue;
                }

                if (step.type == "command")
                {
                    string key = run.id + ":" + step.id;
                    if (!string.IsNullOrEmpty(runningCommandKey)) continue;
                    if (!DependenciesSucceeded(wf, step, run, whenMatched))
                    {
                        SkipBranch(step, run, "依赖未成功完成，且未允许失败后继续");
                        continue;
                    }
                    StartCommand(run, step, state, key);
                    return;
                }

                if (step.type == "ai_call")
                {
                    if (!DependenciesSucceeded(wf, step, run, whenMatched))
                    {
                        SkipBranch(step, run, "依赖未成功完成，且未允许失败后继续");
                        continue;
                    }
                    StartAi(run, step, state);
                    return;
                }
            }

            bool allDone = true;
            bool anyFailed = false;
            for (int i = 0; i < run.steps.Count; i++)
            {
                string st = run.steps[i].state;
                if (st == "pending" || st == "ready" || st == "queued" || st == "running" || st == "waiting_input" || st == "blocked") allDone = false;
                StepRunState finished = run.steps[i];
                bool falseCondition = finished.type == "condition" && finished.exitCode == 1;
                if ((st == "failed" || st == "timed_out" || st == "interrupted") && !falseCondition) anyFailed = true;
            }
            if (allDone)
            {
                run.state = anyFailed ? "failed" : "succeeded";
                run.finishedAt = Now();
                Save(run);
                lock (gate) { active.Remove(run.id); }
            }
        }

        bool DependenciesSatisfied(WorkflowStep step, WorkflowRun run)
        {
            for (int i = 0; i < step.depends_on.Count; i++)
            {
                StepRunState dep = run.Step(step.depends_on[i]);
                if (dep == null || dep.state == "pending" || dep.state == "running" || dep.state == "queued" || dep.state == "waiting_input")
                    return false;
            }
            return true;
        }

        bool DependenciesSucceeded(WorkflowDefinition wf, WorkflowStep step, WorkflowRun run, bool whenMatched)
        {
            for (int i = 0; i < step.depends_on.Count; i++)
            {
                string depId = step.depends_on[i];
                StepRunState dep = run.Step(depId);
                if (dep == null) return false;
                if (dep.state == "succeeded")
                {
                    WorkflowStep depDefinition = FindStep(wf, depId);
                    // 条件结果 1 表示该分支未命中；显式 when 已成立时可作为 else 分支继续。
                    bool falseCondition = depDefinition != null && depDefinition.type == "condition" && dep.exitCode == 1;
                    if (falseCondition && string.IsNullOrEmpty(step.when)) return false;
                    continue;
                }
                bool failed = dep.state == "failed" || dep.state == "timed_out" || dep.state == "interrupted";
                WorkflowStep failedDefinition = FindStep(wf, depId);
                // 只有失败步骤显式配置 on_fail=continue 才允许后续依赖继续；
                // skipped 会沿依赖传播，避免条件分支被跳过后又在下游“复活”。
                if (!failed || failedDefinition == null || failedDefinition.onFail != "continue") return false;
            }
            return true;
        }

        void SkipBranch(WorkflowStep step, WorkflowRun run, string reason)
        {
            StepRunState s = run.Step(step.id);
            s.state = "skipped";
            s.finishedAt = Now();
            s.error = reason;
            Save(run);
        }

        void StartCommand(WorkflowRun run, WorkflowStep step, StepRunState state, string key)
        {
            ProjectCfg project = ProjectManager.FindProject(host.Projects, state.projectId);
            if (project == null) { FailStep(run, state, "blocked", "项目不存在：" + state.projectId); return; }
            string workDir = project.rootPath;
            if (!string.IsNullOrEmpty(step.command.workingDirectory))
            {
                string relative = WorkflowValues.Expand(step.command.workingDirectory, run);
                workDir = Path.IsPathRooted(relative) ? Path.GetFullPath(relative) : Path.GetFullPath(Path.Combine(project.rootPath, relative));
                if (!ProjectManager.IsPathInside(workDir, project.rootPath))
                {
                    FailStep(run, state, "failed", "命令工作目录超出项目根目录：" + workDir);
                    return;
                }
            }
            string args;
            string executable;
            try
            {
                args = WorkflowValues.Expand(step.command.arguments, run);
                executable = WorkflowValues.Expand(step.command.executable, run);
            }
            catch (Exception ex) { FailStep(run, state, "failed", ex.Message); return; }

            state.state = "running";
            state.startedAt = Now();
            state.attempts++;
            state.error = "";
            run.state = "running";
            Save(run);
            runningCommandKey = key;
            runningCommandRunId = run.id;
            string runDir = RunStore.RunDirectory(host.DataDirectory, run.id);
            string logPath = Path.Combine(runDir, step.id + ".log");
            Thread worker = new Thread(delegate()
            {
                bool processStarted = false;
                try
                {
                    CommandResult result = CommandStepRunner.Run(new CommandDefinition
                    {
                        executable = executable,
                        arguments = args,
                        workingDirectory = step.command.workingDirectory,
                        useShellExecute = step.command.useShellExecute
                    }, workDir, logPath, step.timeoutSeconds, host.Log, key, out processStarted);
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        lock (gate)
                        {
                            if (run.cancelRequested || state.cancelRequested)
                            {
                                state.state = "cancelled";
                                state.finishedAt = Now();
                                state.error = "用户取消，命令进程树已终止；结果不会被记为成功";
                                state.cancelRequested = false;
                                Save(run);
                                ReleaseCommandSlot(key);
                                if (run.state == "cancelling") FinishCancelledRunIfIdle(run);
                                return;
                            }
                            if (!result.ProcessStarted && step.retry > 0 && state.attempts <= step.retry)
                            {
                                state.state = "pending";
                                state.error = "进程未启动，按配置进行第 " + (state.attempts + 1) + " 次尝试";
                                state.finishedAt = "";
                                Save(run);
                                ReleaseCommandSlot(key);
                                TickSafe();
                                return;
                            }
                            state.exitCode = result.ExitCode;
                            state.outputJson = result.OutputJson;
                            state.outputSummary = result.Summary;
                            state.finishedAt = Now();
                            if (result.TimedOut) state.state = "timed_out";
                            else state.state = result.ExitCode == 0 ? "succeeded" : "failed";
                            if (result.ExitCode != 0 && !result.TimedOut) state.error = "命令退出码非零：" + result.ExitCode;
                            Save(run);
                            ReleaseCommandSlot(key);
                        }
                        TickSafe();
                    });
                }
                catch (Exception ex)
                {
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        lock (gate)
                        {
                            if (run.cancelRequested || state.cancelRequested)
                            {
                                state.state = "cancelled";
                                state.error = "用户取消命令：" + ex.Message;
                            }
                            else if (!processStarted && step.retry > 0 && state.attempts <= step.retry)
                            {
                                state.state = "pending";
                                state.error = "命令进程未启动，将按 retry 配置重试：" + ex.Message;
                                state.finishedAt = "";
                                Save(run);
                                ReleaseCommandSlot(key);
                                TickSafe();
                                return;
                            }
                            else
                            {
                                state.state = "failed";
                                state.error = ex.Message;
                            }
                            state.finishedAt = Now();
                            state.cancelRequested = false;
                            Save(run);
                            ReleaseCommandSlot(key);
                            if (run.state == "cancelling") FinishCancelledRunIfIdle(run);
                        }
                        TickSafe();
                    });
                }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        void ApplyCancellation(WorkflowRun run)
        {
            for (int i = 0; i < run.steps.Count; i++)
            {
                StepRunState s = run.steps[i];
                if (s.type == "command" && s.state == "running" && runningCommandRunId == run.id)
                {
                    CommandStepRunner.KillOwned(run.id + ":" + s.id);
                    s.cancelRequested = true;
                    continue;
                }
                if (s.state == "pending" || s.state == "ready" || s.state == "queued" ||
                    s.state == "running" || s.state == "waiting_input" || s.state == "blocked")
                {
                    s.state = "cancelled";
                    s.finishedAt = Now();
                    s.error = "用户取消 Run；未完成的等待已停止，已回车的外部任务需人工确认";
                }
            }
            Save(run);
            if (runningCommandRunId != run.id) FinishCancelledRunIfIdle(run);
        }

        void ReleaseCommandSlot(string key)
        {
            if (runningCommandKey == key)
            {
                runningCommandKey = "";
                runningCommandRunId = "";
            }
        }

        void StartAi(WorkflowRun run, WorkflowStep step, StepRunState state)
        {
            try
            {
                // 用户重试一条尚未回车的消息时复用原 ID，避免产生两个同内容任务。
                if (!string.IsNullOrEmpty(state.messageId))
                {
                    if (host.RequeueMessage != null) host.RequeueMessage(state.messageId);
                    state.state = "queued";
                    state.startedAt = Now();
                    state.error = "继续跟踪原消息，未创建新任务";
                    Save(run);
                    return;
                }
                string prompt = WorkflowValues.Expand(step.ai.prompt, run);
                string messageId = host.SendAiStep(step, run, prompt);
                state.messageId = messageId;
                state.state = "queued";
                state.startedAt = Now();
                state.attempts++;
                state.error = "";
                Save(run);
            }
            catch (Exception ex)
            {
                // 发送异常是否发生在回车之后不可知，因此不自动重试。
                state.state = "blocked";
                state.error = "AI 投递结果未知：" + ex.Message + "；请人工确认后继续，不会自动重发";
                state.finishedAt = Now();
                Save(run);
            }
        }

        void PollAiStep(WorkflowRun run, StepRunState state, WorkflowDefinition wf)
        {
            if (host.FindMessage == null || string.IsNullOrEmpty(state.messageId)) return;
            WorkflowStep step = FindStep(wf, state.id);
            if (step == null) return;
            string client = ProjectManager.NormalizeClient(step.ai.client);
            BusMessageSnapshot msg = host.FindMessage(state.messageId, client);
            if (msg == null) return;
            if (msg.RunId != run.id || msg.StepId != state.id || msg.ProjectId != state.projectId)
            {
                state.state = "blocked";
                state.error = "原消息的 Run/Step/Project 关联不一致，已停止自动跟踪，请人工核查";
                Save(run);
                return;
            }
            if (msg.DeliveryState == "blocked")
            {
                string code = msg.DeliveryError ?? "";
                // 前序任务未完成或普通冷却属于排队，不应把步骤标记为失败。
                if (code.StartsWith("waiting_previous_task", StringComparison.Ordinal) ||
                    code.StartsWith("cooldown", StringComparison.Ordinal))
                {
                    state.state = "queued";
                    state.error = "等待同项目前序任务完成或投递窗口空闲";
                    return;
                }
                state.state = "blocked";
                state.error = msg.DeliveryError;
                state.finishedAt = Now();
                Save(run);
                return;
            }

            if (msg.DeliveryState == "submitted")
            {
                bool becameRunning = state.state == "queued";
                if (string.IsNullOrEmpty(state.deliveredAt)) state.deliveredAt = msg.DeliveredAt;
                if (becameRunning)
                {
                    state.state = "running";
                    state.error = "";
                    // 回车证据必须立即落盘，确保 UI 和重启恢复看到真实阶段。
                    Save(run);
                }
            }
            if (msg.State == "input_required")
            {
                // 用户点击继续等待后，旧的 input_required 不应立刻再次阻断；
                // 只有 Agent 在本次确认之后再次更新状态，才视为新的待回答问题。
                bool oldQuestionAcknowledged = false;
                if (!string.IsNullOrEmpty(state.lastResumedAt) && !string.IsNullOrEmpty(msg.TaskUpdatedAt))
                {
                    DateTime questionAt, resumedAt;
                    oldQuestionAcknowledged = DateTime.TryParse(msg.TaskUpdatedAt, out questionAt) &&
                        DateTime.TryParse(state.lastResumedAt, out resumedAt) && questionAt <= resumedAt;
                }
                if (!oldQuestionAcknowledged)
                {
                    state.state = "waiting_input";
                    state.error = "Agent 需要补充信息：" + Short(msg.ResultBody, 500);
                    run.state = "waiting_input";
                    Save(run);
                    return;
                }
            }

            if (step.ai.wait == "result")
            {
                BusMessageSnapshot reply = host.FindResult != null
                    ? host.FindResult(run.id, state.id, state.messageId) : null;
                if (reply != null)
                {
                    state.resultMessageId = reply.Id;
                    state.outputSummary = Short(reply.ResultBody, 2000);
                    state.outputJson = TryJsonObject(reply.ResultBody);
                    CompleteAi(run, state, "succeeded", "收到匹配的 result 回复");
                    return;
                }
                // result 模式下，原任务 done 只代表处理结束；没有 result 仍需人工确认，不能猜成功。
                if (msg.State == "failed")
                {
                    CompleteAi(run, state, "failed", "Agent 标记 failed，未收到 result：" + Short(msg.ResultBody, 500));
                    return;
                }
            }
            else if (step.ai.wait == "result_file")
            {
                string file;
                if (TryResolveResultFile(run, state, step, out file))
                {
                    try
                    {
                        if (File.Exists(file))
                        {
                            string text = File.ReadAllText(file);
                            state.outputSummary = file;
                            state.outputJson = TryJsonObject(text);
                            CompleteAi(run, state, "succeeded", "结果文件已生成：" + file);
                            return;
                        }
                    }
                    catch (Exception ex) { state.error = "读取结果文件失败：" + ex.Message; }
                }
                else
                {
                    state.state = "blocked";
                    state.error = "结果文件路径超出项目目录或无法展开：" + file;
                    Save(run);
                    return;
                }
                if (msg.State == "failed")
                {
                    CompleteAi(run, state, "failed", "Agent 标记 failed，且未生成结果文件");
                    return;
                }
            }
            else
            {
                if (msg.State == "done" || msg.State == "failed")
                {
                    bool ok = msg.State == "done";
                    state.outputSummary = Short(msg.ResultBody, 2000);
                    CompleteAi(run, state, ok ? "succeeded" : "failed", ok ? "原任务已标记 done" : "Agent 标记 failed");
                    return;
                }
            }

            if (step.ai.wait == "none" && msg.DeliveryState == "submitted")
            {
                CompleteAi(run, state, "succeeded", "消息已回车；按配置不等待 Agent 结果");
                return;
            }

            // 超时从明确回车时间开始计算；尚未投递或仍在排队不能误判为执行超时。
            string timeoutBaseline = !string.IsNullOrEmpty(state.lastResumedAt) ? state.lastResumedAt : state.deliveredAt;
            if (msg.DeliveryState == "submitted" && !string.IsNullOrEmpty(timeoutBaseline))
            {
                DateTime delivered;
                if (DateTime.TryParse(timeoutBaseline, out delivered) &&
                    (DateTime.Now - delivered).TotalSeconds > step.timeoutSeconds)
                {
                    state.state = "timed_out";
                    state.error = "等待 AI 结果超时；不会自动重发，请人工确认现场后继续等待、重试或确认完成";
                    state.finishedAt = Now();
                    Save(run);
                }
            }
        }

        void CompleteAi(WorkflowRun run, StepRunState state, string status, string summary)
        {
            state.state = status;
            state.finishedAt = Now();
            state.error = status == "failed" ? summary : "";
            if (!string.IsNullOrEmpty(summary)) state.outputSummary = summary;
            run.state = "running";
            Save(run);
        }

        static string Short(string text, int max)
        {
            text = text ?? "";
            return text.Length <= max ? text : text.Substring(0, max) + "…";
        }

        static string TryJsonObject(string text)
        {
            try
            {
                text = (text ?? "").Trim();
                if (text.Length == 0) return "";
                new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(text);
                return text.StartsWith("{", StringComparison.Ordinal) ? text : "";
            }
            catch { return ""; }
        }

        bool TryResolveResultFile(WorkflowRun run, StepRunState state, WorkflowStep step, out string fullPath)
        {
            fullPath = "";
            try
            {
                ProjectCfg project = ProjectManager.FindProject(host.Projects, state.projectId);
                if (project == null || !Directory.Exists(project.rootPath)) return false;
                string relative = WorkflowValues.Expand(step.ai.resultFile, run);
                fullPath = Path.IsPathRooted(relative) ? Path.GetFullPath(relative) : Path.GetFullPath(Path.Combine(project.rootPath, relative));
                return ProjectManager.IsPathInside(fullPath, project.rootPath);
            }
            catch { return false; }
        }

        public WorkflowRun GetRun(string runId)
        {
            lock (gate)
            {
                WorkflowRun run;
                if (active.TryGetValue(runId, out run)) return run;
            }
            try { return RunStore.Load(RunStore.RunDirectory(host.DataDirectory, runId)); }
            catch (Exception ex)
            {
                if (host.Log != null) host.Log("GetRun failed for " + runId + ": " + ex.Message);
                return null;
            }
        }

        public List<WorkflowRun> RecentRuns(int limit)
        {
            return RunStore.LoadRecent(host.DataDirectory, limit);
        }

        public bool CancelRun(string runId, out string error)
        {
            error = "";
            lock (gate)
            {
                WorkflowRun run;
                if (!active.TryGetValue(runId, out run))
                {
                    try { run = RunStore.Load(RunStore.RunDirectory(host.DataDirectory, runId)); }
                    catch (Exception ex) { error = ex.Message; return false; }
                }
                if (run == null) { error = "Run 不存在"; return false; }
                if (!IsActive(run.state)) { error = "该 Run 已结束，无需取消"; return false; }
                run.cancelRequested = true;
                run.state = "cancelling";
                for (int i = 0; i < run.steps.Count; i++)
                {
                    StepRunState cancelState = run.steps[i];
                    if (cancelState.type == "ai_call" && !string.IsNullOrEmpty(cancelState.messageId))
                    {
                        BusMessageSnapshot original = host.FindMessage != null
                            ? host.FindMessage(cancelState.messageId, "") : null;
                        if (original != null && original.DeliveryState != "submitted" && host.CancelMessage != null)
                            host.CancelMessage(cancelState.messageId);
                    }
                }
                for (int i = 0; i < run.steps.Count; i++)
                {
                    StepRunState s = run.steps[i];
                    if (s.state == "pending" || s.state == "ready")
                    {
                        s.state = "cancelled";
                        s.finishedAt = Now();
                        s.error = "用户取消 Run，未执行";
                    }
                    else if (s.state == "queued" && s.type != "ai_call")
                    {
                        s.state = "cancelled";
                        s.finishedAt = Now();
                        s.error = "用户在命令启动前取消";
                    }
                    else if (s.type == "ai_call" && s.state == "queued" && !string.IsNullOrEmpty(s.messageId))
                    {
                        BusMessageSnapshot msg = host.FindMessage != null
                            ? host.FindMessage(s.messageId, "") : null;
                        if (msg != null && msg.DeliveryState != "submitted")
                        {
                            string cancelError = host.CancelMessage != null ? host.CancelMessage(s.messageId) : "未配置消息取消接口";
                            if (string.IsNullOrEmpty(cancelError))
                            {
                                s.state = "cancelled";
                                s.finishedAt = Now();
                                s.error = "未投递消息已取消";
                            }
                        }
                    }
                }
                RunStore.Save(host.DataDirectory, run);
                if (runningCommandRunId != runId) FinishCancelledRunIfIdle(run);
            }
            TickSafe();
            return true;
        }

        void FinishCancelledRunIfIdle(WorkflowRun run)
        {
            for (int i = 0; i < run.steps.Count; i++)
                if (run.steps[i].state == "running" || run.steps[i].state == "waiting_input") return;
            run.state = "cancelled";
            run.finishedAt = Now();
            run.error = "用户取消；已回车的外部 Agent 任务无法由宿主撤回，请人工确认";
            RunStore.Save(host.DataDirectory, run);
            active.Remove(run.id);
        }

        public bool ResumeWaiting(string runId, string stepId, out string error)
        {
            error = "";
            lock (gate)
            {
                WorkflowRun run = GetRun(runId);
                if (run == null) { error = "Run 不存在或记录损坏"; return false; }
                StepRunState state = run.Step(stepId);
                if (state == null || state.type != "ai_call") { error = "只能继续等待 AI 步骤"; return false; }
                if (state.state != "timed_out" && state.state != "blocked" && state.state != "interrupted" && state.state != "waiting_input")
                { error = "当前状态不需要继续等待：" + state.state; return false; }
                if (!string.IsNullOrEmpty(state.messageId) && host.FindMessage != null)
                {
                    BusMessageSnapshot original = host.FindMessage(state.messageId, "");
                    if (original != null && original.DeliveryState != "submitted" && host.RequeueMessage != null)
                        host.RequeueMessage(state.messageId);
                }
                state.state = "queued";
                state.error = "用户要求继续等待；不会重新创建或发送消息";
                state.lastResumedAt = Now();
                // 继续等待给予一个完整的新等待窗口；deliveredAt 保持真实首次回车时间用于审计。
                state.startedAt = Now();
                state.finishedAt = "";
                run.state = "running";
                run.finishedAt = "";
                run.error = "";
                if (!active.ContainsKey(run.id)) active[run.id] = run;
                RunStore.Save(host.DataDirectory, run);
            }
            TickSafe();
            return true;
        }

        public bool RetryStep(string runId, string stepId, bool forceNewAiAttempt, out string error)
        {
            error = "";
            lock (gate)
            {
                WorkflowRun run = GetRun(runId);
                if (run == null) { error = "Run 不存在或记录损坏"; return false; }
                WorkflowDefinition wf;
                if (!definitions.TryGetValue(run.workflowId, out wf)) { error = "流程定义无效，不能重试"; return false; }
                WorkflowStep step = FindStep(wf, stepId);
                StepRunState state = run.Step(stepId);
                if (step == null || state == null) { error = "步骤不存在"; return false; }
                if (state.state != "failed" && state.state != "timed_out" && state.state != "blocked" &&
                    state.state != "interrupted" && state.state != "cancelled")
                { error = "当前状态不能重试：" + state.state; return false; }
                if (step.type == "ai_call" && state.attempts > 0)
                {
                    BusMessageSnapshot old = host.FindMessage != null ? host.FindMessage(state.messageId, step.ai.client) : null;
                    if (old != null && old.DeliveryState == "submitted" && !forceNewAiAttempt)
                    {
                        error = "原 AI 消息已经回车，禁止自动重发。请先确认原窗口现场；如确需创建新尝试，必须在确认提示中明确选择“新建消息”。";
                        return false;
                    }
                    if (old != null && old.DeliveryState == "submitted" && forceNewAiAttempt)
                    {
                        if (state.previousMessageIds == null) state.previousMessageIds = new List<string>();
                        state.previousMessageIds.Add(state.messageId);
                        if (host.SetMessageState != null && !host.SetMessageState(state.messageId, "failed"))
                        {
                            error = "无法关闭旧 AI 任务状态；为避免同项目并发，已阻止创建新消息";
                            return false;
                        }
                    }
                }
                for (int i = 0; i < wf.steps.Count; i++)
                {
                    WorkflowStep downstreamDefinition = wf.steps[i];
                    if (downstreamDefinition.id == stepId || !DependsOnDirectOrIndirect(downstreamDefinition, stepId, wf)) continue;
                    StepRunState downstreamState = run.Step(downstreamDefinition.id);
                    if (downstreamState != null && (downstreamState.state == "succeeded" ||
                        downstreamState.state == "running" || downstreamState.state == "queued" ||
                        downstreamState.state == "waiting_input"))
                    {
                        error = "下游步骤「" + downstreamDefinition.id + "」已成功或正在执行；为避免重复副作用，请新建 Run。";
                        return false;
                    }
                }
                bool reuseMessage = step.type == "ai_call" && !string.IsNullOrEmpty(state.messageId);
                ResetStepForRetry(state, reuseMessage);
                run.state = "running";
                run.finishedAt = "";
                run.error = "";
                run.cancelRequested = false;
                if (!active.ContainsKey(run.id)) active[run.id] = run;
                // 只重置尚未成功的下游，避免重复执行已经产生结果的命令或 Agent 任务。
                ResetDownstream(wf, run, stepId);
                RunStore.Save(host.DataDirectory, run);
            }
            TickSafe();
            return true;
        }

        void ResetDownstream(WorkflowDefinition wf, WorkflowRun run, string stepId)
        {
            for (int i = 0; i < wf.steps.Count; i++)
            {
                WorkflowStep candidate = wf.steps[i];
                if (!DependsOnDirectOrIndirect(candidate, stepId, wf)) continue;
                StepRunState downstream = run.Step(candidate.id);
                if (downstream == null) continue;
                if (downstream.state == "succeeded" || downstream.state == "running" ||
                    downstream.state == "queued" || downstream.state == "waiting_input") continue;
                ResetStepForRetry(downstream, false);
                downstream.error = "上游重试后重新等待执行";
            }
        }

        static void ResetStepForRetry(StepRunState state, bool reuseMessage)
        {
            string messageId = reuseMessage ? state.messageId : "";
            state.state = "pending";
            state.finishedAt = "";
            state.exitCode = null;
            state.outputJson = "";
            state.outputSummary = "";
            state.resultMessageId = "";
            state.messageId = messageId;
            state.deliveredAt = reuseMessage ? state.deliveredAt : "";
            state.lastResumedAt = "";
            state.completionMode = "";
            state.cancelRequested = false;
        }

        bool DependsOnDirectOrIndirect(WorkflowStep step, string ancestorId, WorkflowDefinition wf)
        {
            for (int i = 0; i < step.depends_on.Count; i++)
            {
                if (step.depends_on[i] == ancestorId) return true;
                WorkflowStep parent = FindStep(wf, step.depends_on[i]);
                if (parent != null && DependsOnDirectOrIndirect(parent, ancestorId, wf)) return true;
            }
            return false;
        }

        public bool ConfirmManual(string runId, string stepId, out string error)
        {
            error = "";
            lock (gate)
            {
                WorkflowRun run = GetRun(runId);
                if (run == null) { error = "Run 不存在"; return false; }
                StepRunState state = run.Step(stepId);
                if (state == null || state.type != "ai_call") { error = "只能人工确认 AI 步骤"; return false; }
                if (string.IsNullOrEmpty(state.messageId)) { error = "该步骤尚未创建消息，没有可核实的窗口任务；请先运行或重试，不能直接确认完成"; return false; }
                state.state = "succeeded";
                state.finishedAt = Now();
                state.completionMode = "manual_confirmed";
                state.outputSummary = "用户已在原窗口确认完成；此状态不是 Agent 自动上报";
                state.error = "";
                run.state = "running";
                run.finishedAt = "";
                if (!active.ContainsKey(run.id)) active[run.id] = run;
                if (!string.IsNullOrEmpty(state.messageId) && host.SetMessageState != null)
                {
                    try { host.SetMessageState(state.messageId, "done"); }
                    catch { /* Run 已明确记录人工确认；消息状态可稍后由用户处理 */ }
                }
                RunStore.Save(host.DataDirectory, run);
            }
            TickSafe();
            return true;
        }

        static WorkflowStep FindStep(WorkflowDefinition wf, string id)
        {
            for (int i = 0; i < wf.steps.Count; i++) if (wf.steps[i].id == id) return wf.steps[i];
            return null;
        }

        static ConditionDefinition ParseConditionExpression(string expression)
        {
            // 同时支持 "steps.x.exit_code == 0" 与规格中的 "steps.x.exit_code equals 0"。
            // 长运算符优先，避免 not_equals 被 equals 提前截断。
            string[] operators = { " not_equals ", " equals ", " exists ", " gte ", " lte ", " contains ", " gt ", " lt ", " == ", " != " };
            for (int i = 0; i < operators.Length; i++)
            {
                int pos = expression.IndexOf(operators[i], StringComparison.OrdinalIgnoreCase);
                if (pos <= 0) continue;
                string op = operators[i].Trim();
                string left = expression.Substring(0, pos).Trim();
                string right = expression.Substring(pos + operators[i].Length).Trim().Trim('\'', '"');
                if (op == "==") op = "equals";
                if (op == "!=") op = "not_equals";
                return new ConditionDefinition { left = left, op = op, right = right };
            }
            throw new Exception("when 支持 ==、!=、equals、not_equals、exists、gt/gte、lt/lte、contains：" + expression);
        }

        void FailStep(WorkflowRun run, StepRunState state, string status, string error)
        {
            state.state = status;
            state.error = error;
            state.finishedAt = Now();
            Save(run);
        }

        void FailRun(WorkflowRun run, string error)
        {
            run.state = "failed";
            run.error = error;
            run.finishedAt = Now();
            Save(run);
            lock (gate) { active.Remove(run.id); }
        }

        void Save(WorkflowRun run)
        {
            lock (gate) { RunStore.Save(host.DataDirectory, run); }
        }

        static string Now() { return DateTime.Now.ToString("yyyy-MM-ddTHH:mm:sszzz"); }
    }
}
