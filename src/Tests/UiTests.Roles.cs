using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Views;
using Xunit;

namespace Madara.Tests
{
    public sealed partial class UiTests
    {
        [Fact]
        public void Owner_ticks_two_roles_and_that_person_gets_both_sets_of_tabs() => Sta(async () =>
        {
            var users = new UserView(await SignIn("owner", "O1"));
            var f = Host(users);
            await users.LoadData();
            users.Users.Items.Cast<ListViewItem>().Single(r => r.Text == "cashier").Selected = true;
            Answer(("role_preparer", "1"));
            await users.Edit();
            Assert.Equal(2, _t.Count("SELECT COUNT(*) FROM user_roles r JOIN users u ON u.id=r.user_id WHERE u.username='cashier'"));
            Assert.Equal("preparer, cashier", users.Users.Items.Cast<ListViewItem>().Single(r => r.Text == "cashier").SubItems[2].Text);
            Shot(f, "roles-1-users");

            var api = await SignIn("cashier", "C1");
            Assert.Equal("Slip,Cashier,Returns,Bills,Claim bills,Labels,Customers,Accounts,Items,Stock count,Reorder,Suppliers,Expiring,Cheques and banking,Attendance", string.Join(",", MainForm.ViewsFor(api).Select(v => v.Title)));
            var main = new MainForm(api) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false };
            main.Show();
            for (int i = 0; i < 100; i++) { await Task.Delay(5); }      // let the first tab load
            Shot(main, "roles-2-cashier-preparer");
            main.ClientSize = new Size(1000, 640);
            Application.DoEvents();
            Shot(main, "roles-3-cashier-preparer-small");
            main.Close();
            Assert.Empty(_errors);
        });
    }
}
