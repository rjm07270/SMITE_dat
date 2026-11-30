using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace SmiteData.Api.Smite;

public static class SmiteSignature
{
    public static string Timestamp(DateTimeOffset now) =>
        now.UtcDateTime.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);

    // md5(devId + method + authKey + timestamp). Use the same timestamp in the url or it fails,
    // the old python code made it twice and could be off by a second
    public static string Create(string devId, string method, string authKey, string timestamp) =>
        Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(devId + method + authKey + timestamp)));
}
