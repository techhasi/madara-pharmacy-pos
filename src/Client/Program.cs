using System;
using System.Threading;
using System.Windows.Forms;

namespace Madara.Client
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += (s, e) => Ui.Error("Something went wrong: " + e.Exception.Message);
            Application.Run(new LoginForm(ClientConfig.Load()));
        }
    }
}
