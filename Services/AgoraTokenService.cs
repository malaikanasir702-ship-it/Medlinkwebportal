using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace MedLinkPortal.Services
{
    /// <summary>
    /// Generates Agora RTC tokens using the AccessToken2 algorithm (pure C# — no NuGet required).
    /// Reference: https://docs.agora.io/en/voice-calling/reference/access-token
    /// </summary>
    public class AgoraTokenService
    {
        private const int TokenExpirationSeconds = 3600; // 1 hour
        private const int PrivilegeExpirationSeconds = 3600;

        // Service & Privilege types (Agora AccessToken2 / 007)
        private const ushort ServiceTypeRtc = 1;
        private const ushort PrivilegeJoinChannel = 1;
        private const ushort PrivilegePublishAudioStream = 2;
        private const ushort PrivilegePublishVideoStream = 3;
        private const ushort PrivilegePublishDataStream = 4;

        private readonly string _appId;
        private readonly string _appCertificate;

        public string AppId => _appId;

        public AgoraTokenService(IConfiguration configuration)
        {
            _appId = (Environment.GetEnvironmentVariable("AGORA_APP_ID")
                  ?? configuration["Agora:AppId"]
                  ?? string.Empty).Trim().Trim('"');

            _appCertificate = (Environment.GetEnvironmentVariable("AGORA_APP_CERTIFICATE")
                           ?? Environment.GetEnvironmentVariable("AGORA_APP_CERFTFTCATF")
                           ?? Environment.GetEnvironmentVariable("AGORA_APP_CERTIFTCATE")
                           ?? Environment.GetEnvironmentVariable("AGORA_APP_CERT")
                           ?? configuration["Agora:AppCertificate"]
                           ?? string.Empty).Trim().Trim('"');
        }

        /// <summary>
        /// Generates an RTC token for a user joining a channel.
        /// channelName: e.g. "room_42" (appointmentId based)
        /// uid: numeric user ID (0 for any user)
        /// </summary>
        public string GenerateRtcToken(string channelName, uint uid = 0)
        {
            if (string.IsNullOrEmpty(_appId) ||
                _appId.StartsWith("YOUR_", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrEmpty(_appCertificate) ||
                _appCertificate.StartsWith("YOUR_", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Agora App ID or Certificate is not configured. Set AGORA_APP_ID and AGORA_APP_CERTIFICATE environment variables.");

            var issueTs = (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var expire = (uint)TokenExpirationSeconds;
            var salt = (uint)RandomNumberGenerator.GetInt32(1, 99999999);

            // Derive signing key: HMAC(salt, HMAC(issueTs, appCertificate))
            var appCertBytes = Encoding.UTF8.GetBytes(_appCertificate);
            byte[] signingKey;
            using (var hmac1 = new HMACSHA256(GetLittleEndianBytes(issueTs)))
            {
                var step1 = hmac1.ComputeHash(appCertBytes);
                using var hmac2 = new HMACSHA256(GetLittleEndianBytes(salt));
                signingKey = hmac2.ComputeHash(step1);
            }

            // Pack signing_info: appId, issueTs, expire, salt, serviceCount, ServiceRtc
            var signingInfo = new ByteBuffer();
            signingInfo.Put(Encoding.UTF8.GetBytes(_appId));
            signingInfo.Put(issueTs);
            signingInfo.Put(expire);
            signingInfo.Put(salt);
            signingInfo.Put((ushort)1); // 1 service

            // ServiceRtc
            signingInfo.Put(ServiceTypeRtc);
            signingInfo.Put((ushort)4); // privilege count (sorted ascending by key)
            signingInfo.Put(PrivilegeJoinChannel);
            signingInfo.Put(expire);
            signingInfo.Put(PrivilegePublishAudioStream);
            signingInfo.Put(expire);
            signingInfo.Put(PrivilegePublishVideoStream);
            signingInfo.Put(expire);
            signingInfo.Put(PrivilegePublishDataStream);
            signingInfo.Put(expire);
            signingInfo.Put(Encoding.UTF8.GetBytes(channelName));
            signingInfo.Put(uid == 0 ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(uid.ToString()));

            var signingInfoBytes = signingInfo.ToArray();

            byte[] signature;
            using (var hmacSig = new HMACSHA256(signingKey))
            {
                signature = hmacSig.ComputeHash(signingInfoBytes);
            }

            // Combine pack_string(signature) + signing_info, then zlib-compress
            var payload = new ByteBuffer();
            payload.Put(signature);
            payload.PutRaw(signingInfoBytes);

            using var ms = new MemoryStream();
            using (var zlib = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            {
                var raw = payload.ToArray();
                zlib.Write(raw, 0, raw.Length);
            }

            return $"007{Convert.ToBase64String(ms.ToArray())}";
        }

        private static byte[] GetLittleEndianBytes(uint v) =>
            new[]
            {
                (byte)(v & 0xFF),
                (byte)((v >> 8) & 0xFF),
                (byte)((v >> 16) & 0xFF),
                (byte)((v >> 24) & 0xFF)
            };

        // ── Minimal ByteBuffer helper ─────────────────────────────────────────
        private class ByteBuffer
        {
            private readonly System.Collections.Generic.List<byte> _buf = new();

            public void Put(ushort v)
            {
                _buf.Add((byte)(v & 0xFF));
                _buf.Add((byte)((v >> 8) & 0xFF));
            }

            public void Put(uint v)
            {
                _buf.Add((byte)(v & 0xFF));
                _buf.Add((byte)((v >> 8) & 0xFF));
                _buf.Add((byte)((v >> 16) & 0xFF));
                _buf.Add((byte)((v >> 24) & 0xFF));
            }

            public void Put(byte[] data)
            {
                Put((ushort)data.Length);
                _buf.AddRange(data);
            }

            public void PutRaw(byte[] data)
            {
                _buf.AddRange(data);
            }

            public byte[] ToArray() => _buf.ToArray();
        }
    }
}
