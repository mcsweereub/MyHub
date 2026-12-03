using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MyHub.Smart;

// Tuya is the platform behind Calex, Smart Life and many other smart-home brands. MyHub uses the Tuya cloud
// once, at setup, to learn each device's local key; after that it talks to the devices directly over the
// home network (TCP port 6668), so control is fast and keeps working without the internet.

/// <summary>A Tuya device on the local network.</summary>
public sealed record TuyaDevice(string Id, string LocalKey, string Ip, double Version);

/// <summary>Direct control of Tuya devices over the LAN, protocol versions 3.3, 3.4 and 3.5.</summary>
public static class TuyaLocal
{
    public const int Port = 6668;

#if DEBUG
    /// <summary>Self-test only: send everything to a fake device here instead.</summary>
    internal static IPEndPoint? TestEndpoint;
#endif

    /// <summary>Reads every data point (dps) the device reports.</summary>
    public static async Task<Dictionary<string, JsonElement>> QueryAsync(TuyaDevice d, CancellationToken ct = default)
    {
        await using var s = await TuyaSession.OpenAsync(d, ct);
        return await s.QueryAsync(ct);
    }

    /// <summary>Sets data points (e.g. "20" = true to switch a bulb on); returns what the device reported back.</summary>
    public static async Task<Dictionary<string, JsonElement>> SetAsync(TuyaDevice d, IReadOnlyDictionary<string, object> dps, CancellationToken ct = default)
    {
        await using var s = await TuyaSession.OpenAsync(d, ct);
        return await s.SetAsync(dps, ct);
    }

    /// <summary>Works out which protocol version a device speaks by trying each in turn.</summary>
    public static async Task<(double Version, Dictionary<string, JsonElement> Dps)?> DetectAsync(string id, string key, string ip, CancellationToken ct = default)
    {
        foreach (var v in new[] { 3.3, 3.4, 3.5 })
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(4));
                var dps = await QueryAsync(new TuyaDevice(id, key, ip, v), cts.Token);
                if (dps.Count > 0) return (v, dps);
            }
            catch (Exception) when (!ct.IsCancellationRequested) { }
        }
        return null;
    }
}

/// <summary>One TCP connection to a device: session-key handshake (3.4+), then requests.</summary>
sealed class TuyaSession : IAsyncDisposable
{
    readonly TuyaDevice _d;
    readonly TcpClient _tcp = new();
    readonly byte[] _localKey;
    NetworkStream _s = null!;
    byte[] _key;
    uint _seq = 1;

    bool New => _d.Version >= 3.4;

    TuyaSession(TuyaDevice d)
    {
        _d = d;
        _localKey = Encoding.UTF8.GetBytes(d.LocalKey);
        if (_localKey.Length != 16) throw new ArgumentException("A Tuya local key is 16 characters.");
        _key = _localKey;
    }

    public static async Task<TuyaSession> OpenAsync(TuyaDevice d, CancellationToken ct)
    {
        var s = new TuyaSession(d);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(4));
            var ep = new IPEndPoint(IPAddress.Parse(d.Ip), TuyaLocal.Port);
#if DEBUG
            ep = TuyaLocal.TestEndpoint ?? ep;
#endif
            await s._tcp.ConnectAsync(ep, cts.Token);
            s._s = s._tcp.GetStream();
            if (s.New) await s.NegotiateAsync(cts.Token);
            return s;
        }
        catch
        {
            await s.DisposeAsync();
            throw;
        }
    }

    /// <summary>3.4/3.5: swap random nonces, each side proving it has the local key; both derive a session key.</summary>
    async Task NegotiateAsync(CancellationToken ct)
    {
        var local = RandomNumberGenerator.GetBytes(16);
        await SendAsync(TuyaFrame.CmdSessStart, local, ct);
        var (cmd, payload) = await TuyaFrame.ReadAsync(_s, _d.Version, _key, ct);
        if (cmd != TuyaFrame.CmdSessResp || payload.Length < 48) throw new IOException("The device didn't accept the connection.");
        var remote = payload[..16];
        if (!CryptographicOperations.FixedTimeEquals(payload.AsSpan(16, 32), HMACSHA256.HashData(_localKey, local)))
            throw new IOException("The device's local key doesn't match.");
        await SendAsync(TuyaFrame.CmdSessFinish, HMACSHA256.HashData(_localKey, remote), ct);

        var x = new byte[16];
        for (int i = 0; i < 16; i++) x[i] = (byte)(local[i] ^ remote[i]);
        if (_d.Version >= 3.5)
        {
            var c = new byte[16];
            using var g = new AesGcm(_localKey, 16);
            g.Encrypt(local.AsSpan(0, 12), x, c, new byte[16]);
            _key = c;
        }
        else _key = TuyaFrame.Ecb(_localKey, x, encrypt: true, pad: false);
    }

    public async Task<Dictionary<string, JsonElement>> QueryAsync(CancellationToken ct)
    {
        string id = _d.Id;
        if (New) await SendJsonAsync(TuyaFrame.CmdDpQueryNew, "{}", ct);
        else await SendJsonAsync(TuyaFrame.CmdDpQuery, JsonSerializer.Serialize(new { gwId = id, devId = id, uid = id, t = Now().ToString(CultureInfo.InvariantCulture) }), ct);
        var (dps, unvalid) = await CollectAsync(TimeSpan.FromSeconds(3), ct);
        if (dps.Count == 0 && unvalid && !New)
        {
            // Some 3.3 devices ("device22") only answer a query sent as a control message asking for null values.
            var ask = new Dictionary<string, object?> { ["1"] = null, ["20"] = null, ["21"] = null, ["22"] = null, ["23"] = null, ["24"] = null };
            await SendJsonAsync(TuyaFrame.CmdControlNew, JsonSerializer.Serialize(new { devId = id, uid = id, t = Now().ToString(CultureInfo.InvariantCulture), dps = ask }), ct);
            (dps, _) = await CollectAsync(TimeSpan.FromSeconds(3), ct);
        }
        return dps;
    }

    public async Task<Dictionary<string, JsonElement>> SetAsync(IReadOnlyDictionary<string, object> dps, CancellationToken ct)
    {
        if (New) await SendJsonAsync(TuyaFrame.CmdControlNew, JsonSerializer.Serialize(new { protocol = 5, t = Now(), data = new { dps } }), ct);
        else await SendJsonAsync(TuyaFrame.CmdControl, JsonSerializer.Serialize(new { devId = _d.Id, uid = _d.Id, t = Now().ToString(CultureInfo.InvariantCulture), dps }), ct);
        // The device acknowledges, then reports the new values in a status message.
        return (await CollectAsync(TimeSpan.FromMilliseconds(1500), ct)).Dps;
    }

    /// <summary>Reads replies until one carries data points, or the time is up.</summary>
    async Task<(Dictionary<string, JsonElement> Dps, bool Unvalid)> CollectAsync(TimeSpan wait, CancellationToken ct)
    {
        var dps = new Dictionary<string, JsonElement>();
        bool unvalid = false;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(wait);
        try
        {
            while (true)
            {
                var (_, payload) = await TuyaFrame.ReadAsync(_s, _d.Version, _key, cts.Token);
                if (payload.Length == 0) continue;
                var text = Encoding.UTF8.GetString(payload);
                if (text.Contains("data unvalid", StringComparison.OrdinalIgnoreCase)) { unvalid = true; break; }
                int brace = text.IndexOf('{'), end = text.LastIndexOf('}');
                if (brace < 0 || end < brace) continue;
                using var doc = JsonDocument.Parse(text[brace..(end + 1)]);
                var root = doc.RootElement;
                if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object) root = data;
                if (!root.TryGetProperty("dps", out var d) || d.ValueKind != JsonValueKind.Object) continue;
                foreach (var p in d.EnumerateObject()) dps[p.Name] = p.Value.Clone();
                if (dps.Count > 0) break;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { } // waited long enough
        catch (EndOfStreamException) { }
        return (dps, unvalid);
    }

    Task SendJsonAsync(uint cmd, string json, CancellationToken ct) => SendAsync(cmd, Encoding.UTF8.GetBytes(json), ct);

    async Task SendAsync(uint cmd, byte[] payload, CancellationToken ct) =>
        await _s.WriteAsync(TuyaFrame.Encode(_d.Version, _key, _seq++, cmd, payload), ct);

    static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    public ValueTask DisposeAsync()
    {
        _tcp.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>Tuya's message framing and encryption.</summary>
static class TuyaFrame
{
    public const uint Prefix55 = 0x000055AA, Suffix55 = 0x0000AA55, Prefix66 = 0x00006699, Suffix66 = 0x00009966;
    public const uint CmdSessStart = 3, CmdSessResp = 4, CmdSessFinish = 5, CmdControl = 7, CmdStatus = 8, CmdHeartbeat = 9,
        CmdDpQuery = 10, CmdControlNew = 13, CmdDpQueryNew = 16;

    // Messages that don't carry the "3.x" version header.
    static readonly HashSet<uint> NoHeader = new() { CmdDpQuery, CmdDpQueryNew, 18, CmdHeartbeat, CmdSessStart, CmdSessResp, CmdSessFinish, 0x40 };

    const int MaxFrame = 64 * 1024;

    public static byte[] Encode(double ver, byte[] key, uint seq, uint cmd, byte[] payload, uint? retcode = null)
    {
        byte[] verHdr = NoHeader.Contains(cmd) ? [] : VersionHeader(ver);
        byte[] rc = retcode is { } r ? Be(r) : [];

        if (ver >= 3.5)
        {
            // 0x6699 frame, AES-GCM: header | iv | ciphertext | tag | suffix. The header (after the prefix) is the AAD.
            var plain = Concat(rc, verHdr, payload);
            var header = new byte[18];
            W32(header, 0, Prefix66);
            W32(header, 6, seq);
            W32(header, 10, cmd);
            W32(header, 14, (uint)(12 + plain.Length + 16));
            var iv = RandomNumberGenerator.GetBytes(12);
            var c = new byte[plain.Length];
            var tag = new byte[16];
            using (var g = new AesGcm(key, 16)) g.Encrypt(iv, plain, c, tag, header.AsSpan(4));
            return Concat(header, iv, c, tag, Be(Suffix66));
        }

        // 0x55AA frame, AES-ECB. 3.4 puts the version header inside the encryption and signs with HMAC;
        // 3.3 puts it outside and ends with a CRC32.
        byte[] body = ver >= 3.4 ? Ecb(key, Concat(verHdr, payload), true) : Concat(verHdr, Ecb(key, payload, true));
        var content = Concat(rc, body);
        int check = ver >= 3.4 ? 32 : 4;
        var head = new byte[16];
        W32(head, 0, Prefix55);
        W32(head, 4, seq);
        W32(head, 8, cmd);
        W32(head, 12, (uint)(content.Length + check + 4));
        var signed = Concat(head, content);
        byte[] sum = ver >= 3.4 ? HMACSHA256.HashData(key, signed) : Be(Crc32(signed));
        return Concat(signed, sum, Be(Suffix55));
    }

    /// <summary>Reads one frame and returns its command and decrypted payload (version header and return code removed).</summary>
    public static async Task<(uint Cmd, byte[] Payload)> ReadAsync(Stream s, double ver, byte[] key, CancellationToken ct)
    {
        var pre = await Read(s, 4, ct);
        uint prefix = R32(pre, 0);
        if (prefix == Prefix66)
        {
            var header = Concat(pre, await Read(s, 14, ct));
            uint cmd = R32(header, 10), len = R32(header, 14);
            if (len < 28 || len > MaxFrame) throw new IOException("Bad message from the device.");
            var body = await Read(s, (int)len + 4, ct); // + suffix
            int n = (int)len - 28;
            var plain = new byte[n];
            using (var g = new AesGcm(key, 16)) g.Decrypt(body.AsSpan(0, 12), body.AsSpan(12, n), body.AsSpan(12 + n, 16), plain, header.AsSpan(4));
            return (cmd, StripVersion(StripRetcode(plain)));
        }
        if (prefix != Prefix55) throw new IOException("Not a Tuya message.");

        var h = await Read(s, 12, ct);
        uint cmd55 = R32(h, 4), len55 = R32(h, 8);
        if (len55 < 8 || len55 > MaxFrame) throw new IOException("Bad message from the device.");
        var rest = await Read(s, (int)len55, ct);
        int tail = ver >= 3.4 ? 36 : 8; // HMAC or CRC, plus suffix
        if (rest.Length <= tail) return (cmd55, []);
        var data = StripRetcode(rest[..^tail]);
        if (data.Length == 0) return (cmd55, []);
        if (ver >= 3.4) return (cmd55, StripVersion(Ecb(key, data, false)));
        data = StripVersion(data);
        if (data.Length == 0 || data[0] == '{' || data.Length % 16 != 0) return (cmd55, data);
        return (cmd55, Ecb(key, data, false));
    }

    static async Task<byte[]> Read(Stream s, int n, CancellationToken ct)
    {
        var b = new byte[n];
        await s.ReadExactlyAsync(b, ct);
        return b;
    }

    /// <summary>Replies from devices usually start with a 4-byte return code (0 = OK).</summary>
    static byte[] StripRetcode(byte[] b) => b.Length >= 4 && (R32(b, 0) & 0xFFFFFF00) == 0 ? b[4..] : b;

    static byte[] StripVersion(byte[] b) => b.Length >= 15 && b[0] == '3' && b[1] == '.' ? b[15..] : b;

    static byte[] VersionHeader(double ver)
    {
        var h = new byte[15];
        Encoding.ASCII.GetBytes(ver.ToString("0.0", CultureInfo.InvariantCulture)).CopyTo(h, 0);
        return h;
    }

    public static byte[] Ecb(byte[] key, byte[] data, bool encrypt, bool pad = true)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        var mode = pad ? PaddingMode.PKCS7 : PaddingMode.None;
        return encrypt ? aes.EncryptEcb(data, mode) : aes.DecryptEcb(data, mode);
    }

    static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    public static uint Crc32(byte[] data)
    {
        uint c = 0xFFFFFFFF;
        foreach (var b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFF;
    }

    public static uint R32(byte[] b, int at) => BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(at, 4));
    static void W32(byte[] b, int at, uint v) => BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(at, 4), v);
    static byte[] Be(uint v) { var b = new byte[4]; W32(b, 0, v); return b; }
    static byte[] Concat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
}

/// <summary>Finds Tuya devices on the network from the broadcasts they send every few seconds (UDP 6666, 6667, 7000).</summary>
public static class TuyaDiscovery
{
    public sealed record Found(string Id, string Ip, double Version);

    // Fixed key Tuya devices use for their broadcasts (published in Tuya's SDKs; not a secret).
    static readonly byte[] UdpKey = MD5.HashData("yGAdlopoPVldABfn"u8.ToArray());

    public static async Task<Dictionary<string, Found>> ListenAsync(TimeSpan duration, CancellationToken ct = default)
    {
        var found = new ConcurrentDictionary<string, Found>();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(duration);
        await Task.WhenAll(new[] { 6666, 6667, 7000 }.Select(p => ListenOn(p, found, cts.Token)));
        return new Dictionary<string, Found>(found);
    }

    static async Task ListenOn(int port, ConcurrentDictionary<string, Found> found, CancellationToken ct)
    {
        UdpClient? u = null;
        try
        {
            u = new UdpClient();
            u.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            u.Client.Bind(new IPEndPoint(IPAddress.Any, port));
            while (!ct.IsCancellationRequested)
            {
                var r = await u.ReceiveAsync(ct);
                if (Parse(r.Buffer) is { } f)
                    found[f.Id] = string.IsNullOrEmpty(f.Ip) ? f with { Ip = r.RemoteEndPoint.Address.ToString() } : f;
            }
        }
        catch (OperationCanceledException) { }
        catch (SocketException) { } // port in use, or blocked
        finally { u?.Dispose(); }
    }

    internal static Found? Parse(byte[] b)
    {
        try
        {
            if (b.Length < 28) return null;
            byte[]? json = null;
            uint prefix = TuyaFrame.R32(b, 0);
            if (prefix == TuyaFrame.Prefix55)
            {
                foreach (int off in new[] { 20, 16 })
                {
                    if (b.Length - 8 <= off) continue;
                    var p = b[off..^8];
                    if (p[0] == '{') { json = p; break; }
                    if (p.Length % 16 != 0) continue;
                    try { json = TuyaFrame.Ecb(UdpKey, p, false); break; } catch (CryptographicException) { }
                }
            }
            else if (prefix == TuyaFrame.Prefix66 && b.Length >= 50)
            {
                int len = (int)TuyaFrame.R32(b, 14), n = len - 28;
                if (n <= 0 || 18 + len > b.Length) return null;
                json = new byte[n];
                using var g = new AesGcm(UdpKey, 16);
                g.Decrypt(b.AsSpan(18, 12), b.AsSpan(30, n), b.AsSpan(30 + n, 16), json, b.AsSpan(4, 14));
            }
            if (json == null) return null;
            var text = Encoding.UTF8.GetString(json);
            int brace = text.IndexOf('{'), end = text.LastIndexOf('}');
            if (brace < 0 || end < brace) return null;
            using var doc = JsonDocument.Parse(text[brace..(end + 1)]);
            var root = doc.RootElement;
            var id = root.TryGetProperty("gwId", out var g1) ? g1.GetString() : root.TryGetProperty("devId", out var g2) ? g2.GetString() : null;
            if (string.IsNullOrEmpty(id)) return null;
            var ip = root.TryGetProperty("ip", out var ipEl) ? ipEl.GetString() ?? "" : "";
            double ver = root.TryGetProperty("version", out var v) && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var dv) ? dv : 0;
            return new Found(id, ip, ver);
        }
        catch (Exception) { return null; }
    }
}

public sealed class TuyaCloudException(string message) : Exception(message);

/// <summary>
/// The Tuya cloud, used only at setup: lists the devices linked to the user's Tuya project, with the local keys
/// needed to control them on the LAN. Signed with the project's Access ID and Secret.
/// </summary>
public static class TuyaCloud
{
    public sealed record Device(string Id, string Name, string LocalKey, string Category, string Product, bool Online);

    // Tuya's data centres; a project lives in one of them, so try each.
    static readonly string[] Hosts =
    {
        "openapi.tuyaeu.com", "openapi.tuyaus.com", "openapi-weaz.tuyaeu.com", "openapi-ueaz.tuyaus.com",
        "openapi-sg.iotbing.com", "openapi.tuyain.com", "openapi.tuyacn.com",
    };

    // A data centre that doesn't hold the project answers "suspended" (or "invalid client"): expected while
    // searching, so those only explain the failure if every data centre says it.
    static bool IsWrongDataCentre(string msg) =>
        msg.Contains("suspended", StringComparison.OrdinalIgnoreCase) || msg.Contains("doesn't recognise", StringComparison.OrdinalIgnoreCase);

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 4 * 1024 * 1024 };

    public static async Task<List<Device>> GetDevicesAsync(string accessId, string secret, CancellationToken ct = default)
    {
        string? tokenError = null, listError = null;
        bool signedIn = false;
        foreach (var host in Hosts)
        {
            string token;
            try
            {
                var r = await CallAsync(host, "/v1.0/token?grant_type=1", accessId, secret, null, ct);
                token = r.GetProperty("access_token").GetString() ?? throw new TuyaCloudException("No token.");
                signedIn = true;
            }
            catch (TuyaCloudException ex)
            {
                if (tokenError == null || IsWrongDataCentre(tokenError) && !IsWrongDataCentre(ex.Message)) tokenError = ex.Message;
                continue;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { continue; }

            try
            {
                var list = await ListAsync(host, accessId, secret, token, ct);
                if (list.Count > 0) return list;
            }
            catch (TuyaCloudException ex)
            {
                if (listError == null || IsWrongDataCentre(listError) && !IsWrongDataCentre(ex.Message)) listError = ex.Message;
            }
        }
        if (listError != null && !IsWrongDataCentre(listError)) throw new TuyaCloudException(listError);
        if (listError != null || tokenError != null && IsWrongDataCentre(tokenError))
            throw new TuyaCloudException(
                "Tuya says the data centre is suspended for this project. This often happens with the Western Europe and Eastern " +
                "America data centres. In the Tuya platform open your project, and on its Overview page edit Data Center and add " +
                "Central Europe (European Smart Life accounts live there) — adding Western America too does no harm. Then run setup again. " +
                "If it still says this, check IoT Core is active: Cloud → Cloud Services → IoT Core → free trial.");
        if (signedIn) throw new TuyaCloudException("Signed in to Tuya, but no devices are linked to this project yet. In your Tuya project, open Devices → Link App Account, and scan the QR code with the Smart Life app.");
        throw new TuyaCloudException(tokenError ?? "Couldn't reach Tuya. Check your internet connection.");
    }

    static async Task<List<Device>> ListAsync(string host, string id, string secret, string token, CancellationToken ct)
    {
        var all = new List<Device>();
        try
        {
            // Devices of the Smart Life accounts linked to the project.
            string? last = null;
            for (int page = 0; page < 20; page++)
            {
                var path = "/v1.0/iot-01/associated-users/devices?" + (last != null ? $"last_row_key={Uri.EscapeDataString(last)}&" : "") + "size=100";
                var r = await CallAsync(host, path, id, secret, token, ct);
                if (r.TryGetProperty("devices", out var devs)) all.AddRange(devs.EnumerateArray().Select(Read));
                if (!(r.TryGetProperty("has_more", out var more) && more.ValueKind == JsonValueKind.True)) break;
                last = r.TryGetProperty("last_row_key", out var lr) ? lr.GetString() : null;
                if (last == null) break;
            }
            return all;
        }
        catch (TuyaCloudException)
        {
            // Older/newer projects may only have the device-management API.
            var r = await CallAsync(host, "/v2.0/cloud/thing/device?page_size=20", id, secret, token, ct);
            var arr = r.ValueKind == JsonValueKind.Array ? r : r.TryGetProperty("list", out var l) ? l : default;
            if (arr.ValueKind == JsonValueKind.Array) all.AddRange(arr.EnumerateArray().Select(Read));
            return all;
        }
    }

    static Device Read(JsonElement d)
    {
        string S(params string[] names)
        {
            foreach (var n in names)
                if (d.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String) return v.GetString() ?? "";
            return "";
        }
        bool online = (d.TryGetProperty("online", out var o) || d.TryGetProperty("isOnline", out o)) && o.ValueKind == JsonValueKind.True;
        return new Device(S("id"), S("name", "customName"), S("local_key", "localKey"), S("category"), S("product_name", "productName"), online);
    }

    static async Task<JsonElement> CallAsync(string host, string path, string id, string secret, string? token, CancellationToken ct)
    {
        string t = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        string toSign = "GET\n" + Convert.ToHexStringLower(SHA256.HashData(Array.Empty<byte>())) + "\n\n" + path;
        string sign = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(id + (token ?? "") + t + toSign)));
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://" + host + path);
        req.Headers.TryAddWithoutValidation("client_id", id);
        req.Headers.TryAddWithoutValidation("sign", sign);
        req.Headers.TryAddWithoutValidation("t", t);
        req.Headers.TryAddWithoutValidation("sign_method", "HMAC-SHA256");
        if (token != null) req.Headers.TryAddWithoutValidation("access_token", token);
        using var resp = await Http.SendAsync(req, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        JsonElement root;
        try { root = JsonDocument.Parse(text).RootElement.Clone(); }
        catch (JsonException) { throw new TuyaCloudException($"Tuya sent an unexpected reply ({(int)resp.StatusCode})."); }
        if (root.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.True && root.TryGetProperty("result", out var result))
            return result.Clone();
        throw new TuyaCloudException(Explain(root));
    }

    static string Explain(JsonElement r)
    {
        var code = r.TryGetProperty("code", out var c) ? c.ToString() : "";
        var msg = r.TryGetProperty("msg", out var m) ? m.GetString() ?? "" : "";
        return code switch
        {
            "1004" => "Tuya says the Access Secret is wrong (sign invalid). Copy it again from the project's Overview page.",
            "1005" or "2009" => "Tuya doesn't recognise that Access ID in this region.",
            "1106" or "28841105" or "28841106" => "The Tuya project isn't allowed to read devices yet. In the project, open Service API and make sure \"IoT Core\" is authorised.",
            "28841002" => "The Tuya project's free trial has expired. Renew the IoT Core trial in the Tuya platform (Cloud → Cloud Services).",
            _ => $"Tuya said: {msg} ({code})",
        };
    }
}
