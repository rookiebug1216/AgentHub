// 自动化流程中心：只展示真实 YAML、校验错误和 Run 状态，不使用模拟数据。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;
using AgentHub.Core;

namespace AgentHub.Workflow
{
    class WorkflowCenterForm : Form
    {
        readonly float S;
        readonly WorkflowEngine engine;
        readonly string dataDirectory;
        readonly Font fTitle, fText, fStrong, fSmall;
        readonly Timer refresh;
        List<WorkflowDefinition> flows = new List<WorkflowDefinition>();
        List<WorkflowRun> runs = new List<WorkflowRun>();
        List<WorkflowLoadIssue> issues = new List<WorkflowLoadIssue>();
        int selectedFlow;
        string selectedRunId = "";
        string selectedStepId = "";
        int flowScroll, runScroll, stepScroll;
        Rectangle rClose, rReload, rRun;
        Rectangle rFlows, rRuns, rSteps, rIssues;
        Rectangle rCancel, rWait, rRetry, rConfirm, rOpenDir, rProjects;
        const int FlowRowH = 64;
        const int RunRowH = 52;
        const int StepRowH = 58;

        public WorkflowCenterForm(WorkflowEngine engine, string dataDirectory, float scale)
        {
            this.engine = engine;
            this.dataDirectory = dataDirectory;
            S = scale > 0 ? scale : 1f;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            DoubleBuffered = true;
            BackColor = Color.White;
            ClientSize = new Size(Px(900), Px(700));
            fTitle = MakeFont(13, true); fText = MakeFont(9, false);
            fStrong = MakeFont(9.5f, true); fSmall = MakeFont(7.8f, false);
            rClose = Rect(856, 18, 28, 28);
            rReload = Rect(626, 78, 112, 34);
            rRun = Rect(750, 78, 126, 34);
            rFlows = Rect(24, 136, 250, 500);
            rRuns = Rect(294, 136, 582, 166);
            rSteps = Rect(294, 338, 582, 208);
            rCancel = Rect(294, 560, 82, 32);
            rWait = Rect(384, 560, 96, 32);
            rRetry = Rect(488, 560, 96, 32);
            rConfirm = Rect(592, 560, 108, 32);
            rOpenDir = Rect(708, 560, 82, 32);
            rProjects = Rect(798, 560, 78, 32);
            rIssues = Rect(24, 650, 852, 30);
            RefreshData();
            SelectInitialRun();
            refresh = new Timer();
            refresh.Interval = 3000;
            refresh.Tick += delegate { RefreshData(); Invalidate(); };
            refresh.Start();
        }

        Font MakeFont(float px, bool bold)
        {
            return new Font("Microsoft YaHei UI", px * 96f / 72f * S,
                bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        }
        int Px(int v) { return (int)Math.Round(v * S); }
        Rectangle Rect(int x, int y, int w, int h) { return new Rectangle(Px(x), Px(y), Px(w), Px(h)); }

        void RefreshData()
        {
            if (engine == null) return;
            flows = engine.Definitions();
            issues = engine.Reload();
            runs = engine.RecentRuns(40);
            if (selectedFlow >= flows.Count) selectedFlow = Math.Max(0, flows.Count - 1);
            bool runExists = false;
            for (int i = 0; i < runs.Count; i++) if (runs[i].id == selectedRunId) { runExists = true; break; }
            if (!runExists) selectedRunId = runs.Count > 0 ? runs[0].id : "";
            WorkflowRun run = SelectedRun();
            if (run != null && run.Step(selectedStepId) == null)
                selectedStepId = run.steps.Count > 0 ? run.steps[0].id : "";
        }

        void SelectInitialRun()
        {
            if (runs.Count > 0)
            {
                selectedRunId = runs[0].id;
                if (runs[0].steps.Count > 0) selectedStepId = runs[0].steps[0].id;
            }
        }

        WorkflowRun SelectedRun()
        {
            for (int i = 0; i < runs.Count; i++) if (runs[i].id == selectedRunId) return runs[i];
            return null;
        }

        StepRunState SelectedStep()
        {
            WorkflowRun run = SelectedRun();
            return run == null ? null : run.Step(selectedStepId);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            using (GraphicsPath path = Round(new Rectangle(0, 0, Width, Height), Px(14))) Region = new Region(path);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (rClose.Contains(e.Location)) { Close(); return; }
            if (rReload.Contains(e.Location)) { RefreshData(); Invalidate(); return; }
            if (rRun.Contains(e.Location)) { RunSelected(); return; }
            if (rIssues.Contains(e.Location) && issues.Count > 0) { ShowIssues(); return; }
            if (rProjects.Contains(e.Location)) { Close(); return; }
            if (rOpenDir.Contains(e.Location)) { OpenRunDirectory(); return; }
            if (rCancel.Contains(e.Location) && CanCancel()) { CancelSelected(); return; }
            if (rWait.Contains(e.Location) && CanWait()) { ResumeWaiting(); return; }
            if (rRetry.Contains(e.Location) && CanRetry()) { RetrySelected(); return; }
            if (rConfirm.Contains(e.Location) && CanConfirm()) { ConfirmSelected(); return; }

            if (rFlows.Contains(e.Location))
            {
                int index = HitRow(e.Y, rFlows, FlowRowH, flowScroll);
                if (index >= 0 && index < flows.Count) { selectedFlow = index; Invalidate(); }
            }
            if (rRuns.Contains(e.Location))
            {
                int index = HitRow(e.Y, rRuns, RunRowH, runScroll);
                if (index >= 0 && index < runs.Count)
                {
                    selectedRunId = runs[index].id;
                    selectedStepId = runs[index].steps.Count > 0 ? runs[index].steps[0].id : "";
                    stepScroll = 0;
                    Invalidate();
                }
            }
            if (rSteps.Contains(e.Location))
            {
                WorkflowRun run = SelectedRun();
                int index = HitRow(e.Y, rSteps, StepRowH, stepScroll);
                if (run != null && index >= 0 && index < run.steps.Count)
                {
                    selectedStepId = run.steps[index].id;
                    Invalidate();
                }
            }
        }

        int HitRow(int mouseY, Rectangle viewport, int rowHeight, int scroll)
        {
            return (mouseY - viewport.Y - Px(8) + scroll) / Px(rowHeight);
        }

        void RunSelected()
        {
            if (flows.Count == 0 || selectedFlow >= flows.Count) return;
            try
            {
                WorkflowRun run = engine.StartRun(flows[selectedFlow].id, "manual");
                selectedRunId = run.id;
                selectedStepId = run.steps.Count > 0 ? run.steps[0].id : "";
                RefreshData();
            }
            catch (Exception ex) { Warn(ex.Message, "无法启动流程"); }
        }

        void CancelSelected()
        {
            WorkflowRun run = SelectedRun();
            if (run == null) return;
            if (MessageBox.Show(this, "取消 Run「" + run.id + "」？\r\n\r\n尚未启动的步骤会取消；正在执行的自有命令会终止。已经回车到外部 Agent 的任务无法撤回，只能停止等待并人工确认。",
                "取消运行", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            string error;
            if (!engine.CancelRun(run.id, out error)) Warn(error, "取消失败");
            RefreshData();
        }

        void ResumeWaiting()
        {
            StepRunState state = SelectedStep();
            if (state == null) return;
            string error;
            if (!engine.ResumeWaiting(selectedRunId, state.id, out error)) Warn(error, "继续等待");
            RefreshData();
        }

        void RetrySelected()
        {
            StepRunState state = SelectedStep();
            if (state == null) return;
            bool forceNew = false;
            if (state.type == "ai_call" && !string.IsNullOrEmpty(state.messageId))
            {
                DialogResult answer = MessageBox.Show(this,
                    "重试 AI 步骤可能再次操作外部窗口。\r\n\r\n选择“是”：复用原消息（仅适用于尚未回车）。\r\n选择“否”：确认原现场已结束后，关闭旧任务并创建新消息。\r\n选择“取消”：不执行任何操作。",
                    "确认重试 AI 步骤", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
                if (answer == DialogResult.Cancel) return;
                forceNew = answer == DialogResult.No;
                if (forceNew && MessageBox.Show(this, "请确认你已经查看原 Agent 窗口，且旧任务不会继续执行或与新任务冲突。\r\n\r\n仍要创建新消息吗？",
                    "再次确认现场", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            }
            else if (MessageBox.Show(this, "确定重试当前步骤？命令可能再次产生副作用，请先确认上次执行结果。",
                "重试步骤", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            string error;
            if (!engine.RetryStep(selectedRunId, state.id, forceNew, out error)) Warn(error, "重试被阻止");
            RefreshData();
        }

        void ConfirmSelected()
        {
            StepRunState state = SelectedStep();
            if (state == null) return;
            if (MessageBox.Show(this, "人工确认仅表示你已经在原窗口核实结果，不是 Agent 自动上报的 done。\r\n\r\n确定将该步骤标记为“人工确认完成”并释放同项目队列吗？",
                "确认现场", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            string error;
            if (!engine.ConfirmManual(selectedRunId, state.id, out error)) Warn(error, "确认失败");
            RefreshData();
        }

        void OpenRunDirectory()
        {
            WorkflowRun run = SelectedRun();
            if (run == null) return;
            try
            {
                string dir = RunStore.RunDirectory(dataDirectory, run.id);
                Directory.CreateDirectory(dir);
                Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch (Exception ex) { Warn(ex.Message, "打开运行目录"); }
        }

        void ShowIssues()
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            for (int i = 0; i < issues.Count; i++) sb.AppendLine(issues[i].ToString());
            MessageBox.Show(this, sb.ToString(), "流程校验错误", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        void Warn(string text, string title)
        {
            MessageBox.Show(this, text, title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        bool CanCancel()
        {
            WorkflowRun run = SelectedRun();
            return run != null && (run.state == "running" || run.state == "queued" ||
                run.state == "waiting_input" || run.state == "cancelling");
        }
        bool CanWait()
        {
            StepRunState s = SelectedStep();
            return s != null && s.type == "ai_call" && (s.state == "timed_out" || s.state == "blocked" ||
                s.state == "interrupted" || s.state == "waiting_input");
        }
        bool CanRetry()
        {
            StepRunState s = SelectedStep();
            return s != null && (s.state == "failed" || s.state == "timed_out" || s.state == "blocked" ||
                s.state == "interrupted" || s.state == "cancelled");
        }
        bool CanConfirm()
        {
            StepRunState s = SelectedStep();
            return s != null && s.type == "ai_call" && s.state != "succeeded" && s.state != "cancelled";
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            int delta = -e.Delta / 2;
            if (rFlows.Contains(e.Location)) flowScroll = Math.Max(0, Math.Min(MaxScroll(flows.Count, FlowRowH, rFlows.Height), flowScroll + delta));
            if (rRuns.Contains(e.Location)) runScroll = Math.Max(0, Math.Min(MaxScroll(runs.Count, RunRowH, rRuns.Height), runScroll + delta));
            WorkflowRun run = SelectedRun();
            if (rSteps.Contains(e.Location) && run != null)
                stepScroll = Math.Max(0, Math.Min(MaxScroll(run.steps.Count, StepRowH, rSteps.Height), stepScroll + delta));
            Invalidate();
        }

        int MaxScroll(int count, int rowHeight, int viewportHeight)
        {
            return Math.Max(0, count * Px(rowHeight) + Px(16) - viewportHeight);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool hand = rClose.Contains(e.Location) || rReload.Contains(e.Location) || rRun.Contains(e.Location) ||
                rFlows.Contains(e.Location) || rRuns.Contains(e.Location) || rSteps.Contains(e.Location) ||
                rIssues.Contains(e.Location) || rProjects.Contains(e.Location) || rOpenDir.Contains(e.Location);
            if (rCancel.Contains(e.Location) && CanCancel()) hand = true;
            if (rWait.Contains(e.Location) && CanWait()) hand = true;
            if (rRetry.Contains(e.Location) && CanRetry()) hand = true;
            if (rConfirm.Contains(e.Location) && CanConfirm()) hand = true;
            Cursor = hand ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.White);
            Color ink = Color.FromArgb(35, 43, 56);
            Color muted = Color.FromArgb(108, 117, 132);
            TextRenderer.DrawText(g, "自动化流程", fTitle, Rect(24, 18, 300, 32), ink,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, "命令在项目目录真实执行；AI 步骤只进入已绑定的项目窗口。状态未知时不会猜测成功。",
                fSmall, Rect(24, 54, 690, 22), muted, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            Button(g, rClose, "×", false, true);
            Button(g, rReload, "重新加载", false, true);
            Button(g, rRun, "立即运行", true, flows.Count > 0);
            Section(g, "流程定义", rFlows);
            Section(g, "最近 Run（点击选择）", rRuns);
            Section(g, "步骤与证据（点击选择）", rSteps);
            PaintFlows(g);
            PaintRuns(g);
            PaintSteps(g);
            PaintActions(g);
            string issueText = issues.Count == 0
                ? "所有已加载 YAML 均通过校验。"
                : issues.Count + " 个定义无效：" + issues[0].ToString() + "（点击查看全部）";
            TextRenderer.DrawText(g, issueText, fSmall, rIssues, issues.Count == 0 ? muted : Color.FromArgb(183, 91, 74),
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        void Section(Graphics g, string title, Rectangle r)
        {
            TextRenderer.DrawText(g, title, fStrong, new Rectangle(r.X, r.Y - Px(26), r.Width, Px(22)),
                Color.FromArgb(52, 61, 75), TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            using (GraphicsPath path = Round(r, Px(10)))
            {
                using (SolidBrush b = new SolidBrush(Color.FromArgb(249, 250, 252))) g.FillPath(b, path);
                using (Pen p = new Pen(Color.FromArgb(235, 238, 243))) g.DrawPath(p, path);
            }
        }

        void PaintFlows(Graphics g)
        {
            if (flows.Count == 0)
            {
                string msg = issues.Count > 0 ? "没有有效流程。请修正下方 YAML 错误后重新加载。" :
                    "workflows 目录还没有 YAML 流程。请在该目录创建文件后重新加载。";
                DrawWrapped(g, msg, new Rectangle(rFlows.X + Px(16), rFlows.Y + Px(18), rFlows.Width - Px(32), Px(100)),
                    Color.FromArgb(112, 120, 134));
                return;
            }
            for (int i = 0; i < flows.Count; i++)
            {
                WorkflowDefinition wf = flows[i];
                int y = rFlows.Y + Px(8) + i * Px(FlowRowH) - flowScroll;
                Rectangle r = new Rectangle(rFlows.X + Px(8), y, rFlows.Width - Px(16), Px(56));
                if (r.Bottom < rFlows.Top || r.Top > rFlows.Bottom) continue;
                using (GraphicsPath path = Round(r, Px(8)))
                using (SolidBrush b = new SolidBrush(i == selectedFlow ? Color.FromArgb(235, 241, 253) : Color.White)) g.FillPath(b, path);
                string trigger = wf.trigger.type == "cron" ? "Cron " + wf.trigger.cron : "手动触发";
                if (!wf.enabled) trigger = "已禁用 · " + trigger;
                TextRenderer.DrawText(g, wf.name, fStrong, new Rectangle(r.X + Px(12), r.Y + Px(5), r.Width - Px(24), Px(22)),
                    Color.FromArgb(38, 46, 59), TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, trigger + " · " + wf.steps.Count + " 步", fSmall,
                    new Rectangle(r.X + Px(12), r.Y + Px(31), r.Width - Px(24), Px(18)), Color.FromArgb(108, 117, 132),
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }

        void PaintRuns(Graphics g)
        {
            if (runs.Count == 0)
            {
                TextRenderer.DrawText(g, "还没有运行记录。选择流程并点击“立即运行”。", fSmall,
                    new Rectangle(rRuns.X + Px(18), rRuns.Y + Px(18), rRuns.Width - Px(36), Px(30)),
                    Color.FromArgb(112, 120, 134), TextFormatFlags.NoPrefix);
                return;
            }
            for (int i = 0; i < runs.Count; i++)
            {
                WorkflowRun run = runs[i];
                int y = rRuns.Y + Px(8) + i * Px(RunRowH) - runScroll;
                Rectangle r = new Rectangle(rRuns.X + Px(10), y, rRuns.Width - Px(20), Px(46));
                if (r.Bottom < rRuns.Top || r.Top > rRuns.Bottom) continue;
                bool selected = run.id == selectedRunId;
                if (selected) using (SolidBrush b = new SolidBrush(Color.FromArgb(238, 243, 253))) g.FillRectangle(b, r);
                TextRenderer.DrawText(g, run.workflowName + " · " + run.state + " · " + run.trigger, fStrong,
                    new Rectangle(r.X + Px(4), r.Y, r.Width - Px(8), Px(21)), StateColor(run.state),
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, run.id + " · " + TimeText(run.startedAt) + (string.IsNullOrEmpty(run.error) ? "" : " · " + run.error), fSmall,
                    new Rectangle(r.X + Px(4), r.Y + Px(22), r.Width - Px(8), Px(20)), Color.FromArgb(112, 120, 134),
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }

        void PaintSteps(Graphics g)
        {
            WorkflowRun run = SelectedRun();
            if (run == null)
            {
                TextRenderer.DrawText(g, "选择一个 Run 后查看步骤。", fSmall,
                    new Rectangle(rSteps.X + Px(18), rSteps.Y + Px(18), rSteps.Width - Px(36), Px(30)),
                    Color.FromArgb(112, 120, 134), TextFormatFlags.NoPrefix);
                return;
            }
            for (int i = 0; i < run.steps.Count; i++)
            {
                StepRunState s = run.steps[i];
                int y = rSteps.Y + Px(8) + i * Px(StepRowH) - stepScroll;
                Rectangle r = new Rectangle(rSteps.X + Px(10), y, rSteps.Width - Px(20), Px(52));
                if (r.Bottom < rSteps.Top || r.Top > rSteps.Bottom) continue;
                bool selected = s.id == selectedStepId;
                if (selected) using (SolidBrush b = new SolidBrush(Color.FromArgb(238, 243, 253))) g.FillRectangle(b, r);
                string delivery = s.type == "ai_call" ? AiStatus(s) : (s.exitCode.HasValue ? "退出码 " + s.exitCode.Value : "未产生退出码");
                TextRenderer.DrawText(g, s.id + " · " + s.state + " · " + delivery, fStrong,
                    new Rectangle(r.X + Px(5), r.Y + Px(2), r.Width - Px(10), Px(21)), StateColor(s.state),
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                string detail = s.error;
                if (string.IsNullOrEmpty(detail)) detail = s.outputSummary;
                if (string.IsNullOrEmpty(detail)) detail = s.messageId.Length > 0 ? "消息 " + s.messageId : "等待调度";
                TextRenderer.DrawText(g, detail, fSmall,
                    new Rectangle(r.X + Px(5), r.Y + Px(23), r.Width - Px(10), Px(18)), Color.FromArgb(91, 99, 112),
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                string timing = TimeText(s.startedAt);
                if (!string.IsNullOrEmpty(s.finishedAt)) timing += " → " + TimeText(s.finishedAt);
                else if (!string.IsNullOrEmpty(s.deliveredAt)) timing += " · 回车 " + TimeText(s.deliveredAt);
                if (!string.IsNullOrEmpty(timing))
                    TextRenderer.DrawText(g, timing, fSmall,
                        new Rectangle(r.X + Px(5), r.Y + Px(39), r.Width - Px(10), Px(13)), Color.FromArgb(140, 147, 158),
                        TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }

        string AiStatus(StepRunState s)
        {
            if (s.completionMode == "manual_confirmed") return "人工确认完成";
            if (s.state == "timed_out") return "状态待确认，未重发";
            if (!string.IsNullOrEmpty(s.resultMessageId)) return "已收到关联 result";
            if (!string.IsNullOrEmpty(s.deliveredAt)) return "已回车 · Agent 状态以 msg_mark 为准";
            if (!string.IsNullOrEmpty(s.messageId)) return "消息已创建，等待路由/回车";
            return "尚未创建消息";
        }

        void PaintActions(Graphics g)
        {
            Button(g, rCancel, "取消 Run", false, CanCancel());
            Button(g, rWait, "继续等待", false, CanWait());
            Button(g, rRetry, "重试步骤", false, CanRetry());
            Button(g, rConfirm, "确认完成", false, CanConfirm());
            Button(g, rOpenDir, "运行目录", false, SelectedRun() != null);
            Button(g, rProjects, "项目绑定", false, true);
        }

        static string TimeText(string iso)
        {
            DateTime t;
            return DateTime.TryParse(iso, out t) ? t.ToString("MM-dd HH:mm:ss") : (iso ?? "");
        }

        static Color StateColor(string state)
        {
            if (state == "succeeded") return Color.FromArgb(38, 145, 99);
            if (state == "failed" || state == "timed_out") return Color.FromArgb(190, 76, 65);
            if (state == "waiting_input" || state == "blocked" || state == "interrupted") return Color.FromArgb(190, 130, 42);
            if (state == "running" || state == "cancelling") return Color.FromArgb(55, 100, 210);
            return Color.FromArgb(100, 108, 122);
        }

        void Button(Graphics g, Rectangle r, string text, bool filled, bool enabled)
        {
            using (GraphicsPath path = Round(r, Px(7)))
            using (SolidBrush b = new SolidBrush(!enabled ? Color.FromArgb(248, 249, 251) :
                (filled ? Color.FromArgb(55, 100, 210) : Color.FromArgb(241, 245, 251)))) g.FillPath(b, path);
            TextRenderer.DrawText(g, text, fSmall, r,
                enabled ? (filled ? Color.White : Color.FromArgb(65, 78, 105)) : Color.FromArgb(184, 189, 198),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        void DrawWrapped(Graphics g, string text, Rectangle r, Color color)
        {
            TextRenderer.DrawText(g, text, fSmall, r, color,
                TextFormatFlags.WordBreak | TextFormatFlags.Top | TextFormatFlags.NoPrefix);
        }

        static GraphicsPath Round(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            int d = radius * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure(); return p;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (refresh != null) { refresh.Stop(); refresh.Dispose(); }
                fTitle.Dispose(); fText.Dispose(); fStrong.Dispose(); fSmall.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
