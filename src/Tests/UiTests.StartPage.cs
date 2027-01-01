using System;
using System.Linq;
using Madara.Client;
using Madara.Client.Views;
using Xunit;

namespace Madara.Tests
{
    public partial class UiTests
    {
        [Fact]
        public void Several_roles_and_extra_rights_start_on_the_first_screen_that_fits() => Sta(async () =>
        {
            var owner = _t.Login("owner", "O1");
            int n = 0;
            async System.Threading.Tasks.Task<Type> Start(bool stock, params string[] roles)
            {
                string name = "multi" + ++n;
                owner.Ok("users", new { username = name, display_name = name, pin = "4321", roles, can_manage_stock = stock });
                var api = new Api(_t.Url, "M" + n);
                await api.Login(name, "4321");
                return MainForm.StartPage(api, MainForm.ViewsFor(api).ToList()).GetType();
            }
            Assert.Equal(typeof(DashboardView), await Start(false, "cashier", "owner"));
            Assert.Equal(typeof(CashierView), await Start(true, "preparer", "cashier"));
            Assert.Equal(typeof(GrnView), await Start(true, "assistant", "preparer"));
            Assert.Equal(typeof(SlipView), await Start(false, "assistant", "preparer"));
            // stock rights alone do not move an assistant off the sale screen
            Assert.Equal(typeof(SlipView), await Start(true, "assistant"));
        });
    }
}
