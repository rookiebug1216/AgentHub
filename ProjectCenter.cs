// 项目与窗口绑定界面：复用 AgentHub 的浅色卡片风格。
// 这里只修改用户明确确认的项目绑定，不自动推断当前聊天窗口所属项目。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;
using AgentHub.Core;
using AgentHub.Workflow;

namespace AgentHub
{
    class ProjectCenterForm : Form
    {
        readonly float S;
        readonly IList<ProjectCfg> projects;
        readonly IList<WindowBindingCfg> bindings;
        readonly IList<AgentRuntime> agents;
        readonly Action changed;
        readonly WorkflowEngine workflowEngine;
        readonly string dataDirectory;
        readonly Func<string, string> projectDeleteGuard;
        readonly Font fTitle, fText, fStrong, fSmall;
        readonly HostProjectWindowProvider provider = new HostProjectWindowProvider();
        readonly List<BusMsg> blockedMessages = new List<BusMsg>();
        int selectedBlockedMessage = -1;
        Rectangle rBlockedMessages, rBlockedPrev, rBlockedNext, rAssignProject;
        readonly List<WindowRow> windows = new List<WindowRow>();
        int selectedIndex;
        int hoverProject = -1;
        int hoverWindow = -1;
        int scrollY;
        Rectangle rAdd, rEdit, rDelete, rClose, rRefresh, rWorkflows, rPause;
        Rectangle rProjectViewport, rWindowViewport;
        const int ProjectRowH = 64;
        const int WindowRowH = 58;

        class WindowRow
        {
            public AgentRuntime Runtime;
            public long Hwnd;
            public string Client = "";
            public string AgentConfigId = "";
            public string Display = "";
            public string Detail = "";
            public bool Valid;
            public Rectangle BindRect;
            public Rectangle UnbindRect;
        }

        public ProjectCenterForm(IList<ProjectCfg> projectList, IList<WindowBindingCfg> bindingList,
            IList<AgentRuntime> runtimeList, float scale, Action onChanged,
            WorkflowEngine engine = null, string workflowDataDirectory = "",
            Func<string, string> deleteGuard = null)
        {
            S = scale > 0 ? scale : 1f;
            projects = projectList ?? new List<ProjectCfg>();
            bindings = bindingList ?? new List<WindowBindingCfg>();
            agents = runtimeList ?? new List<AgentRuntime>();
            changed = onChanged;
            workflowEngine = engine;
            dataDirectory = workflowDataDirectory;
            projectDeleteGuard = deleteGuard;

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            DoubleBuffered = true;
            BackColor = Color.White;
            ClientSize = new Size(Px(760), Px(610));
            fTitle = new Font("Microsoft YaHei UI", 13f * 96f / 72f * S, FontStyle.Bold, GraphicsUnit.Pixel);
            fText = new Font("Microsoft YaHei UI", 9f * 96f / 72f * S, FontStyle.Regular, GraphicsUnit.Pixel);
            fStrong = new Font("Microsoft YaHei UI", 9.5f * 96f / 72f * S, FontStyle.Bold, GraphicsUnit.Pixel);
            fSmall = new Font("Microsoft YaHei UI", 7.8f * 96f / 72f * S, FontStyle.Regular, GraphicsUnit.Pixel);

            rClose = Rect(716, 18, 28, 28);
            rAdd = Rect(24, 92, 104, 32);
            rEdit = Rect(136, 92, 104, 32);
            rDelete = Rect(248, 92, 76, 32);
            rPause = Rect(336, 92, 100, 32);
            rWorkflows = Rect(448, 92, 148, 32);
            rRefresh = Rect(608, 92, 128, 32);
            rProjectViewport = Rect(24, 158, 330, 404);
            rWindowViewport = Rect(374, 158, 362, 292);
            rBlockedMessages = Rect(374, 486, 362, 76);
            rBlockedPrev = Rect(382, 536, 28, 20);
            rBlockedNext = Rect(414, 536, 28, 20);
            rAssignProject = Rect(626, 533, 102, 25);
            BuildWindowRows();
            LoadBlockedMessages();
        }

        int Px(int v) { return (int)Math.Round(v * S); }
        Rectangle Rect(int x, int y, int w, int h) { return new Rectangle(Px(x), Px(y), Px(w), Px(h)); }

        static GraphicsPath Round(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            int d = radius * 2;
            if (d <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            using (GraphicsPath path = Round(new Rectangle(0, 0, Width, Height), Px(14)))
                Region = new Region(path);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (rClose.Contains(e.Location)) { DialogResult = DialogResult.Cancel; Close(); return; }
            if (rAdd.Contains(e.Location)) { AddProject(); return; }
            if (rEdit.Contains(e.Location)) { EditProject(); return; }
            if (rDelete.Contains(e.Location)) { DeleteProject(); return; }
            if (rPause.Contains(e.Location)) { ToggleProjectPause(); return; }
            if (rRefresh.Contains(e.Location)) { BuildWindowRows(); LoadBlockedMessages(); Invalidate(); return; }
            if (rWorkflows.Contains(e.Location))
            {
                using (WorkflowCenterForm form = new WorkflowCenterForm(workflowEngine, dataDirectory, S))
                    form.ShowDialog(this);
                LoadBlockedMessages();
                return;
            }
            if (rBlockedPrev.Contains(e.Location)) { CycleBlocked(-1); return; }
            if (rBlockedNext.Contains(e.Location)) { CycleBlocked(1); return; }
            if (rAssignProject.Contains(e.Location)) { AssignSelectedMessage(); return; }

            if (rProjectViewport.Contains(e.Location))
            {
                int index = ProjectAt(e.Y);
                if (index >= 0 && index < projects.Count)
                {
                    selectedIndex = index;
                    scrollY = 0;
                    Invalidate();
                }
                return;
            }

            for (int i = 0; i < windows.Count; i++)
            {
                WindowRow row = windows[i];
                if (row.BindRect.Contains(e.Location)) { BindRow(i); return; }
                if (row.UnbindRect.Contains(e.Location)) { UnbindRow(i); return; }
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int oldP = hoverProject, oldW = hoverWindow;
            hoverProject = ProjectAt(e.Y);
            hoverWindow = -1;
            for (int i = 0; i < windows.Count; i++)
                if (RowRect(i).Contains(e.Location)) { hoverWindow = i; break; }
            bool hand = rClose.Contains(e.Location) || rAdd.Contains(e.Location) || rEdit.Contains(e.Location) ||
                rDelete.Contains(e.Location) || rPause.Contains(e.Location) ||
                rWorkflows.Contains(e.Location) || rRefresh.Contains(e.Location) || hoverProject >= 0;
            for (int i = 0; i < windows.Count; i++)
                if (windows[i].BindRect.Contains(e.Location) || windows[i].UnbindRect.Contains(e.Location)) hand = true;
            Cursor = hand ? Cursors.Hand : Cursors.Default;
            if (oldP != hoverProject || oldW != hoverWindow) Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (rProjectViewport.Contains(PointToClient(Cursor.Position)))
            {
                int max = Math.Max(0, projects.Count * ProjectRowH - 330);
                scrollY = Math.Max(0, Math.Min(max, scrollY - e.Delta / 2));
                Invalidate();
            }
        }

        int ProjectAt(int mouseY)
        {
            if (!rProjectViewport.Contains(new Point(Px(180), mouseY))) return -1;
            int y = rProjectViewport.Y + Px(8) - Px(scrollY);
            for (int i = 0; i < projects.Count; i++)
            {
                Rectangle r = new Rectangle(rProjectViewport.X + Px(8), y, rProjectViewport.Width - Px(16), Px(ProjectRowH - 8));
                if (r.Contains(new Point(mouseXForHit(), mouseY))) return i;
                y += Px(ProjectRowH);
            }
            return -1;
        }

        // ProjectAt 只需要 Y 是否落在列表区域；X 使用列表内部的固定点即可。
        int mouseXForHit() { return rProjectViewport.X + Px(20); }

        Rectangle RowRect(int index)
        {
            int y = rWindowViewport.Y + Px(8) + index * Px(WindowRowH);
            return new Rectangle(rWindowViewport.X + Px(8), y, rWindowViewport.Width - Px(16), Px(WindowRowH - 8));
        }

        void LoadBlockedMessages()
        {
            blockedMessages.Clear();
            try
            {
                foreach (AgentRuntime a in agents)
                {
                    string id = Bus.IdOfCfg(a.Cfg);
                    if (id.Length == 0) continue;
                    List<BusMsg> messages = Bus.Read(id, false);
                    for (int i = 0; i < messages.Count; i++)
                    {
                        BusMsg m = messages[i];
                        if (m.state == "done" || m.state == "failed" || m.delivery_state == "submitted") continue;
                        if (m.delivery_state == "blocked" &&
                            !m.delivery_error.StartsWith("waiting_previous_task") &&
                            !m.delivery_error.StartsWith("cooldown") &&
                            (m.project_id.Length == 0 || m.delivery_error.StartsWith("target_unbound") ||
                             m.delivery_error.StartsWith("binding_stale") || m.delivery_error.StartsWith("target_ambiguous") ||
                             m.delivery_error.StartsWith("window_not_found") || m.delivery_error.StartsWith("title_changed") ||
                             m.delivery_error.StartsWith("process_mismatch") || m.delivery_error.StartsWith("calibration_required") ||
                             m.delivery_error.StartsWith("project_directory_missing")))
                            blockedMessages.Add(m);
                    }
                }
            }
            catch { /* 界面状态读取失败不应影响项目配置 */ }
        }

        void CycleBlocked(int delta)
        {
            if (blockedMessages.Count == 0) return;
            selectedBlockedMessage = (selectedBlockedMessage + delta + blockedMessages.Count) % blockedMessages.Count;
            Invalidate();
        }

        void AssignSelectedMessage()
        {
            ProjectCfg project = SelectedProject();
            if (project == null) { MessageBox.Show(this, "请先在左侧选择项目，再分配消息。", "分配项目"); return; }
            if (selectedBlockedMessage < 0 || selectedBlockedMessage >= blockedMessages.Count)
            { MessageBox.Show(this, "当前没有待分配或需重新绑定的消息。", "分配项目"); return; }
            BusMsg m = blockedMessages[selectedBlockedMessage];
            if (MessageBox.Show(this, "把消息 " + m.id + " 分配给「" + project.name + "」？\r\n\r\n之后仍会校验该客户端在此项目下的唯一有效窗口；不会绕过校准或直接发送。",
                "确认分配", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            if (!Bus.AssignProject(m, project.id, project.rootPath))
            { MessageBox.Show(this, "分配失败：消息可能已提交或被其他进程更新。", "分配项目"); return; }
            selectedBlockedMessage = -1;
            LoadBlockedMessages();
            SaveChanged();
        }

        void BuildWindowRows()
        {
            windows.Clear();
            HashSet<long> seen = new HashSet<long>();
            for (int i = 0; i < agents.Count; i++)
            {
                AgentRuntime a = agents[i];
                List<IntPtr> hs = new List<IntPtr>();
                if (a.Docks.Count > 0)
                {
                    for (int k = 0; k < a.Docks.Count; k++) hs.Add(a.Docks[k].H);
                }
                else if (a.Hwnd != IntPtr.Zero) hs.Add(a.Hwnd);
                for (int k = 0; k < hs.Count; k++)
                {
                    WindowEvidence ev = provider.Inspect(hs[k].ToInt64());
                    if (ev == null || !ev.Exists || !seen.Add(ev.Hwnd)) continue;
                    AddWindowRow(a, ev, Bus.IdOfCfg(a.Cfg));
                }
            }

            // 尚未接入 Dock 的可见聊天窗口也必须能绑定。只有该客户端存在唯一 Agent 配置时
            // 才自动关联；多账号无法从进程名可靠判断 profile，禁止猜测 agentConfigId。
            Dictionary<string, int> clientCounts = new Dictionary<string, int>();
            for (int i = 0; i < agents.Count; i++)
            {
                string client = Bus.IdOfCfg(agents[i].Cfg);
                if (client.Length == 0) continue;
                clientCounts[client] = clientCounts.ContainsKey(client) ? clientCounts[client] + 1 : 1;
            }
            foreach (KeyValuePair<string, int> pair in clientCounts)
            {
                if (pair.Value != 1) continue;
                AgentRuntime owner = null;
                for (int i = 0; i < agents.Count; i++)
                    if (Bus.IdOfCfg(agents[i].Cfg) == pair.Key) { owner = agents[i]; break; }
                if (owner == null) continue;
                IList<WindowEvidence> visible = provider.EnumerateClientWindows(pair.Key);
                for (int i = 0; i < visible.Count; i++)
                {
                    WindowEvidence ev = visible[i];
                    if (ev == null || !ev.Exists || !seen.Add(ev.Hwnd)) continue;
                    AddWindowRow(owner, ev, pair.Key);
                }
            }
        }

        void AddWindowRow(AgentRuntime owner, WindowEvidence ev, string client)
        {
            WindowRow row = new WindowRow();
            row.Runtime = owner;
            row.AgentConfigId = owner.Cfg.id ?? "";
            row.Hwnd = ev.Hwnd;
            row.Client = client;
            row.Valid = true;
            row.Display = owner.Cfg.name + " · " + (string.IsNullOrEmpty(ev.Title) ? "(无标题)" : ev.Title);
            if (row.Display.Length > 34) row.Display = row.Display.Substring(0, 34) + "…";
            row.Detail = "HWND " + ev.Hwnd;
            windows.Add(row);
        }

        ProjectCfg SelectedProject()
        {
            if (selectedIndex < 0 || selectedIndex >= projects.Count) return null;
            return projects[selectedIndex];
        }

        void AddProject()
        {
            string name;
            string path;
            if (!AskProject(out name, out path)) return;
            string err;
            ProjectCfg p;
            if (!ProjectManager.CreateProject(projects, name, path, out p, out err))
            {
                MessageBox.Show(this, err, "新建项目", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            selectedIndex = projects.Count - 1;
            SaveChanged();
        }

        void EditProject()
        {
            ProjectCfg p = SelectedProject();
            if (p == null) { MessageBox.Show(this, "请先选择一个项目。", "编辑项目"); return; }
            using (TextPrompt prompt = new TextPrompt("项目名称", p.name, S))
            {
                if (prompt.ShowDialog(this) != DialogResult.OK) return;
                string name = prompt.Value;
                using (FolderBrowserDialog fd = new FolderBrowserDialog())
                {
                    fd.Description = "选择项目根目录";
                    fd.SelectedPath = Directory.Exists(p.rootPath) ? p.rootPath : "";
                    if (fd.ShowDialog(this) != DialogResult.OK) return;
                    string err;
                    if (!ProjectManager.UpdateProject(projects, p.id, name, fd.SelectedPath, out err))
                        MessageBox.Show(this, err, "编辑项目", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    else SaveChanged();
                }
            }
        }

        void ToggleProjectPause()
        {
            ProjectCfg p = SelectedProject();
            if (p == null) { MessageBox.Show(this, "请先选择项目。", "暂停队列"); return; }
            p.deliveryPaused = !p.deliveryPaused;
            p.updatedAt = ProjectManager.NowText();
            SaveChanged();
        }

        void DeleteProject()
        {
            ProjectCfg p = SelectedProject();
            if (p == null) return;
            if (MessageBox.Show(this, "确定删除项目「" + p.name + "」吗？历史消息和运行记录不会删除。",
                "删除项目", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            if (projectDeleteGuard != null)
            {
                string guardError = projectDeleteGuard(p.id);
                if (!string.IsNullOrEmpty(guardError))
                { MessageBox.Show(this, guardError, "仍有任务依赖该项目", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            }
            string err;
            if (!ProjectManager.RemoveProject(projects, bindings, p.id, out err))
            {
                MessageBox.Show(this, err, "无法删除", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            selectedIndex = Math.Max(0, Math.Min(selectedIndex, projects.Count - 1));
            SaveChanged();
        }

        bool AskProject(out string name, out string path)
        {
            name = "";
            path = "";
            using (FolderBrowserDialog fd = new FolderBrowserDialog())
            {
                fd.Description = "选择项目根目录（之后可修改）";
                if (fd.ShowDialog(this) != DialogResult.OK) return false;
                path = fd.SelectedPath;
                string suggested = Path.GetFileName(path.TrimEnd('\\'));
                using (TextPrompt prompt = new TextPrompt("项目显示名称", suggested, S))
                {
                    if (prompt.ShowDialog(this) != DialogResult.OK) return false;
                    name = prompt.Value;
                    return true;
                }
            }
        }

        void BindRow(int index)
        {
            ProjectCfg p = SelectedProject();
            if (p == null) { MessageBox.Show(this, "请先在左侧选择要绑定的项目。", "绑定窗口"); return; }
            WindowRow row = windows[index];
            WindowEvidence ev = provider.Inspect(row.Hwnd);
            string err;
            WindowBindingCfg b;
            bool replace = false;
            if (!ProjectManager.BindWindow(bindings, row.AgentConfigId, row.Client, ev, p.id, false, out b, out err))
            {
                if (MessageBox.Show(this, err + "\r\n\r\n是否继续并替换旧绑定？", "确认替换绑定",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                replace = true;
            }
            if (replace && !ProjectManager.BindWindow(bindings, row.AgentConfigId, row.Client, ev, p.id, true, out b, out err))
            {
                MessageBox.Show(this, err, "绑定失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            SaveChanged();
        }

        void UnbindRow(int index)
        {
            ProjectCfg p = SelectedProject();
            if (p == null) return;
            WindowRow row = windows[index];
            for (int i = bindings.Count - 1; i >= 0; i--)
            {
                WindowBindingCfg b = bindings[i];
                if (b != null && b.projectId == p.id && b.hwnd == row.Hwnd &&
                    ProjectManager.NormalizeClient(b.clientType) == ProjectManager.NormalizeClient(row.Client))
                    bindings.RemoveAt(i);
            }
            SaveChanged();
        }

        void SaveChanged()
        {
            if (changed != null) changed();
            BuildWindowRows();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.White);
            Color ink = Color.FromArgb(31, 38, 51);
            Color secondary = Color.FromArgb(105, 113, 128);
            Color blue = Color.FromArgb(55, 100, 210);

            TextRenderer.DrawText(g, "项目与窗口", fTitle, Rect(24, 18, 300, 32), ink,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, "先选项目，再把对应的可见聊天窗口绑定到它。项目不匹配时不会自动投递。", fSmall,
                Rect(24, 56, 650, 22), secondary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            DrawButton(g, rClose, "×", false, true);
            DrawButton(g, rAdd, "新建项目", false, true);
            DrawButton(g, rEdit, "编辑项目", false, false);
            DrawButton(g, rDelete, "删除", false, SelectedProject() != null);
            ProjectCfg selectedProject = SelectedProject();
            DrawButton(g, rPause, selectedProject != null && selectedProject.deliveryPaused ? "恢复队列" : "暂停队列",
                selectedProject != null && selectedProject.deliveryPaused, selectedProject != null);
            DrawButton(g, rWorkflows, "自动化流程", false, true);
            DrawButton(g, rRefresh, "刷新窗口", false, false);

            DrawSection(g, "项目目录", rProjectViewport);
            DrawSection(g, "可见 Agent 窗口", rWindowViewport);
            DrawSection(g, "待分配 / 需重新绑定的消息", rBlockedMessages);
            if (projects.Count == 0)
                TextRenderer.DrawText(g, "还没有项目。新建后，普通消息需明确项目才能自动投递。", fSmall,
                    new Rectangle(rProjectViewport.X + Px(16), rProjectViewport.Y + Px(20), rProjectViewport.Width - Px(32), Px(54)),
                    secondary, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            PaintProjects(g);
            PaintWindows(g);
            PaintBlockedMessages(g);

            ProjectCfg p = SelectedProject();
            string footer = p == null ? "未选择项目" : "当前项目：" + p.name + "  ·  " + p.rootPath;
            TextRenderer.DrawText(g, footer, fSmall, Rect(24, 580, 712, 22), secondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        void DrawSection(Graphics g, string title, Rectangle r)
        {
            TextRenderer.DrawText(g, title, fStrong, new Rectangle(r.X, r.Y - Px(24), r.Width, Px(20)), inkColor(),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            using (GraphicsPath path = Round(r, Px(10)))
            {
                using (SolidBrush b = new SolidBrush(Color.FromArgb(249, 250, 252)))
                    g.FillPath(b, path);
                using (Pen pen = new Pen(Color.FromArgb(235, 238, 243))) g.DrawPath(pen, path);
            }
        }

        Color inkColor() { return Color.FromArgb(42, 49, 61); }

        void PaintProjects(Graphics g)
        {
            int y = rProjectViewport.Y + Px(8) - Px(scrollY);
            for (int i = 0; i < projects.Count; i++)
            {
                ProjectCfg p = projects[i];
                Rectangle r = new Rectangle(rProjectViewport.X + Px(8), y, rProjectViewport.Width - Px(16), Px(56));
                if (r.Bottom < rProjectViewport.Top || r.Top > rProjectViewport.Bottom) { y += Px(ProjectRowH); continue; }
                bool selected = i == selectedIndex;
                using (GraphicsPath path = Round(r, Px(8)))
                {
                    using (SolidBrush b = new SolidBrush(selected ? Color.FromArgb(235, 241, 253) :
                        (hoverProject == i ? Color.FromArgb(242, 245, 250) : Color.White))) g.FillPath(b, path);
                    if (selected) using (Pen pen = new Pen(Color.FromArgb(91, 126, 218))) g.DrawPath(pen, path);
                }
                int boundCount = 0;
                for (int k = 0; k < bindings.Count; k++) if (bindings[k] != null && bindings[k].projectId == p.id) boundCount++;
                string projectTitle = p.name + (p.deliveryPaused ? "（已暂停投递）" : "");
                TextRenderer.DrawText(g, projectTitle, fStrong, new Rectangle(r.X + Px(12), r.Y + Px(5), r.Width - Px(24), Px(22)),
                    Color.FromArgb(38, 46, 59), TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, p.rootPath, fSmall, new Rectangle(r.X + Px(12), r.Y + Px(27), r.Width - Px(24), Px(18)),
                    Color.FromArgb(112, 120, 134), TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, boundCount + " 个窗口绑定", fSmall, new Rectangle(r.X + Px(12), r.Y + Px(42), r.Width - Px(24), Px(12)),
                    Color.FromArgb(91, 126, 218), TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                y += Px(ProjectRowH);
            }
        }

        void PaintWindows(Graphics g)
        {
            ProjectCfg p = SelectedProject();
            for (int i = 0; i < windows.Count; i++)
            {
                WindowRow w = windows[i];
                Rectangle r = RowRect(i);
                using (GraphicsPath path = Round(r, Px(8)))
                using (SolidBrush b = new SolidBrush(hoverWindow == i ? Color.FromArgb(242, 245, 250) : Color.White)) g.FillPath(b, path);
                TextRenderer.DrawText(g, w.Display, fStrong, new Rectangle(r.X + Px(12), r.Y + Px(5), r.Width - Px(24), Px(22)),
                    Color.FromArgb(38, 46, 59), TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                WindowBindingCfg existing = null;
                for (int k = 0; k < bindings.Count; k++)
                {
                    WindowBindingCfg b = bindings[k];
                    if (b != null && b.hwnd == w.Hwnd && ProjectManager.NormalizeClient(b.clientType) == w.Client) { existing = b; break; }
                }
                string status = existing == null ? "未绑定项目" : "已绑定：" + ProjectName(existing.projectId);
                Color statusColor = existing != null ? Color.FromArgb(43, 145, 103) : Color.FromArgb(130, 138, 150);
                if (existing != null)
                {
                    ProjectResolveResult route = ProjectManager.ResolveTarget(projects, bindings, w.Client,
                        existing.projectId, provider);
                    if (!route.Ok)
                    {
                        status = "绑定需确认：" + route.Code;
                        statusColor = Color.FromArgb(190, 130, 42);
                    }
                    else if (w.Client == "trae" && (w.Runtime.Cfg.boxX <= 0 || w.Runtime.Cfg.boxY <= 0))
                    {
                        status += " · 输入框未校准";
                        statusColor = Color.FromArgb(190, 130, 42);
                    }
                }
                TextRenderer.DrawText(g, status + "  ·  " + w.Detail, fSmall,
                    new Rectangle(r.X + Px(12), r.Y + Px(29), r.Width - Px(150), Px(18)), statusColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                w.BindRect = new Rectangle(r.Right - Px(128), r.Y + Px(14), Px(54), Px(28));
                w.UnbindRect = new Rectangle(r.Right - Px(68), r.Y + Px(14), Px(56), Px(28));
                DrawButton(g, w.BindRect, "绑定", false, p != null);
                bool boundToSelected = p != null && existing != null && existing.projectId == p.id;
                DrawButton(g, w.UnbindRect, "解绑", false, boundToSelected);
                if (!boundToSelected) w.UnbindRect = Rectangle.Empty;
            }
            if (windows.Count == 0)
                TextRenderer.DrawText(g, "没有检测到已接入窗口。请先在 AgentHub 中选择并打开 Agent 窗口，再点刷新。", fSmall,
                    new Rectangle(rWindowViewport.X + Px(18), rWindowViewport.Y + Px(20), rWindowViewport.Width - Px(36), Px(54)),
                    secondaryColor(), TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }

        void PaintBlockedMessages(Graphics g)
        {
            if (blockedMessages.Count == 0)
            {
                TextRenderer.DrawText(g, "没有待分配或需重新绑定的阻塞消息。", fSmall,
                    new Rectangle(rBlockedMessages.X + Px(12), rBlockedMessages.Y + Px(27), rBlockedMessages.Width - Px(24), Px(20)),
                    Color.FromArgb(112, 120, 134), TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                return;
            }
            if (selectedBlockedMessage < 0) selectedBlockedMessage = 0;
            if (selectedBlockedMessage >= blockedMessages.Count) selectedBlockedMessage = blockedMessages.Count - 1;
            BusMsg m = blockedMessages[selectedBlockedMessage];
            string text = (m.project_id.Length == 0 ? "未分配项目" : m.project_id) + " · " + m.id + " · " + m.subject;
            TextRenderer.DrawText(g, text, fSmall,
                new Rectangle(rBlockedMessages.X + Px(12), rBlockedMessages.Y + Px(9), rBlockedMessages.Width - Px(24), Px(18)),
                Color.FromArgb(156, 105, 38), TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            DrawButton(g, rBlockedPrev, "‹", false, true);
            DrawButton(g, rBlockedNext, "›", false, true);
            TextRenderer.DrawText(g, (selectedBlockedMessage + 1) + "/" + blockedMessages.Count, fSmall,
                new Rectangle(rBlockedMessages.X + Px(44), rBlockedMessages.Y + Px(34), Px(70), Px(22)),
                Color.FromArgb(112, 120, 134), TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            DrawButton(g, rAssignProject, "分配到所选项目", false, SelectedProject() != null);
        }

        Color secondaryColor() { return Color.FromArgb(105, 113, 128); }

        string ProjectName(string id)
        {
            ProjectCfg p = ProjectManager.FindProject(projects, id);
            return p == null ? id : p.name;
        }

        void DrawButton(Graphics g, Rectangle r, string text, bool hover, bool filled)
        {
            bool enabled = !r.IsEmpty;
            Color back = filled ? Color.FromArgb(237, 242, 252) : Color.FromArgb(247, 248, 250);
            Color fore = enabled ? Color.FromArgb(65, 91, 155) : Color.FromArgb(184, 189, 198);
            using (GraphicsPath path = Round(r, Px(7)))
            using (SolidBrush b = new SolidBrush(back)) g.FillPath(b, path);
            TextRenderer.DrawText(g, text, fSmall, r, fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                fTitle.Dispose(); fText.Dispose(); fStrong.Dispose(); fSmall.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
