using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using BudgetDesk;

internal static class AccountDeletionTests
{
    private static int passed;
    private static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
        Console.WriteLine("PASS " + message); passed++;
    }
    private static T Find<T>(Control c, string name) where T : Control
    { return (T)c.Controls.Find(name, true).Single(); }

    private static BudgetData Sample()
    {
        var d = BudgetData.Empty();
        var bank = new Account { Id="a", Name="QA Bank", Currency="CZK", Icon="Bank", OpeningDate="2020-01-01", OpeningBalance=1000 };
        var other = new Account { Id="b", Name="Other", Currency="CZK", Icon="Wallet", OpeningDate=bank.OpeningDate };
        d.Accounts.AddRange(new[] { bank, other });
        d.TermDeposits.Add(new TermDeposit { Id="td", Name="Term", Icon="Shield", Currency="CZK", OpeningDate=bank.OpeningDate, MaturityDate="2026-01-01" });
        string cat = d.Categories[0].Id;
        for (int i=0; i<32; i++)
            d.Entries.Add(new Entry { Id="e"+i, AccountId="a", Kind="Expense", Description="Same shop",
                Payee="Market", Date="2021-03-03", Time=i==0 ? null : "11:20:40", Amount=10, RateToCzk=1, CategoryId=cat });
        d.Entries[0].CategoryId=null;
        d.Entries[0].Splits=new List<ExpenseSplit> {
            new ExpenseSplit { CategoryId=cat, Amount=4 }, new ExpenseSplit { CategoryId=d.Categories[1].Id, Amount=6 } };
        d.Entries.Add(new Entry { Id="outside", AccountId="b", Kind="Income", Description="Unrelated", Amount=20, RateToCzk=1, Date="2021-01-03" });
        Ledger.SaveTransfer(d,null,bank,d.TermDeposits[0],new DateTime(2021,1,4),null,100,100,"To term",0);
        Ledger.SaveTransfer(d,null,d.TermDeposits[0],bank,new DateTime(2026,1,4),null,60,60,"Back from term",0);
        d.Bills.Add(new RecurringBill { Id="bill", AccountId="a", Name="Rent", CategoryId=cat, Amount=20, Icon="Home",
            AnchorDate="2026-01-04", DueTime="12:30:00", Unit="Months", Interval=1, Enabled=false });
        d.PlannedExpenses.Add(new PlannedExpense { Id="plan", AccountId="a", CategoryId=cat, Amount=10, Description="Plumber", DueDate="2027-01-01" });
        d.Templates.Add(new QuickEntryTemplate { Id="tpl", AccountId="a", Kind="Expense", CategoryId=cat, Name="Coffee", Description="" });
        d.Payees.Add(new PayeeProfile { Id="shop", Name="Market", DefaultAccountId="a", DefaultCategoryId=cat });
        Ledger.Validate(d); return d;
    }

    private static void ReadList(BudgetData d)
    {
        string before=BudgetStore.Serialize(d);
        var links=new AccountReferences(d,"a");
        Check(links.Entries.Count==34 && links.BlockingCount==37 && links.Defaults.Count==1,"both transfer endpoints and every old posting count, optional defaults and unrelated entries are excluded");
        try { Ledger.DeleteAccount(d,"a"); throw new Exception("Removed a linked account"); } catch(BudgetException) { }
        Check(BudgetStore.Serialize(d)==before,"blocked deletion keeps records, account and payee defaults intact");
        foreach (string lang in new[] { "en", "el", "cs" })
        {
            UiText.Language=lang;
            using(var f=new AccountDeletionReview(()=>d,"a", include => { throw new InvalidOperationException("Unexpected deletion"); }))
            {
                f.Show(); Application.DoEvents();
                var pager=Find<PagedGridPanel>(f,"AccountReferences"); var grid=pager.Grid;
                Check(pager.ItemCount==38 && pager.PageCount>1 && Find<Button>(f,"ConfirmAccountDeletion").Enabled &&
                    f.Text.Contains("QA Bank") && Find<Label>(f,"AccountDeletionSummary").Text.Contains("37"), lang+" shows the exact deletion count plus one optional default");
                var ids=new HashSet<string>(); var lines=new List<string>();
                for(int page=0;page<pager.PageCount;page++)
                {
                    pager.PageIndex=page;
                    foreach(DataGridViewRow row in grid.Rows)
                    {
                        grid.CurrentCell=row.Cells[1]; string id=(string)row.Tag;
                        ids.Add(id);
                        var line=Find<TextBox>(f,"ReferenceDetails").Text;
                        if (!line.EndsWith("ID: "+id.Substring(2),StringComparison.Ordinal))
                            throw new Exception("Selected "+id+" but detail was "+line);
                        string path = row.Cells["location"].Value.ToString();
                        string tab = id == "b:bill" ? "Accounts & bills" : "Daily expenses";
                        if (!path.StartsWith(UiText.Get(tab) + " → ") || !line.Contains(path))
                            throw new Exception("Missing editing path for " + id);
                        lines.Add(line);
                        if (id=="e:e0")
                        {
                            typeof(DataGridView).GetMethod("OnCellContentClick",BindingFlags.Instance|BindingFlags.NonPublic)
                                .Invoke(grid,new object[] {new DataGridViewCellEventArgs(0,row.Index)});
                        }
                    }
                }
                Check(ids.Count==38 && !ids.Contains("e:outside"),lang+" all pages contain each related item once");
                Check(lines.Any(x=>x.Contains("QA Bank → Term")) && lines.Any(x=>x.Contains("Term → QA Bank")),lang+" shows both actual transfer directions");
                Check(lines.Any(x=>x.Contains("Coffee") && x.Contains(UiText.Get("Amount entered on use"))),lang+" identifies a template with a variable amount");
                Check(lines.Any(x=>x.Contains("Rent") && x.Contains(UiText.Get("Paused"))) && lines.Any(x=>x.Contains("Plumber")),lang+" identifies the paused bill and named plan");
                Check(lines.Any(x=>x.Contains("ID: e0") && x.Contains(" + ")),lang+" includes the split purchase identifier and both categories");
                bool marked=false;
                for(int page=0;page<pager.PageCount;page++)
                {
                    pager.PageIndex=page;
                    marked |= grid.Rows.Cast<DataGridViewRow>().Any(row=>(string)row.Tag=="e:e0" && (bool)row.Cells[0].Value);
                }
                Check(marked && Find<Button>(f,"ConfirmAccountDeletion").Enabled && BudgetStore.Serialize(d)==before,lang+" review marks survive paging without changing the budget");
                f.Close();
            }
        }
    }
    private static void Modal(Action open, Action<Form> examine)
    {
        Exception failure=null;
        using(var timer=new Timer { Interval=100 })
        {
            timer.Tick+=delegate {
                timer.Stop(); var f=Application.OpenForms.Cast<Form>().Last();
                try { examine(f); } catch(Exception ex) { failure=ex; f.Close(); }
            };
            timer.Start(); open();
        }
        if(failure!=null) throw failure;
    }
    private static void DepositConflict()
    {
        var d = Sample();
        Ledger.SaveTransfer(d, null, d.TermDeposits[0], d.Accounts[1], new DateTime(2026,2,1), null, 20, 20, "Other withdrawal", 0);
        string before = BudgetStore.Serialize(d);
        try { Ledger.DeleteAccount(d, "a", true); throw new Exception("Unfunded withdrawal accepted"); }
        catch (BudgetException ex) { Check(ex.Message.Contains("Term") && ex.Message.Contains("2026-02-01"), "a deposit conflict identifies the deposit and the affected date"); }
        Check(before == BudgetStore.Serialize(d), "a conflicting cascade makes no partial changes");
        using (var review = new AccountDeletionReview(() => d, "a", include => { }))
        {
            Check(!Find<Button>(review, "ConfirmAccountDeletion").Enabled &&
                Find<Label>(review, "AccountDeletionSummary").Text.Contains("Search all history"),
                "the popup explains where to resolve a deposit conflict before enabling deletion");
        }
    }

    private static void BulkDelete(string path)
    {
        var d = Sample();
        var unrelated = d.Accounts[1];
        var cat = d.Categories[0].Id;
        d.PlannedExpenses.Add(new PlannedExpense { Id="keep-plan", AccountId=unrelated.Id, CategoryId=cat, Amount=22, Description="Keep plan", DueDate="2027-01-01" });
        d.Templates.Add(new QuickEntryTemplate { Id="keep-template", AccountId=unrelated.Id, Kind="Income", Name="Keep template", Description="" });
        d.Bills.Add(new RecurringBill { Id="keep-bill", AccountId=unrelated.Id, Name="Keep bill", Amount=40, CategoryId=cat, Icon="Home", AnchorDate="2027-01-01", Unit="Months", Interval=1 });
        d.Payees.Add(new PayeeProfile { Id="keep-payee", Name="Other shop", DefaultAccountId=unrelated.Id });
        var store = new BudgetStore(path);
        store.Save(d);
        using (var main = new MainForm(store, d, false))
        {
            main.Show(); Application.DoEvents();
            Modal(() => typeof(MainForm).GetMethod("AccountEditor", BindingFlags.Instance|BindingFlags.NonPublic)
                .Invoke(main, new object[]{ main.Data.Accounts[0] }), editor => {
                Modal(Find<Button>(editor, "ReviewAccountDeletion").PerformClick, review => {
                    var remove = Find<Button>(review, "ConfirmAccountDeletion");
                    Check(remove.Text == UiText.Get("Delete account and all linked records") &&
                        review.AcceptButton == review.CancelButton, "bulk deletion has an explicit button and Close is the default");
                    main.Commit(copy => copy.Entries.Add(new Entry { Id="later", AccountId="a", Kind="Income", Description="New posting", Date="2026-01-01", Amount=10, RateToCzk=1 }));
                    remove.PerformClick();
                    Check(main.Data.Accounts.Count == 2 && Find<Label>(review, "AccountDeletionSummary").Text.Contains("38") &&
                        Find<PagedGridPanel>(review, "AccountReferences").ItemCount == 39,
                        "a changed budget redisplays the current records before accepting deletion");
                    remove.PerformClick();
                });
            });
        }
        var after = store.Load();
        Check(after.Accounts.Single().Id == "b" && after.Entries.Single().Id == "outside" &&
            after.Bills.Single().Id == "keep-bill" && after.PlannedExpenses.Single().Id == "keep-plan" &&
            after.Templates.Single().Id == "keep-template", "one click removes exactly the listed account, entries, schedules, plans and templates");
        Check(after.Payees.Single(p => p.Id == "shop").DefaultAccountId == null &&
            after.Payees.Single(p => p.Id == "shop").DefaultCategoryId == cat &&
            after.Payees.Single(p => p.Id == "keep-payee").DefaultAccountId == "b",
            "payee profiles survive and only the deleted account defaults are cleared");
        Check(after.TermDeposits.Single().Id == "td" && Ledger.Balance(after, "td", new DateTime(2026,12,31)) == 0 &&
            Ledger.Balance(after, "b", new DateTime(2026,12,31)) == 20, "transfer reversals persist without removing the counterparty");
        var backups = Directory.GetFiles(Path.Combine(path, "Backups"), "*.json");
        Check(backups.Any(f => BudgetStore.ReadBackup(f).Entries.Any(e => e.Id == "later")), "the automatic backup includes the state immediately before bulk deletion");
    }

    [STAThread]
    private static int Main()
    {
        string path=Path.Combine(Path.GetTempPath(),"BudgetDesk-Delete-"+Guid.NewGuid().ToString("N"));
        try
        {
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            var d=Sample(); ReadList(d); UiText.Language="en";
            DepositConflict();
            BulkDelete(Path.Combine(path, "Bulk"));
            var store=new BudgetStore(path);
            using(var main=new MainForm(store,d,false))
            {
                main.Show(); Application.DoEvents();
                Action edit=()=>typeof(MainForm).GetMethod("AccountEditor",BindingFlags.Instance|BindingFlags.NonPublic)
                    .Invoke(main,new object[]{ main.Data.Accounts[0] });
                Modal(edit, editor=>{
                    Modal(Find<Button>(editor,"ReviewAccountDeletion").PerformClick, list=>{
                        Check(list is AccountDeletionReview && Find<Button>(list,"ConfirmAccountDeletion").Enabled,"the account card opens the guarded list before confirmation");
                        list.CancelButton.PerformClick();
                    });
                    Check(editor.Visible && main.Data.Accounts.Count==2,"closing the review returns to the account editor"); editor.CancelButton.PerformClick();
                });
                main.Commit(x=>{ x.Entries.RemoveAll(e=>e.AccountId=="a" || e.ToAccountId=="a"); x.Bills.Clear(); x.PlannedExpenses.Clear(); x.Templates.Clear(); });
                Modal(edit, editor=>{
                    Modal(Find<Button>(editor,"ReviewAccountDeletion").PerformClick, list=>{
                        Check(Find<Label>(list,"AccountDeletionSummary").Text.Contains("1,000") || Find<Label>(list,"AccountDeletionSummary").Text.Contains(Theme.MoneyText(1000,"CZK")),
                            "unblocked confirmation identifies the opening balance being removed");
                        Find<Button>(list,"ConfirmAccountDeletion").PerformClick();
                    });
                });
                var after=store.Load();
                Check(after.Accounts.Single().Id=="b" && after.Entries.Single().Id=="outside" &&
                    after.Payees.Single().DefaultAccountId==null && after.Payees.Single().DefaultCategoryId==after.Categories[0].Id,
                    "explicit deletion persists and clears only the payee account default");
            }
            Console.WriteLine(passed+" account deletion checks passed."); return 0;
        }
        catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally { if(Directory.Exists(path)) Directory.Delete(path,true); }
    }
}
