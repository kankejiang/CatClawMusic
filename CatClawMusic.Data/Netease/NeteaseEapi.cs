using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CatClawMusic.Core.Abstractions;

namespace CatClawMusic.Data.Netease;

/// <summary>
/// 网易云桌面客户端 eapi 通道（interface.music.163.com）。
/// AES-128-ECB(PKCS7) + MD5 摘要 + 持久化桌面设备指纹；请求和响应都可能是裸密文或 base64。
/// 这是从 Android `NeteaseEapi.kt` 一对一移植的 C# 实现，参数顺序与盐值必须保持一致。
/// </summary>
public sealed class NeteaseEapi : IDisposable
{
    private const string EapiKey = "e82ckenh8dichen8";
    private const string Salt = "-36cd479b6b5-";
    private const string AppVer = "3.1.3.203419";
    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; WOW64) AppleWebKit/537.36 (KHTML, like Gecko) " +
        "Safari/537.36 Chrome/91.0.4472.164 NeteaseMusicDesktop/3.1.3.203419";

    private static readonly string[] Mainboards =
    {
        "MS-iCraft B760M WIFI",
        "ASUS ROG STRIX Z790",
        "MSI MAG B550 TOMAHAWK",
        "ASRock X670E Taichi",
        "GIGABYTE Z790 AORUS ELITE",
    };

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly Lazy<NeteaseDevice> _device;

    public NeteaseEapi(IAppPaths paths, HttpClient? http = null)
    {
        _ownsHttp = http is null;
        _http = http ?? new HttpClient(new HttpClientHandler
        {
            UseCookies = false,
            AllowAutoRedirect = true,
            AutomaticDecompression = System.Net.DecompressionMethods.All,
        })
        {
            Timeout = TimeSpan.FromSeconds(25),
        };

        string file = Path.Combine(paths.DataDirectory, "netease-device.json");
        _device = new Lazy<NeteaseDevice>(() => LoadOrCreate(file));
    }

    public async Task<string?> RequestAsync(
        string path,
        IReadOnlyDictionary<string, object?> parameters,
        bool rawCipherResponse = true,
        string? cookie = null,
        CancellationToken ct = default)
    {
        var response = await RequestWithCookiesAsync(path, parameters, rawCipherResponse, cookie, ct)
            .ConfigureAwait(false);
        return response.Body;
    }

    public async Task<NeteaseEapiResponse> RequestWithCookiesAsync(
        string path,
        IReadOnlyDictionary<string, object?> parameters,
        bool rawCipherResponse = true,
        string? cookie = null,
        CancellationToken ct = default)
    {
        try
        {
            var header = BuildHeader();
            string encrypted = EncryptParams(path, parameters, header);
            using var request = new HttpRequestMessage(
                HttpMethod.Post, "https://interface.music.163.com" + path);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            request.Headers.TryAddWithoutValidation("Referer", "https://music.163.com/");
            request.Headers.TryAddWithoutValidation("Accept", "*/*");
            request.Headers.TryAddWithoutValidation("Cookie", CookieWithIdentity(cookie));
            request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["params"] = encrypted,
            });

            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return new NeteaseEapiResponse(null, Array.Empty<string>());

            var setCookies = response.Headers.TryGetValues("Set-Cookie", out var values)
                ? values.ToList()
                : new List<string>();
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return new NeteaseEapiResponse(DecryptBody(body, rawCipherResponse), setCookies);
        }
        catch (Exception) when (ct.IsCancellationRequested is false)
        {
            return new NeteaseEapiResponse(null, Array.Empty<string>());
        }
    }

    public async Task<string?> SongDetailRawAsync(
        IReadOnlyList<long> songIds,
        string? cookie = null,
        CancellationToken ct = default)
    {
        if (songIds.Count == 0) return null;
        string c = "[" + string.Join(",", songIds.Select(id => "{\"id\":" + id + "}")) + "]";
        return await RequestAsync(
            "/eapi/v3/song/detail",
            new Dictionary<string, object?> { ["c"] = c },
            rawCipherResponse: true,
            cookie,
            ct).ConfigureAwait(false);
    }

    private JsonObject BuildHeader() => new()
    {
        ["clientSign"] = _device.Value.ClientSign,
        ["osver"] = _device.Value.OsVer,
        ["deviceId"] = _device.Value.DeviceId,
        ["os"] = "pc",
        ["appver"] = AppVer,
        ["requestId"] = DateTimeOffset.Now.ToUnixTimeMilliseconds().ToString(),
    };

    private static string EncryptParams(
        string path,
        IReadOnlyDictionary<string, object?> parameters,
        JsonObject header)
    {
        var finalParams = new JsonObject();
        foreach (var (key, value) in parameters)
        {
            switch (value)
            {
                case null:
                    finalParams[key] = null;
                    break;
                case bool b:
                    finalParams[key] = b;
                    break;
                case int i:
                    finalParams[key] = i;
                    break;
                case long l:
                    finalParams[key] = l;
                    break;
                case string s:
                    finalParams[key] = s;
                    break;
                default:
                    finalParams[key] = value.ToString();
                    break;
            }
        }
        finalParams["header"] = header.ToJsonString();
        finalParams["e_r"] = true;

        string encryptPath = path.StartsWith("/eapi/", StringComparison.Ordinal)
            ? "/api/" + path["/eapi/".Length..]
            : path;
        string paramsText = finalParams.ToJsonString();
        string digest = Md5HexLower("nobody" + encryptPath + "use" + paramsText + "md5forencrypt");
        string data = encryptPath + Salt + paramsText + Salt + digest;
        return AesEcbEncryptHex(data);
    }

    private string CookieWithIdentity(string? cookie)
    {
        var fields = ClientIdentityFields();
        if (string.IsNullOrWhiteSpace(cookie))
        {
            fields["NMTID"] = GenerateNmtid();
            return string.Join("; ", fields.Select(kv => kv.Key + "=" + kv.Value));
        }

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in cookie.Split(';'))
        {
            var kv = part.Trim().Split('=', 2);
            if (kv.Length == 2 && kv[0].Length > 0) map[kv[0]] = kv[1];
        }
        foreach (var (key, value) in fields)
            if (!map.ContainsKey(key)) map[key] = value;
        if (!map.ContainsKey("NMTID")) map["NMTID"] = GenerateNmtid();
        return string.Join("; ", map.Select(kv => kv.Key + "=" + kv.Value));
    }

    private Dictionary<string, string> ClientIdentityFields() => new(StringComparer.Ordinal)
    {
        ["os"] = "pc",
        ["deviceId"] = _device.Value.DeviceId,
        ["osver"] = _device.Value.OsVer,
        ["clientSign"] = _device.Value.ClientSign,
        ["channel"] = "netease",
        ["mode"] = _device.Value.Mode,
        ["appver"] = AppVer,
    };

    private static string? DecryptBody(string body, bool rawFirst)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        string? first = rawFirst ? DecryptRaw(body) : DecryptBase64(body);
        string? second = string.IsNullOrWhiteSpace(first)
            ? (rawFirst ? DecryptBase64(body) : DecryptRaw(body))
            : null;
        string? text = first ?? second;
        if (string.IsNullOrWhiteSpace(text)) return null;
        int end = text.LastIndexOf('}');
        return end >= 0 && end < text.Length - 1 ? text[..(end + 1)] : text;
    }

    private static string? DecryptRaw(string cipherHex)
    {
        try
        {
            byte[] input = Convert.FromHexString(cipherHex.Trim());
            using var aes = Aes.Create();
            aes.Key = Encoding.UTF8.GetBytes(EapiKey);
            aes.Mode = CipherMode.ECB;
            aes.Padding = PaddingMode.PKCS7;
            using var decryptor = aes.CreateDecryptor();
            byte[] output = decryptor.TransformFinalBlock(input, 0, input.Length);
            return Encoding.UTF8.GetString(output);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? DecryptBase64(string body)
    {
        try
        {
            byte[] bytes = Convert.FromBase64String(body.Trim());
            using var aes = Aes.Create();
            aes.Key = Encoding.UTF8.GetBytes(EapiKey);
            aes.Mode = CipherMode.ECB;
            aes.Padding = PaddingMode.PKCS7;
            using var decryptor = aes.CreateDecryptor();
            byte[] output = decryptor.TransformFinalBlock(bytes, 0, bytes.Length);
            return Encoding.UTF8.GetString(output);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string AesEcbEncryptHex(string data)
    {
        using var aes = Aes.Create();
        aes.Key = Encoding.UTF8.GetBytes(EapiKey);
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.PKCS7;
        using var encryptor = aes.CreateEncryptor();
        byte[] input = Encoding.UTF8.GetBytes(data);
        byte[] output = encryptor.TransformFinalBlock(input, 0, input.Length);
        return Convert.ToHexString(output);
    }

    private static string Md5HexLower(string text) =>
        Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static string GenerateNmtid() => "00O" + RandomHex(38);

    private static string RandomHex(int length)
    {
        byte[] bytes = RandomNumberGenerator.GetBytes((length + 1) / 2);
        string hex = Convert.ToHexString(bytes).ToLowerInvariant();
        return hex[..length];
    }

    private static string RandomUpper(int length)
    {
        const string chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        var builder = new StringBuilder(length);
        for (int i = 0; i < length; i++)
            builder.Append(chars[RandomNumberGenerator.GetInt32(chars.Length)]);
        return builder.ToString();
    }

    private static string RandomMac()
    {
        var parts = new string[6];
        for (int i = 0; i < parts.Length; i++)
            parts[i] = RandomNumberGenerator.GetInt32(256).ToString("X2");
        return string.Join(":", parts);
    }

    private static NeteaseDevice LoadOrCreate(string file)
    {
        try
        {
            if (File.Exists(file))
            {
                var loaded = JsonSerializer.Deserialize<NeteaseDevice>(File.ReadAllText(file));
                if (loaded is { DeviceId.Length: > 0, ClientSign.Length: > 0, OsVer.Length: > 0, Mode.Length: > 0 })
                    return loaded;
            }
        }
        catch (Exception)
        {
            // 设备指纹文件损坏时重新生成，不影响在线音乐启动。
        }

        var device = new NeteaseDevice(
            RandomHex(32),
            $"{RandomMac()}@@@{RandomUpper(8)}@@@@@@{RandomHex(64)}",
            $"Microsoft-Windows-10--build-{RandomNumberGenerator.GetInt32(20000, 30000)}-64bit",
            Mainboards[RandomNumberGenerator.GetInt32(Mainboards.Length)]);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, JsonSerializer.Serialize(device));
        }
        catch (Exception)
        {
            // 无法落盘时仍用本次生成的指纹，只是下次启动会换设备。
        }
        return device;
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}

public sealed record NeteaseEapiResponse(string? Body, IReadOnlyList<string> SetCookies);

internal sealed record NeteaseDevice(
    string DeviceId,
    string ClientSign,
    string OsVer,
    string Mode);
