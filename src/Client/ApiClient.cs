using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Madara.Shared;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Madara.Client
{
    /// <summary>Where the service is and what this PC is called. Saved per Windows user.</summary>
    public class ClientConfig
    {
        public string ServerUrl = "http://localhost:5100";
        public string Station = Environment.MachineName;

        public static string FilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MadaraPOS", "client.json");

        public static ClientConfig Load()
        {
            try { return JsonConvert.DeserializeObject<ClientConfig>(File.ReadAllText(FilePath)) ?? new ClientConfig(); }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException) { return new ClientConfig(); }
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, JsonConvert.SerializeObject(this));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }   // only the defaults are lost
        }
    }

    public class ApiException : Exception
    {
        public int Status { get; }          // 0 = the service could not be reached
        public string Code { get; }
        public ApiException(int status, string message, string code = null) : base(message) { Status = status; Code = code; }
    }

    public sealed class Api : IDisposable
    {
        private readonly HttpClient _http;

        public string Station { get; }
        public Uri BaseAddress => _http.BaseAddress;
        /// <summary>The main role: "owner" whenever the person holds it.</summary>
        public string Role { get; private set; }
        public IReadOnlyList<string> Roles { get; private set; } = new string[0];
        /// <summary>True when the signed-in person holds any of these roles.</summary>
        public bool Is(params string[] any) => any.Any(r => Roles.Contains(r));
        public string DisplayName { get; private set; }
        /// <summary>Owner or chosen staff: may edit products, adjust stock and see cost. The service checks it again.</summary>
        public bool CanManageStock { get; private set; }
        /// <summary>The service says the menus and columns shown since sign-in are out of date.</summary>
        public bool PermissionsChanged { get; private set; }

        /// <summary>This client has changed something a shift counts: opened or closed one, or saved or cancelled a bill.</summary>
        public event Action ShiftChanged;

        public Api(string serverUrl, string station)
        {
            Station = station;
            _http = new HttpClient { BaseAddress = new Uri(serverUrl.TrimEnd('/') + "/"), Timeout = System.Threading.Timeout.InfiniteTimeSpan };     // set per request below
            _http.DefaultRequestHeaders.Add("X-Station", station);
        }

        public async Task Login(string username, string pin)
        {
            var login = await Post<LoginResponse>("auth/login", new { username, pin, station = Station });
            _http.DefaultRequestHeaders.Remove("Authorization");
            _http.DefaultRequestHeaders.Add("Authorization", "Bearer " + login.Token);
            Role = login.User.Role;
            Roles = login.User.Roles ?? new List<string> { Role };      // an old service sends only the one
            DisplayName = login.User.DisplayName;
            CanManageStock = login.User.CanManageStock;
            PermissionsChanged = false;
        }

        public async Task Logout()
        {
            try { await Post<JObject>("auth/logout", new { }); }
            catch (ApiException) { }        // the token expires by itself
        }

        public Task<T> Get<T>(string path) => Send<T>(HttpMethod.Get, path, null);
        public Task<T> Post<T>(string path, object body) => Send<T>(HttpMethod.Post, path, body);
        public Task<T> Put<T>(string path, object body) => Send<T>(HttpMethod.Put, path, body);
        public Task<T> Patch<T>(string path, object body) => Send<T>(new HttpMethod("PATCH"), path, body);

        private async Task<T> Send<T>(HttpMethod method, string path, object body)
        {
            var request = new HttpRequestMessage(method, "api/v1/" + path);
            if (body != null)
                request.Content = new StringContent(JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json");

            HttpResponseMessage response;
            string text;
            try
            {
                // a backup with its upload takes far longer than a sale
                // a test SMS waits for the SMS company, which the service gives 15 seconds
                var limit = path == "backup/run" ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(path.StartsWith("sms/") ? 30 : 10);
                using (var cancel = new System.Threading.CancellationTokenSource(limit))
                    response = await _http.SendAsync(request, cancel.Token);
                text = await response.Content.ReadAsStringAsync();
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException)
            {
                throw new ApiException(0, method == HttpMethod.Get
                    ? "Cannot reach the service."
                    : "No answer from the service. Check whether it was saved before trying again.");
            }

            if (response.Headers.Contains("X-Permissions-Changed")) PermissionsChanged = true;
            var settings = new JsonSerializerSettings { DateParseHandling = DateParseHandling.None };
            if (!response.IsSuccessStatusCode)
            {
                ErrorResponse error = null;
                try { error = JsonConvert.DeserializeObject<ErrorResponse>(text, settings); }
                catch (JsonException) { }
                throw new ApiException((int)response.StatusCode, error?.Error ?? response.ReasonPhrase, error?.Code);
            }
            if (method != HttpMethod.Get && (path == "bills" || path.StartsWith("bills/") || path.StartsWith("shifts/")))
                ShiftChanged?.Invoke();
            if (string.IsNullOrEmpty(text)) return default;
            // a reply of thousands of rows is read on another thread, so the screen keeps answering meanwhile
            return text.Length < 100_000 ? JsonConvert.DeserializeObject<T>(text, settings)
                : await Task.Run(() => JsonConvert.DeserializeObject<T>(text, settings));
        }

        public async Task<bool> Ping()
        {
            try
            {
                using (var cancel = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(4)))
                    return (await _http.GetAsync("healthz", cancel.Token)).IsSuccessStatusCode;
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException) { return false; }
        }

        public void Dispose() => _http.Dispose();
    }
}
