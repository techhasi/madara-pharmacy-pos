using System;
using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Madara.Service
{
    public class TokenInfo
    {
        public int    UserId;
        public string Username;
        public string DisplayName;
        /// <summary>The main role: "owner" whenever the person holds it. Check permissions with <see cref="HasRole"/>.</summary>
        public string Role;
        public string[] Roles;
        public string Station;
        public int?   ShiftId;
        public DateTime ExpiresAt;
        /// <summary>What the person may do changed since sign-in: the counter is told, to sign them in afresh.</summary>
        public volatile bool Stale;

        /// <summary>True when the person holds any of these roles.</summary>
        public bool HasRole(params string[] any) => Array.Exists(any, r => Array.IndexOf(Roles, r) >= 0);
    }

    /// <summary>
    /// In-process token store. Tokens expire 12 h after last use or at shift close.
    /// </summary>
    public static class TokenStore
    {
        private static readonly ConcurrentDictionary<string, TokenInfo> _tokens =
            new ConcurrentDictionary<string, TokenInfo>(StringComparer.Ordinal);

        private static readonly TimeSpan Idle = TimeSpan.FromHours(12);

        public static string Issue(int userId, string username, string displayName, string role, string[] roles, string station, int? shiftId)
        {
            string token = GenerateToken();
            _tokens[token] = new TokenInfo
            {
                UserId      = userId,
                Username    = username,
                DisplayName = displayName,
                Role        = role,
                Roles       = roles,
                Station     = station,
                ShiftId     = shiftId,
                ExpiresAt   = DateTime.UtcNow.Add(Idle)
            };
            return token;
        }

        public static TokenInfo Validate(string token)
        {
            if (string.IsNullOrEmpty(token)) return null;
            if (!_tokens.TryGetValue(token, out var info)) return null;
            if (info.ExpiresAt < DateTime.UtcNow) { _tokens.TryRemove(token, out _); return null; }
            info.ExpiresAt = DateTime.UtcNow.Add(Idle); // sliding
            return info;
        }

        public static void Revoke(string token)
        {
            _tokens.TryRemove(token, out _);
        }

        /// <summary>Signs a user out everywhere (deactivation, role or PIN change).</summary>
        public static void RevokeUser(int userId)
        {
            foreach (var kv in _tokens)
                if (kv.Value.UserId == userId)
                    _tokens.TryRemove(kv.Key, out _);
        }

        /// <summary>Keeps the sign-in working (the service reads the chosen-staff flag on every request) but marks it out of date.</summary>
        public static void MarkStale(int userId)
        {
            foreach (var token in _tokens.Values)
                if (token.UserId == userId) token.Stale = true;
        }

        public static void PurgeExpired()
        {
            foreach (var kv in _tokens)
                if (kv.Value.ExpiresAt < DateTime.UtcNow)
                    _tokens.TryRemove(kv.Key, out _);
        }

        private static string GenerateToken()
        {
            byte[] raw = new byte[32];
            using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(raw);
            return Convert.ToBase64String(raw);
        }
    }
}
