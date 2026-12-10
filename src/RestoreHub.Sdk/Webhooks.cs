using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace RestoreHub.Sdk
{
    /// <summary>Verifies <c>X-RestoreHub-Signature: t=&lt;unix&gt;,v1=&lt;hex&gt;</c> webhook headers.</summary>
    public static class WebhookSignature
    {
        /// <summary>Header carrying the signature.</summary>
        public const string HeaderName = "X-RestoreHub-Signature";
        /// <summary>Default allowed clock skew.</summary>
        public static readonly TimeSpan DefaultTolerance = TimeSpan.FromSeconds(300);

        /// <summary>True when <paramref name="header"/> is a valid signature of <paramref name="rawBody"/>. Verify before JSON parsing.</summary>
        public static bool Verify(string secret, string rawBody, string? header, TimeSpan? tolerance = null, DateTimeOffset? now = null)
            => Verify(secret, Encoding.UTF8.GetBytes(rawBody ?? ""), header, tolerance, now);

        /// <summary>Byte overload, for the exact bytes received.</summary>
        public static bool Verify(string secret, byte[] rawBody, string? header, TimeSpan? tolerance = null, DateTimeOffset? now = null)
        {
            if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(header) || rawBody == null) return false;
            string? t = null, v1 = null;
            foreach (var part in header!.Split(','))
            {
                var i = part.IndexOf('=');
                if (i <= 0) continue;
                var k = part.Substring(0, i).Trim();
                var v = part.Substring(i + 1).Trim();
                if (k == "t") t = v; else if (k == "v1") v1 = v;
            }
            if (t == null || v1 == null || !long.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var ts)) return false;
            var nowSec = (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
            if (Math.Abs(nowSec - ts) > (tolerance ?? DefaultTolerance).TotalSeconds) return false;

            var expected = Encoding.ASCII.GetBytes(Compute(secret, t, rawBody));
            var given = Encoding.ASCII.GetBytes(v1.ToLowerInvariant());
            return FixedTimeEquals(expected, given);
        }

        /// <summary>Builds a header value; useful for tests.</summary>
        public static string Sign(string secret, string rawBody, DateTimeOffset timestamp)
        {
            var t = timestamp.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            return $"t={t},v1={Compute(secret, t, Encoding.UTF8.GetBytes(rawBody))}";
        }

        private static string Compute(string secret, string t, byte[] body)
        {
            var prefix = Encoding.UTF8.GetBytes(t + ".");
            var data = new byte[prefix.Length + body.Length];
            Buffer.BlockCopy(prefix, 0, data, 0, prefix.Length);
            Buffer.BlockCopy(body, 0, data, prefix.Length, body.Length);
            using var h = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
            var hash = h.ComputeHash(data);
            var sb = new StringBuilder(hash.Length * 2);
            foreach (var b in hash) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        private static bool FixedTimeEquals(byte[] a, byte[] b)
        {
#if NETSTANDARD2_0
            if (a.Length != b.Length) return false;
            var diff = 0;
            for (var i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
#else
            return CryptographicOperations.FixedTimeEquals(a, b);
#endif
        }
    }
}
