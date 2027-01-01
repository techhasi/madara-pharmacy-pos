using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Madara.Service.Handlers;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Madara.Service.Messaging
{
    /// <summary>The message can never be accepted as it is, so it is not tried again.</summary>
    public class MessageRejectedException : Exception
    {
        public MessageRejectedException(string message) : base(message) { }
    }

    /// <summary>
    /// The account was refused (token, credit, sender ID): nothing more is sent until the owner has saved the SMS
    /// settings or a connection test has succeeded.
    /// </summary>
    public class ProviderRefusedException : Exception
    {
        public ProviderRefusedException(string message) : base(message) { }
    }

    /// <summary>Too many requests: stop for now and try again at the next run.</summary>
    public class ProviderBusyException : InvalidOperationException
    {
        public ProviderBusyException(string message) : base(message) { }
    }

    /// <summary>
    /// SMS through Bloomwire (the Unecast REST API, OQ-120). Any other failure than those above is worth trying again.
    /// Exception messages are our own words, as they are stored; Bloomwire's are only in Data["said"].
    /// A request that times out may still have been accepted, so a retry can send a message twice.
    /// </summary>
    public sealed class BloomwireSms : IMessageProvider
    {
        /// <summary>Only tests change these two.</summary>
        internal static string BaseUrl = "https://api.unecast.com/";
        internal static TimeSpan Timeout = TimeSpan.FromSeconds(15);

        /// <summary>The API's priorities: 2 general, 0 bulk.</summary>
        private const int General = 2, Bulk = 0;

        // redirects are not followed, so the token only ever goes to the address above
        private static readonly HttpClient Http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = System.Threading.Timeout.InfiniteTimeSpan     // set per request below
        };

        private readonly string _token, _sender, _promoSender;
        private volatile string _problem;

        public BloomwireSms(string token, string sender, string promoSender)
        {
            _token = token;
            _sender = sender;
            _promoSender = promoSender ?? "";
        }

        /// <summary>Offers never go under the main sender ID.</summary>
        internal bool SendsOffers => _promoSender != "";

        /// <summary>Why the account was refused, or null.</summary>
        internal string Problem { get => _problem; set => _problem = string.IsNullOrEmpty(value) ? null : value; }

        public bool Blocked => _problem != null;
        public string Name => Blocked ? "Bloomwire - refused, nothing is sent; see Settings > SMS (Bloomwire)" : "Bloomwire";

        /// <summary>94XXXXXXXXX for a Sri Lankan mobile number, otherwise null.</summary>
        internal static string Msisdn(string phone)
        {
            string local = MessageHandler.Normalise(phone);
            return local != null && Regex.IsMatch(local, @"^07[0-8][0-9]{7}\z") ? "94" + local.Substring(1) : null;
        }

        public string Send(string channel, string kind, string phone, string body)
        {
            if (channel != "sms") throw new MessageRejectedException("Bloomwire sends SMS only");
            string to = Msisdn(phone);
            if (to == null) throw new MessageRejectedException("not a Sri Lankan mobile number");
            bool promotional = kind == "promotion";
            if (promotional && !SendsOffers) throw new MessageRejectedException("no sender ID for offers is set");
            try
            {
                var reply = Call(HttpMethod.Post, "v2/send", new JObject
                {
                    ["channel"] = "sms", ["from"] = promotional ? _promoSender : _sender, ["to"] = to,
                    ["message"] = body, ["priority"] = promotional ? Bulk : General
                }, body);
                return MessageId(reply, to);
            }
            catch (ProviderRefusedException ex)
            {
                _problem = ex.Message;
                throw;
            }
        }

        /// <summary>The account balance as Bloomwire words it; null when the reply has none.</summary>
        public string Balance()
        {
            var reply = Call(HttpMethod.Get, "v2/account/balance", null, null);
            var data = reply?["data"] as JObject;
            var value = (reply?["balance"] ?? data?["balance"]) as JValue;
            if (value?.Value == null) return null;
            var currency = (reply?["currency"] ?? data?["currency"]) as JValue;
            string text = (currency?.Value == null ? "" : currency.ToString() + " ")
                          + Convert.ToString(value.Value, System.Globalization.CultureInfo.InvariantCulture);
            return Clean(text, null);
        }

        /// <summary>The reply format of a successful send is not documented, so a missing id is not an error.</summary>
        private static string MessageId(JObject reply, string to)
        {
            var data = reply?["data"] as JObject;
            var value = (reply?["message_id"] ?? reply?["id"] ?? data?["message_id"] ?? data?["id"]) as JValue;
            string id = value?.Value?.ToString();
            return id != null && Regex.IsMatch(id, @"^[A-Za-z0-9_.\-]{1,64}\z") && !id.Contains(to.Substring(2)) ? id : null;
        }

        private JObject Call(HttpMethod method, string path, JObject content, string body)
        {
            int status;
            string text;
            try
            {
                using (var request = new HttpRequestMessage(method, BaseUrl + path))
                using (var cancel = new CancellationTokenSource(Timeout))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
                    if (content != null)
                        request.Content = new StringContent(content.ToString(Formatting.None), Encoding.UTF8, "application/json");
                    using (var response = Http.SendAsync(request, cancel.Token).GetAwaiter().GetResult())
                    {
                        status = (int)response.StatusCode;
                        text = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    }
                }
            }
            catch (OperationCanceledException) { throw new InvalidOperationException("Bloomwire did not answer in time"); }
            catch (HttpRequestException) { throw new InvalidOperationException("could not reach Bloomwire; check the internet connection"); }

            JObject reply = null;
            try
            {
                reply = JsonConvert.DeserializeObject<JToken>(text ?? "",
                    new JsonSerializerSettings { FloatParseHandling = FloatParseHandling.Decimal }) as JObject;
            }
            catch (JsonException) { }

            bool ok = status >= 200 && status < 300;
            bool error = string.Equals(reply?["status"]?.ToString(), "error", StringComparison.OrdinalIgnoreCase);
            if (ok && !error) return reply;
            if (ok) status = int.TryParse(reply["code"]?.ToString(), out int code) ? code : 0;

            string words =
                status == 401 ? "Bloomwire did not accept the API token" :
                status == 402 ? "not enough credit in the Bloomwire account" :
                status == 403 ? "Bloomwire does not allow this; check that the sender ID is approved" :
                status == 404 ? "Bloomwire did not find the address or account" :
                status == 429 ? "Bloomwire is busy (too many requests)" :
                status >= 500 ? "Bloomwire has a fault" :
                status >= 400 && status != 408 ? "Bloomwire rejected the message" : "Bloomwire gave an unexpected reply";
            if (status != 0) words += $" (HTTP {status})";
            Exception failure =
                status >= 401 && status <= 404 ? new ProviderRefusedException(words) :
                status == 429 ? new ProviderBusyException(words) :
                status >= 400 && status < 500 && status != 408 ? new MessageRejectedException(words) :
                (Exception)new InvalidOperationException(words);
            failure.Data["said"] = Clean(reply?["message"]?.ToString(), body);      // shown on a test, never stored
            throw failure;
        }

        /// <summary>A reply may quote the request back; the token, the text and any number must not be kept or shown.</summary>
        private string Clean(string said, string body)
        {
            if (string.IsNullOrEmpty(said)) return "";
            said = said.Replace(_token, "#");
            if (!string.IsNullOrEmpty(body)) said = said.Replace(body, "#");
            said = Regex.Replace(said, @"\+?\d[\d \-]{7,}\d", "#");
            return said.Length > 150 ? said.Substring(0, 150) : said;
        }
    }
}
