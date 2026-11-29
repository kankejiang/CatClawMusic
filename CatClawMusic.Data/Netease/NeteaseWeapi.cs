using System.Globalization;
using System.Net.Http;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CatClawMusic.Data.Netease;

/// <summary>
/// 网易云 weapi 通道：AES-128-CBC 双层 + RSA NoPadding，登录会话从 Set-Cookie 读取。
/// 算法与 Android NeteaseWeapi / 插件 NeteaseWeapi.cs 一致。
/// </summary>
public sealed class NeteaseWeapi : IDisposable
{
    private const string PresetKey = "0CoJUm6Qyw8W8jud";
    private const string Iv = "0102030405060708";
    private const string Base62 = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36";

    private const string ModulusHex =
        "00e0b509f6259df8642dbc35662901477df22677ec152b5ff68ace615bb7b725152b3ab17a876aea8a5aa76d2e417629" +
        "ec4ee341f56135fccf695280104e0312ecbda92557c93870114af6c9d05c4f7f0c3685b7a46bee255932575cce10b424" +
        "d813cfe4875d3e82047b97ddef52741d546b8e289dc6935b3ece0462db0a22b8e7";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public NeteaseWeapi(HttpClient? http = null)
    {
        _ownsHttp = http is null;
        _http = http ?? new HttpClient(new HttpClientHandler
        {
            UseCookies = false,
            AllowAutoRedirect = true,
        })
        {
            Timeout = TimeSpan.FromSeconds(25),
        };
    }

    public sealed record Result(int Code, string? Message, JsonNode? Body, string? Cookie)
    {
        public bool Ok => Code == 200 && !string.IsNullOrWhiteSpace(Cookie);
    }

    public async Task<Result> CallAsync(
        string path,
        IReadOnlyDictionary<string, object?> body,
        string? cookie = null,
        CancellationToken ct = default)
    {
        try
        {
            string paramsJson = JsonSerializer.Serialize(body, JsonOptions);
            string secretKey = RandomBase62(16);
            string paramsValue = AesCbcBase64(AesCbcBase64(paramsJson, PresetKey), secretKey);
            string encSecKey = RsaNoPaddingHex(Reverse(secretKey));
            string weapiPath = path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)
                ? path[5..]
                : path.TrimStart('/');

            var form = new Dictionary<string, string>
            {
                ["params"] = paramsValue,
                ["encSecKey"] = encSecKey,
                ["csrf_token"] = CsrfToken(cookie),
            };
            using var request = new HttpRequestMessage(HttpMethod.Post, $"https://music.163.com/weapi/{weapiPath}");
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            request.Headers.TryAddWithoutValidation("Referer", "https://music.163.com/");
            if (!string.IsNullOrWhiteSpace(cookie))
                request.Headers.TryAddWithoutValidation("Cookie", cookie);
            request.Content = new FormUrlEncodedContent(form);

            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            JsonNode? root = Parse(text);
            int code = (int?)root?["code"] ?? -1;
            string? message = (string?)root?["message"] ?? (string?)root?["msg"];
            var cookies = new List<string>();
            if (response.Headers.TryGetValues("Set-Cookie", out var values))
            {
                foreach (string value in values)
                {
                    string pair = value.Split(';', 2)[0].Trim();
                    if (pair.Contains('=')) cookies.Add(pair);
                }
            }
            string? session = cookies.Count > 0
                ? string.Join("; ", cookies.Distinct(StringComparer.Ordinal))
                : (string?)root?["cookie"];
            return new Result(code, message, root, session);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or JsonException)
        {
            return new Result(-1, ex.Message, null, null);
        }
    }

    private static JsonNode? Parse(string text)
    {
        try { return JsonNode.Parse(text); } catch (JsonException) { return null; }
    }

    private static string AesCbcBase64(string text, string key)
    {
        using var aes = Aes.Create();
        aes.Key = Encoding.UTF8.GetBytes(key);
        aes.IV = Encoding.UTF8.GetBytes(Iv);
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        byte[] input = Encoding.UTF8.GetBytes(text);
        using var encryptor = aes.CreateEncryptor();
        byte[] output = encryptor.TransformFinalBlock(input, 0, input.Length);
        return Convert.ToBase64String(output);
    }

    private static string RsaNoPaddingHex(string input)
    {
        BigInteger modulus = BigInteger.Parse("0" + ModulusHex, NumberStyles.HexNumber);
        BigInteger message = new(Encoding.UTF8.GetBytes(input), isUnsigned: true, isBigEndian: true);
        BigInteger encrypted = BigInteger.ModPow(message, 65537, modulus);
        byte[] raw = encrypted.ToByteArray(isUnsigned: true, isBigEndian: true);
        byte[] padded = new byte[128];
        int copy = Math.Min(raw.Length, 128);
        Array.Copy(raw, raw.Length - copy, padded, 128 - copy, copy);
        return Convert.ToHexString(padded);
    }

    private static string RandomBase62(int length)
    {
        var builder = new StringBuilder(length);
        for (int i = 0; i < length; i++)
            builder.Append(Base62[RandomNumberGenerator.GetInt32(Base62.Length)]);
        return builder.ToString();
    }

    private static string Reverse(string value)
    {
        char[] chars = value.ToCharArray();
        Array.Reverse(chars);
        return new string(chars);
    }

    private static string CsrfToken(string? cookie)
    {
        if (string.IsNullOrWhiteSpace(cookie)) return "";
        foreach (string part in cookie.Split(';'))
        {
            string[] kv = part.Trim().Split('=', 2);
            if (kv.Length == 2 && (kv[0].Trim() == "__csrf" || kv[0].Trim() == "csrf_token"))
                return kv[1].Trim();
        }
        return "";
    }

    public static string Md5HexLower(string value) =>
        Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}
