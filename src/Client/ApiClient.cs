using System;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Madara.Client
{
    public static class ApiClient
    {
        private static HttpClient _http;
        public static string Token { get; private set; }
        public static string Role  { get; private set; }
        public static string DisplayName { get; private set; }
        public static int    UserId { get; private set; }

        public static string BaseUrl { get; private set; } = "http://127.0.0.1:5100";

        public static void Init(string baseUrl = null)
        {
            BaseUrl = baseUrl ?? "http://127.0.0.1:5100";
            _http = new HttpClient { BaseAddress = new Uri(BaseUrl + "/"), Timeout = TimeSpan.FromSeconds(10) };
        }

        public static void SetToken(string token, string role, string displayName, int userId)
        {
            Token       = token;
            Role        = role;
            DisplayName = displayName;
            UserId      = userId;
            _http.DefaultRequestHeaders.Remove("Authorization");
            _http.DefaultRequestHeaders.Add("Authorization", "Bearer " + token);
        }

        public static void ClearToken()
        {
            Token = null; Role = null; DisplayName = null; UserId = 0;
            _http.DefaultRequestHeaders.Remove("Authorization");
        }

        public static async Task<JObject> PostAsync(string path, object body)
        {
            var content  = new StringContent(JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json");
            var response = await _http.PostAsync("api/v1/" + path, content);
            string json  = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                var err = string.IsNullOrEmpty(json) ? response.ReasonPhrase : json;
                throw new ApiException((int)response.StatusCode, err);
            }
            return string.IsNullOrEmpty(json) ? new JObject() : JObject.Parse(json);
        }

        public static async Task<JObject> GetAsync(string path)
        {
            var response = await _http.GetAsync("api/v1/" + path);
            string json  = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode) throw new ApiException((int)response.StatusCode, json);
            return JObject.Parse(json);
        }

        public static async Task<bool> PingAsync()
        {
            try
            {
                var r = await _http.GetAsync("healthz");
                return r.IsSuccessStatusCode;
            }
            catch { return false; }
        }
    }

    public class ApiException : Exception
    {
        public int StatusCode { get; }
        public ApiException(int status, string message) : base(message) { StatusCode = status; }
    }
}
