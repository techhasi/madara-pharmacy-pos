using System;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Madara.Client
{
    /// <summary>A tab in the main window.</summary>
    public abstract class View : UserControl
    {
        protected Api Api { get; }
        public abstract string Title { get; }

        /// <summary>What the side menu and page heading call this screen.</summary>
        public virtual string MenuText => Title;

        /// <summary>The last action started by a button or key; tests await it.</summary>
        internal Task Pending { get; private set; } = Task.CompletedTask;
        private bool _busy;

        public event Action<string> Status;
        public event Action SessionExpired;
        /// <summary>Asks the window to open another screen: its title and an optional filter.</summary>
        public event Action<string, string> Navigate;

        protected View(Api api)
        {
            Api = api;
            Dock = DockStyle.Fill;
            Font = Theme.Body;
            BackColor = Theme.Page;
            ForeColor = Theme.Ink;
            Padding = new Padding(18, 8, 18, 16);
        }

        protected void Say(string message) => Status?.Invoke(message);

        /// <summary>Runs one action at a time, so a double click cannot save a bill twice.</summary>
        protected Task Run(Func<Task> action)
        {
            if (_busy) { Say("Still working - try that again."); return Pending; }
            _busy = true;
            return Pending = Guarded(action);
        }

        private async Task Guarded(Func<Task> action)
        {
            try { await action(); }
            catch (ApiException ex) when (ex.Status == 401) { SessionExpired?.Invoke(); }
            catch (ApiException ex)
            {
                Say(ex.Message);
                Ui.Error(ex.Message);
            }
            // anything else would be lost in a task nobody awaits, leaving a half-filled screen with no reason given
            catch (Exception ex) { Program.Report(ex); }
            finally { _busy = false; }
        }

        protected void Go(string title, string filter = null) => Navigate?.Invoke(title, filter);

        /// <summary>A filter handed over by the screen that opened this one.</summary>
        public virtual void Choose(string filter) { }

        /// <summary>Called when the tab is shown.</summary>
        public virtual void Activated() { }

        /// <summary>Function keys for this screen.</summary>
        public virtual bool HandleKey(Keys key) => false;
    }
}
