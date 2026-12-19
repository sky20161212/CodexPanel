// Compile with src/**/*.cs and /main:CodexPanel.EmailRebindTests on a Windows runner.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace CodexPanel
{
    internal static class EmailRebindTests
    {
        static int _count;
        static void Check(bool ok, string label)
        {
            if (!ok) throw new Exception(label);
            Console.WriteLine("PASS " + label);
            _count++;
        }

        static void Invalid(Action run, string label)
        {
            try { run(); }
            catch (FormatException e) { Check(!e.Message.Contains("private"), label); return; }
            throw new Exception("Expected rejection: " + label);
        }

        [STAThread]
        public static void Main()
        {
            var root = Path.Combine(Path.GetTempPath(), "email-rebind-" + Guid.NewGuid().ToString("N"));
            Environment.SetEnvironmentVariable("CODEX_HOME", Path.Combine(root, "home"));
            Environment.SetEnvironmentVariable("CODEXPANEL_DATA_DIR", root);
            var service = new CodexService();
            service.EnsureDirs();
            // Exercise a v2 file written before the new fields existed.
            File.WriteAllText(service.LoginStorePath, "{\"version\":2,\"accounts\":[{\"email\":\"a@example.org\"}]}");
            var accounts = service.LoadLoginAccounts();
            Check(accounts.Single().PendingEmail == "" && accounts[0].EmailChangedAt == "", "v2 defaults");
            var a = accounts[0];
            a.Password = "fake-password";
            a.TotpSecret = "fake-secret";
            a.Note = "sample";
            a.AccessToken = "fake-at";
            a.SessionToken = "fake-session";
            a.AtExpires = "later";
            accounts.Add(new LoginAccount { Email = "b@example.org", LastRebindAt = "prior" });
            service.SaveLoginAccounts(accounts);
            var queue = new EmailRebind(accounts, service.SaveLoginAccounts);
            Invalid(() => queue.Stage("a@EXAMPLE.ORG", a.Email), "case-insensitive same address");
            Invalid(() => queue.Stage("B@example.org", a.Email), "occupied address");
            Invalid(() => queue.Stage("missing@example.org----new@example.org", ""), "missing old address");
            Invalid(() => queue.Stage("name <a@example.org>", a.Email), "reject display name");
            Invalid(() => queue.Stage("x@example.org----private----other", a.Email), "reject extra columns without echo");
            Invalid(() => queue.Stage("a@example.org----x@example.org\nb@example.org----X@example.org", ""), "duplicate target");
            Invalid(() => queue.Stage("a@example.org----x@example.org\nA@example.org----y@example.org", ""), "duplicate source");
            Check(accounts[0] == a && service.LoadLoginAccounts().All(x => x.PendingEmail == ""), "no partial write");
            Invalid(() => EmailRebind.PairFiles(new StringReader(a.Email), new StringReader("")), "unequal columns");
            var pairs = EmailRebind.PairFiles(new StringReader("# old\n\na@example.org----private----private\nb@example.org"),
                new StringReader("\uFEFFnew+1@example.org----private----private----private\n# note\ny@example.org\n"));
            Check(!pairs.Contains("private") && queue.Stage(pairs, "") == 2, "two files, first column only");
            Check(!File.ReadAllText(service.LoginStorePath).Contains("private"), "discarded credentials stay out of store");
            accounts = new CodexService().LoadLoginAccounts();
            queue = new EmailRebind(accounts, service.SaveLoginAccounts);
            Check(accounts[0].PendingEmail == "new+1@example.org" && queue.Results() == "", "restart pending, no early export");
            queue.Resolve(accounts[1], false);
            Check(accounts[1].Email == "b@example.org" && accounts[1].PendingEmail == "" && accounts[1].LastRebindAt == "prior", "cancel");
            Invalid(() => queue.Stage("NEW+1@example.org", accounts[1].Email), "reserved by another pending row");
            var failed = new EmailRebind(accounts, delegate { throw new IOException("simulated"); });
            try { failed.Resolve(accounts[0], true); throw new Exception("expected save failure"); }
            catch (IOException) { Check(accounts[0].Email == a.Email && accounts[0].AccessToken == "fake-at", "save failure preserves memory"); }
            var conflict = new LoginAccount { Email = "New+1@example.org" };
            accounts.Add(conflict);
            try { queue.Resolve(accounts[0], true); throw new Exception("expected conflict"); }
            catch (InvalidOperationException) { Check(accounts[0].PendingEmail.Length > 0, "revalidate before confirm"); }
            accounts.Remove(conflict);
            var pending = accounts[0];
            queue.Resolve(pending, true);
            var changed = service.LoadLoginAccounts()[0];
            Check(changed.Email == "new+1@example.org" && changed.PendingEmail == "" && changed.PreviousEmail == a.Email, "confirmed addresses");
            Check(changed.Password == a.Password && changed.TotpSecret == a.TotpSecret && changed.Note == a.Note, "preserve unrelated fields");
            Check(changed.AccessToken == "" && changed.SessionToken == "" && changed.AtExpires == "", "old session invalidated");
            Check(!changed.Message.Contains("换绑成功") && changed.LastRebindAt == "", "no false 2FA success");
            Check(queue.Results() == "new+1@example.org----a@example.org" + Environment.NewLine, "exact export");
            try { queue.Resolve(pending, true); throw new Exception("expected stale row"); }
            catch (InvalidOperationException) { Check(true, "stale confirmation rejected"); }
            Check(queue.Stage("next@example.org", changed.Email) == 1, "single selected account");
            Check(service.MoveLoginAccountToTrash(accounts[0]), "send to trash");
            service.SaveLoginAccounts(accounts.Skip(1));
            string message;
            Check(service.RestoreTrashItem(service.LoadTrashItems().Single().Id, out message), "restore");
            var restored = service.LoadLoginAccounts().Single(x => x.Email == changed.Email);
            Check(restored.PendingEmail == "next@example.org" && restored.PreviousEmail == a.Email && restored.EmailChangedAt != "", "restore pending and completed fields");
            Check(!File.Exists(service.AuthPath) && !File.Exists(service.HistoryPath), "no changes to active auth or 2FA log");
            var snapshot = service.LoadLoginAccounts();
            var guarded = new EmailRebind(snapshot, next => service.SaveEmailChanges(snapshot, next));
            snapshot[0].RunState = 3;
            guarded.Stage("another@example.org", snapshot[0].Email);
            Check(service.LoadLoginAccounts()[0].PendingEmail == "another@example.org", "ignore runtime-only sort state");
            var outside = service.LoadLoginAccounts();
            outside[0].Note = "changed elsewhere";
            service.SaveLoginAccounts(outside);
            try { guarded.Resolve(snapshot[0], true); throw new Exception("expected stale list"); }
            catch (InvalidOperationException)
            {
                Check(service.LoadLoginAccounts()[0].Note == "changed elsewhere" && snapshot[0].PendingEmail != "", "preserve intervening edits");
            }
            Theme.InitDpi();
            Application.EnableVisualStyles();
            foreach (var mode in new[] { "dark", "light" })
            {
                Theme.ApplyTheme(mode);
                service.Settings.PrivacyMode = true;
                using (var dialog = new EmailRebindDialog(service, accounts, changed.Email))
                {
                    dialog.Show();
                    Application.DoEvents();
                    var grid = dialog.Controls.OfType<TableLayoutPanel>().SelectMany(p => p.Controls.OfType<DataGridView>()).Single();
                    Check(grid.Rows.Count == 2 && grid.Height >= 80 && !grid.Rows[0].Cells[0].Value.ToString().Contains("new+1"), mode + " masked dialog");
                    dialog.Close();
                }
            }
            Console.WriteLine("Passed " + _count + " email rebind checks");
        }
    }
}
