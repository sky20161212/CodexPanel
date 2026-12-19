// EmailRebind.cs — 登录邮箱待办和本地确认。远端身份验证由用户在 ChatGPT 完成。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Mail;
using System.Text;
using System.Text.RegularExpressions;

namespace CodexPanel
{
    internal sealed class EmailRebind
    {
        readonly List<LoginAccount> _accounts;
        readonly Action<List<LoginAccount>> _save;
        static readonly StringComparer Emails = StringComparer.OrdinalIgnoreCase;

        public EmailRebind(List<LoginAccount> accounts, Action<List<LoginAccount>> save)
        {
            _accounts = accounts;
            _save = save;
        }

        internal static bool Valid(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 254 || value.Contains("----")
                || value.Contains("..") || Regex.IsMatch(value, @"[\s\x00-\x1f\x7f]")) return false;
            try
            {
                var mail = new MailAddress(value);
                return mail.Address == value && mail.User.Length <= 64
                    && !mail.User.StartsWith(".") && !mail.User.EndsWith(".")
                    && Regex.IsMatch(mail.Host, @"^(?:[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?\.)+[a-zA-Z]{2,63}$");
            }
            catch (FormatException) { return false; }
        }

        // 允许运维台的旧账号和新邮箱文件。先丢弃凭据列，不在错误或预览中回显原行。
        static List<string> ReadColumn(TextReader input, string label)
        {
            var result = new List<string>();
            int number = 0;
            string line;
            while ((line = input.ReadLine()) != null)
            {
                number++;
                line = line.Trim().TrimStart('\uFEFF');
                if (line.Length == 0 || line.StartsWith("#")) continue;
                int sep = line.IndexOf("----", StringComparison.Ordinal);
                var address = (sep < 0 ? line : line.Substring(0, sep)).Trim();
                if (!Valid(address)) throw new FormatException(label + "第 " + number + " 行邮箱无效。");
                result.Add(address);
            }
            return result;
        }

        public static string PairFiles(TextReader oldFile, TextReader newFile)
        {
            var left = ReadColumn(oldFile, "旧账号文件");
            var right = ReadColumn(newFile, "新邮箱文件");
            if (left.Count == 0 || left.Count != right.Count)
                throw new FormatException("两份文件的有效行数应相同且非空（旧 " + left.Count + "，新 " + right.Count + "）。");
            return string.Join(Environment.NewLine, left.Zip(right, (a, b) => a + "----" + b));
        }

        // 先校验整批，再保存副本。保存失败时原列表、勾选和令牌均保持原样。
        public int Stage(string text, string selectedEmail)
        {
            var next = _accounts.Select(a => a.Copy()).ToList();
            var byEmail = next.ToLookup(a => a.Email, Emails);
            var reserved = new HashSet<string>(next.Select(a => a.Email), Emails);
            reserved.UnionWith(next.Select(a => a.PendingEmail).Where(x => !string.IsNullOrEmpty(x)));
            var rows = (text ?? "").Trim().Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);
            int added = 0;
            for (int i = 0; i < rows.Length; i++)
            {
                string line = rows[i].Trim().TrimStart('\uFEFF');
                if (line.Length == 0 || line.StartsWith("#")) continue;
                var pair = line.Split(new[] { "----" }, StringSplitOptions.None);
                if (pair.Length == 1 && rows.Length == 1 && !string.IsNullOrEmpty(selectedEmail))
                    pair = new[] { selectedEmail, line };
                string where = "第 " + (i + 1) + " 行";
                if (pair.Length != 2 || !Valid(pair[0].Trim()) || !Valid(pair[1].Trim()))
                    throw new FormatException(where + "需要有效的「旧邮箱----新邮箱」。");
                var matches = byEmail[pair[0].Trim()];
                if (matches.Count() != 1) throw new FormatException(where + "旧邮箱不在账号列表中或存在重名。");
                var account = matches.First();
                string target = pair[1].Trim();
                if (!string.IsNullOrEmpty(account.PendingEmail)) throw new FormatException(where + "旧邮箱重复或已有待办。");
                if (!reserved.Add(target)) throw new FormatException(where + "新邮箱与现有账号、待办或本批其他行重复。");
                account.PendingEmail = target;
                added++;
            }
            if (added == 0) throw new FormatException("请先输入新邮箱或导入配对。");
            Commit(next);
            return added;
        }

        public void Resolve(LoginAccount account, bool confirmed)
        {
            int index = _accounts.IndexOf(account);
            if (index < 0 || string.IsNullOrEmpty(account.PendingEmail))
                throw new InvalidOperationException("这条待办已变更，请重新选择。");
            var next = new List<LoginAccount>(_accounts);
            var updated = account.Copy();
            if (confirmed)
            {
                string target = account.PendingEmail;
                if (!Valid(target) || !Valid(account.Email) || Emails.Equals(account.Email, target)
                    || _accounts.Any(a => a != account && (Emails.Equals(a.Email, target)
                        || Emails.Equals(a.Email, account.Email) || Emails.Equals(a.PendingEmail, target))))
                    throw new InvalidOperationException("邮箱无效或已发生冲突，请核对账号后再同步。");
                updated.PreviousEmail = account.Email;
                updated.Email = target;
                updated.EmailChangedAt = updated.UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                updated.AccessToken = updated.SessionToken = updated.AtExpires = "";
                // 旧数据的 2FA 状态可能只在 Message 中，保留这一标记。
                bool old2FA = (account.Message ?? "").Contains("换绑成功");
                updated.Message = (old2FA ? "2FA 换绑成功 · " : "") + "登录邮箱已更新，请重新授权";
            }
            updated.PendingEmail = "";
            next[index] = updated;
            Commit(next);
        }

        void Commit(List<LoginAccount> next)
        {
            _save(next);
            _accounts.Clear();
            _accounts.AddRange(next);
        }

        public string Results()
        {
            var text = new StringBuilder();
            foreach (var a in _accounts)
                if (!string.IsNullOrEmpty(a.EmailChangedAt) && Valid(a.Email) && Valid(a.PreviousEmail))
                    text.AppendLine(a.Email + "----" + a.PreviousEmail);
            return text.ToString();
        }
    }
}
