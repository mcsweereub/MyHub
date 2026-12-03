#if DEBUG
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MyHub.Smart;

namespace MyHub.Diagnostics;

/// <summary>
/// Self-test for the Tuya code against a fake bulb that speaks the device side of protocols 3.3, 3.4 and 3.5.
/// It checks framing, encryption and the session handshake are consistent end to end; it can't prove the
/// reading of Tuya's spec is right (only a real device can).
/// </summary>
static class TuyaTest
{
    const string Key = "0123456789abcdef", Id = "bf0123456789abcdefgh";

    public static void Run(Action<string> log)
    {
        foreach (var ver in new[] { 3.3, 3.4, 3.5 })
        {
            try { log($"Tuya {ver}: {Task.Run(() => Probe(ver)).GetAwaiter().GetResult()}"); }
            catch (Exception ex) { log($"Tuya {ver}: FAIL {ex.GetType().Name}: {ex.Message}"); }
        }
        try
        {
            var json = Encoding.UTF8.GetBytes("{\"ip\":\"192.168.1.50\",\"gwId\":\"" + Id + "\",\"active\":2,\"version\":\"3.3\"}");
            var udpKey = MD5.HashData("yGAdlopoPVldABfn"u8.ToArray());
            var a = TuyaDiscovery.Parse(TuyaFrame.Encode(3.3, udpKey, 0, TuyaFrame.CmdHeartbeat, json, retcode: 0));
            var b = TuyaDiscovery.Parse(TuyaFrame.Encode(3.5, udpKey, 0, TuyaFrame.CmdHeartbeat, json, retcode: 0));
            // Protocol 3.1 broadcasts: plain JSON after the header and return code.
            var c = TuyaDiscovery.Parse(new byte[] { 0, 0, 0x55, 0xAA }.Concat(new byte[16]).Concat(json).Concat(new byte[8]).ToArray());
            log($"Tuya discovery 55AA: {(a is { Ip: "192.168.1.50", Version: 3.3 } ? "pass" : "FAIL " + a)}");
            log($"Tuya discovery 6699: {(b is { Ip: "192.168.1.50" } ? "pass" : "FAIL " + b)}");
            log($"Tuya discovery plain: {(c is { Ip: "192.168.1.50" } ? "pass" : "FAIL " + c)}");
        }
        catch (Exception ex) { log("Tuya discovery: FAIL " + ex.Message); }
        TuyaLocal.TestEndpoint = null;
    }

    static async Task<string> Probe(double ver)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var state = new Dictionary<string, JsonElement>
        {
            ["20"] = JsonSerializer.SerializeToElement(true), ["21"] = JsonSerializer.SerializeToElement("white"),
            ["22"] = JsonSerializer.SerializeToElement(600), ["23"] = JsonSerializer.SerializeToElement(300),
        };
        var device = Task.Run(() => FakeDevice(listener, ver, state, stop.Token));
        TuyaLocal.TestEndpoint = (IPEndPoint)listener.LocalEndpoint;
        try
        {
            var dev = new TuyaDevice(Id, Key, "127.0.0.1", ver);
            var q = await TuyaLocal.QueryAsync(dev);
            if (!q.TryGetValue("22", out var b) || b.GetInt32() != 600) return "FAIL query " + JsonSerializer.Serialize(q);
            var s = await TuyaLocal.SetAsync(dev, new Dictionary<string, object> { ["20"] = false, ["22"] = 250 });
            if (!s.TryGetValue("20", out var on) || on.ValueKind != JsonValueKind.False) return "FAIL set " + JsonSerializer.Serialize(s);
            var q2 = await TuyaLocal.QueryAsync(dev);
            if (q2["22"].GetInt32() != 250) return "FAIL state not kept";
            // Version detection: tries 3.3 first, so a 3.4/3.5 device has to survive a wrong-protocol attempt.
            var det = await TuyaLocal.DetectAsync(Id, Key, "127.0.0.1");
            if (det?.Version != ver) return $"FAIL detect said {det?.Version}";
            return "pass (query, set, detect)";
        }
        finally
        {
            stop.Cancel();
            listener.Stop();
            try { await device; } catch { }
        }
    }

    static async Task FakeDevice(TcpListener listener, double ver, Dictionary<string, JsonElement> state, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await listener.AcceptTcpClientAsync(ct); } catch { return; }
            using (c)
            {
                try { await Serve(c.GetStream(), ver, state, ct); }
                catch (Exception) { } // wrong protocol / closed: drop the connection like a real bulb
            }
        }
    }

    static async Task Serve(NetworkStream s, double ver, Dictionary<string, JsonElement> state, CancellationToken ct)
    {
        byte[] local = Encoding.UTF8.GetBytes(Key), key = local;
        uint seq = 1000;
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        idle.CancelAfter(TimeSpan.FromSeconds(6));

        if (ver >= 3.4)
        {
            var (cmd, nonce) = await TuyaFrame.ReadAsync(s, ver, key, idle.Token);
            if (cmd != TuyaFrame.CmdSessStart || nonce.Length != 16) throw new IOException("expected session start");
            var remote = RandomNumberGenerator.GetBytes(16);
            await s.WriteAsync(TuyaFrame.Encode(ver, key, seq++, TuyaFrame.CmdSessResp, remote.Concat(HMACSHA256.HashData(local, nonce)).ToArray(), retcode: 0), idle.Token);
            var (cmd2, proof) = await TuyaFrame.ReadAsync(s, ver, key, idle.Token);
            if (cmd2 != TuyaFrame.CmdSessFinish || !proof.SequenceEqual(HMACSHA256.HashData(local, remote))) throw new IOException("bad finish");
            var x = nonce.Zip(remote, (a, b) => (byte)(a ^ b)).ToArray();
            if (ver >= 3.5)
            {
                var sk = new byte[16];
                using var g = new AesGcm(local, 16);
                g.Encrypt(nonce.AsSpan(0, 12), x, sk, new byte[16]);
                key = sk;
            }
            else key = TuyaFrame.Ecb(local, x, true, pad: false);
        }

        while (true)
        {
            var (cmd, payload) = await TuyaFrame.ReadAsync(s, ver, key, idle.Token);
            string Reply() => ver >= 3.4
                ? JsonSerializer.Serialize(new { protocol = 4, t = 1, data = new { dps = state } })
                : JsonSerializer.Serialize(new { devId = Id, dps = state });
            if (cmd is TuyaFrame.CmdDpQuery or TuyaFrame.CmdDpQueryNew)
            {
                if (ver < 3.4 && cmd != TuyaFrame.CmdDpQuery || ver >= 3.4 && cmd != TuyaFrame.CmdDpQueryNew) throw new IOException("wrong query command");
                await s.WriteAsync(TuyaFrame.Encode(ver, key, seq++, cmd, Encoding.UTF8.GetBytes(Reply()), retcode: 0), idle.Token);
            }
            else if (cmd is TuyaFrame.CmdControl or TuyaFrame.CmdControlNew)
            {
                using var doc = JsonDocument.Parse(payload);
                var root = doc.RootElement;
                if (ver >= 3.4) root = root.GetProperty("data");
                foreach (var p in root.GetProperty("dps").EnumerateObject()) state[p.Name] = p.Value.Clone();
                await s.WriteAsync(TuyaFrame.Encode(ver, key, seq++, cmd, Array.Empty<byte>(), retcode: 0), idle.Token); // ack
                await s.WriteAsync(TuyaFrame.Encode(ver, key, seq++, TuyaFrame.CmdStatus, Encoding.UTF8.GetBytes(Reply()), retcode: 0), idle.Token);
            }
        }
    }
}
#endif
