using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Linq;
using System.Windows.Forms;

namespace CodexPanel
{
    internal sealed class EmailRebindDialog : Form
    {
        readonly List<LoginAccount> _accounts;
        readonly EmailRebind _tasks;
        readonly bool _mask;
        readonly Label _summary;
        readonly Label _selection;
        readonly TextBox _input;
        readonly DataGridView _grid;
        readonly ModernButton _confirm, _cancel, _export;
        string _selected;
        public event Action<string, string> EmailChanged;

        public EmailRebindDialog(CodexService service, List<LoginAccount> accounts, string selectedEmail)
        {
            _accounts = accounts;
            _tasks = new EmailRebind(accounts, next => service.SaveEmailChanges(accounts, next));
            _mask = service.Settings.PrivacyMode;
            _selected = selectedEmail;
            Text = "邮箱换绑";
            AutoScaleMode = AutoScaleMode.None;
            Font = Theme.FBody;
            BackColor = Theme.BgCanvas;
            ForeColor = Theme.TextPrimary;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            ClientSize = Theme.Sz(820, 590);
            MinimumSize = Theme.Sz(730, 490);
            Theme.ApplyDarkTitleBar(this);
            Theme.ApplyDialogIcon(this);

            var head = Theme.CreateDialogHeader("邮箱换绑",
                "在 ChatGPT 网页核对当前账号，进入「设置 → 账户 → 邮箱」完成验证。用新邮箱重新登录后，逐条确认同步。", null);
            var body = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5,
                BackColor = Theme.BgCanvas, Padding = Theme.Pad(20, 10, 20, 8)
            };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int h in new[] { 28, 78, 44, 30 })
                body.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.S(h)));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            _selection = Line();
            body.Controls.Add(_selection, 0, 0);
            _input = new TextBox
            {
                Dock = DockStyle.Fill, Multiline = true, AcceptsReturn = true, WordWrap = false,
                ScrollBars = ScrollBars.Both, BackColor = Theme.BgInput, ForeColor = Theme.TextPrimary,
                Font = Theme.FBody, BorderStyle = BorderStyle.FixedSingle, MaxLength = 1000000, Margin = Theme.Pad(0, 2, 0, 6)
            };
            body.Controls.Add(_input, 0, 1);
            var actions = Buttons(Theme.BgCanvas);
            actions.Controls.Add(ButtonFor("加入待办", 94, ButtonVariant.Primary, Stage));
            actions.Controls.Add(ButtonFor("导入配对 TXT", 120, ButtonVariant.Secondary, ImportPairs));
            actions.Controls.Add(ButtonFor("双文件配对", 108, ButtonVariant.Secondary, ImportColumns));
            _export = ButtonFor("导出已确认结果", 132, ButtonVariant.Secondary, Export);
            actions.Controls.Add(_export);
            body.Controls.Add(actions, 0, 2);
            _summary = Line();
            body.Controls.Add(_summary, 0, 3);
            _grid = GridHelper.CreateDarkGrid(false);
            _grid.Margin = new Padding(0);
            foreach (var name in new[] { "旧邮箱", "新邮箱", "进度" })
                _grid.Columns.Add(new DataGridViewTextBoxColumn
                {
                    HeaderText = name, SortMode = DataGridViewColumnSortMode.NotSortable,
                    FillWeight = name == "进度" ? 85 : 100
                });
            body.Controls.Add(_grid, 0, 4);

            var foot = Theme.CreateDialogFooter(64);
            var commands = Buttons(Theme.BgSidebar);
            commands.Controls.Add(ButtonFor("复制官方设置链接", 158, ButtonVariant.Blue, CopySettingsLink));
            _confirm = ButtonFor("已换绑，同步到本机", 164, ButtonVariant.Primary, delegate { Resolve(true); });
            _cancel = ButtonFor("取消待办", 94, ButtonVariant.Secondary, delegate { Resolve(false); });
            commands.Controls.Add(_confirm);
            commands.Controls.Add(_cancel);
            var close = ButtonFor("关闭", 76, ButtonVariant.Secondary, Close);
            commands.Controls.Add(close);
            CancelButton = close;
            foot.Controls.Add(commands);
            Controls.Add(body);
            Controls.Add(foot);
            Controls.Add(head);
            _grid.SelectionChanged += delegate { UpdateActions(); };
            RefreshTasks();
        }

        static FlowLayoutPanel Buttons(Color bg)
        {
            return new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0), BackColor = bg };
        }

        static Label Line()
        {
            return new Label { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
                Font = Theme.FTiny, ForeColor = Theme.TextSecondary, Margin = new Padding(0) };
        }

        ModernButton ButtonFor(string text, int width, ButtonVariant variant, Action action)
        {
            var button = new ModernButton(text, variant, width) { Height = Theme.S(34), Margin = Theme.Pad(0, 0, 8, 0) };
            button.Click += delegate
            {
                try { action(); }
                catch (FormatException ex) { Warn(ex.Message); }
                catch (InvalidOperationException ex) { Warn(ex.Message); }
                catch (Exception) { Warn("操作未完成，请检查文件权限、文件格式或默认浏览器。"); }
            };
            return button;
        }

        void Warn(string text) { MessageBox.Show(this, text, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        string Display(string email) { return PrivacyHelper.MaskEmail(email, _mask); }

        LoginAccount PendingRow()
        {
            return _grid.SelectedRows.Count == 1 ? _grid.SelectedRows[0].Tag as LoginAccount : null;
        }

        void UpdateActions()
        {
            _confirm.Enabled = _cancel.Enabled = PendingRow() != null;
        }

        void RefreshTasks()
        {
            _selection.Text = string.IsNullOrEmpty(_selected)
                ? "每行输入「旧邮箱----新邮箱」，或导入两份文件。旧邮箱须已在登录列表中。"
                : "当前账号 " + Display(_selected) + "　可直接输入新邮箱。批量请每行输入「旧邮箱----新邮箱」。";
            _grid.Rows.Clear();
            int pending = 0, done = 0, preferred = 0;
            foreach (var a in _accounts.Where(a => !string.IsNullOrEmpty(a.PendingEmail)))
            {
                int i = _grid.Rows.Add(Display(a.Email), Display(a.PendingEmail), "待本人确认");
                _grid.Rows[i].Tag = a;
                if (string.Equals(_selected, a.Email, StringComparison.OrdinalIgnoreCase)) preferred = i;
                pending++;
            }
            foreach (var a in _accounts.Where(a => !string.IsNullOrEmpty(a.EmailChangedAt)))
            {
                _grid.Rows.Add(Display(a.PreviousEmail), Display(a.Email), "已确认 · " + a.EmailChangedAt);
                done++;
            }
            if (_grid.Rows.Count > 0) _grid.CurrentCell = _grid.Rows[preferred].Cells[0];
            _summary.Text = "全部账号　待确认 " + pending + "　已确认 " + done + "　·　关闭后保留待办，已确认结果按账号保留最近一次";
            _export.Enabled = done > 0;
            UpdateActions();
        }

        void Stage()
        {
            _tasks.Stage(_input.Text, _selected);
            _input.Clear();
            RefreshTasks();
        }

        string Pick(string title)
        {
            using (var file = new OpenFileDialog { Title = title, Filter = "文本文件 (*.txt)|*.txt", CheckFileExists = true })
                return file.ShowDialog(this) == DialogResult.OK ? file.FileName : null;
        }

        void ImportPairs()
        {
            string path = Pick("选择配对文件，每行一条「旧邮箱----新邮箱」");
            if (path == null) return;
            _tasks.Stage(File.ReadAllText(path, Encoding.UTF8), "");
            RefreshTasks();
        }

        void ImportColumns()
        {
            string left = Pick("第一步：选择旧账号文件（只取第一列邮箱）");
            if (left == null) return;
            string right = Pick("第二步：选择新邮箱文件（只取第一列邮箱）");
            if (right == null) return;
            using (var oldFile = File.OpenText(left))
            using (var newFile = File.OpenText(right))
                _tasks.Stage(EmailRebind.PairFiles(oldFile, newFile), "");
            RefreshTasks();
        }

        void CopySettingsLink()
        {
            Clipboard.SetText("https://chatgpt.com/#settings/Account");
            MessageBox.Show(this, "已复制 ChatGPT 设置链接。请在浏览器打开并核对当前登录邮箱。", Text);
        }

        void Resolve(bool confirmed)
        {
            var account = PendingRow();
            if (account == null) return;
            string oldEmail = account.Email, newEmail = account.PendingEmail;
            string question = confirmed
                ? "已在 ChatGPT 完成验证，并用新邮箱重新登录？\n\n本机将更新登录邮箱并清除该行旧 AT 和会话。密码、2FA 和切号存档不变。"
                : "取消这条本机待办？此操作不会撤销网页上的更改。";
            if (MessageBox.Show(this, Display(oldEmail) + "  →  " + Display(newEmail) + "\n\n" + question,
                confirmed ? "确认同步到本机" : "取消待办", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            _tasks.Resolve(account, confirmed);
            if (confirmed)
            {
                if (string.Equals(oldEmail, _selected, StringComparison.OrdinalIgnoreCase)) _selected = newEmail;
                if (EmailChanged != null) EmailChanged(oldEmail, newEmail);
            }
            RefreshTasks();
        }

        void Export()
        {
            string text = _tasks.Results();
            if (text.Length == 0) { Warn("没有可导出的已确认记录。"); return; }
            using (var file = new SaveFileDialog { Filter = "文本文件 (*.txt)|*.txt", FileName = "email_changes_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt",
                Title = "导出全部已确认记录（含完整新旧邮箱）" })
            {
                if (file.ShowDialog(this) == DialogResult.OK) File.WriteAllText(file.FileName, text, new UTF8Encoding(false));
            }
        }
    }
}
