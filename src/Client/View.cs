using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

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

        /// <summary>A money entry sent and neither recorded nor refused, as far as this PC knows.</summary>
        protected sealed class Unanswered
        {
            public Dictionary<string, string> Typed;
            public string What, Path;
            public object Body, Chosen;     // Chosen: what was selected on the screen with it
        }

        // outlives the screen: a restarted service asks for a new sign-in, which builds the screens again
        private static readonly Dictionary<string, Unanswered> Waiting = new Dictionary<string, Unanswered>();

        private string EntryKey(string kind) => $"{Api.BaseAddress}|{Api.DisplayName}|{kind}";

        /// <summary>
        /// Asks for one money entry and sends it. The request and its id live as long as the question: with no definite
        /// answer the question comes back as typed, and OK sends the same again, which cannot record it twice.
        /// Changing anything makes a new entry; Cancel drops it. Returns the reply, or null when nothing was sent.
        /// </summary>
        /// <param name="read">Checks the answers and makes the entry (what it is, and the body with a new id); null when they are wrong.</param>
        protected async Task<JObject> SendEntry(string kind, string title, Field[] fields,
            Func<Dictionary<string, string>, Unanswered, Unanswered> read)
        {
            string key = EntryKey(kind);
            while (true)
            {
                Waiting.TryGetValue(key, out var last);
                if (last != null)
                    foreach (var f in fields)
                        if (last.Typed.TryGetValue(f.Name, out var typed)) f.Value = typed;
                var v = Ui.AskDestructive(last == null ? title : title + " - not confirmed: OK sends the same entry again", fields);
                if (v == null) { Waiting.Remove(key); return null; }
                var entry = read(v, last);
                if (entry == null) return null;
                if (entry.What == last?.What) entry = last;
                entry.Typed = v;
                Waiting[key] = entry;
                try
                {
                    var made = await Api.Post<JObject>(entry.Path, entry.Body);
                    Waiting.Remove(key);
                    return made;
                }
                catch (ApiException ex)
                {
                    bool refused = Refused(ex);
                    if (refused) Waiting.Remove(key);
                    if (refused || ex.Status == 401) throw;      // 401: the entry waits for the next sign-in
                    Ui.Error(ex.Message + "\n\nThe entry comes back. OK sends it again and cannot record it twice.");
                }
            }
        }

        /// <summary>
        /// Settles an entry left with no answer before anything else is asked: sends the same again, which cannot record
        /// it twice. Returns the reply, or null when there is none or the user said not to send it.
        /// </summary>
        protected async Task<JObject> SettleEntry(string kind, Func<Unanswered, string> question)
        {
            string key = EntryKey(kind);
            if (!Waiting.TryGetValue(key, out var last)) return null;
            if (!Ui.ConfirmDestructive(question(last))) { Waiting.Remove(key); return null; }
            try
            {
                var made = await Api.Post<JObject>(last.Path, last.Body);
                Waiting.Remove(key);
                return made;
            }
            catch (ApiException ex)
            {
                if (Refused(ex)) Waiting.Remove(key);
                throw;
            }
        }

        /// <summary>Only a plain refusal says that nothing was recorded and that sending it again would not help.</summary>
        private static bool Refused(ApiException ex)
            => ex.Status >= 400 && ex.Status < 500 && ex.Status != 401 && ex.Status != 408 && !(ex.Status == 409 && ex.Code == "busy");

        /// <summary>Says when a reply is to a resend of something recorded earlier, so it is never taken for a new entry.</summary>
        protected static bool AlreadySaved(JObject made, string what)
        {
            var at = (DateTime?)made["already_saved_at"];
            if (at != null) Ui.Info($"This {what} was already saved at {at.Value.ToLocalTime():HH:mm}. Nothing new was recorded.");
            return at != null;
        }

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
                // the service's one word for a role that may not do this says nothing to the person at the counter
                string words = ex.Status == 403 && ex.Message == "forbidden" ? "You are not allowed to do this. Ask the owner." : ex.Message;
                Say(words);
                Ui.Error(words);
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
