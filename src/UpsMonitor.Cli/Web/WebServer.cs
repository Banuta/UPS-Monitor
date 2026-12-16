using System.Net;
using System.Text;
using System.Text.Json;
using UpsMonitor.Core.Engine;
using UpsMonitor.Core.Model;

namespace UpsMonitor.Cli.Web;

/// <summary>
/// The window of UPS Monitor on Linux: a page served by the service itself, on this computer only (127.0.0.1).
/// Opened from the applications menu ("UPS Monitor") or with "upsmonitor gui".
/// Requests that change something (UPS command, cancel shutdown) must carry the X-UPS-Monitor header and a local
/// Host: a web site open in the same browser can neither send them (cross-origin custom header) nor reach them by DNS
/// rebinding.
/// </summary>
internal sealed class WebServer(MonitorEngine engine)
{
    public const int DefaultPort = 8484;
    public static string Url => $"http://127.0.0.1:{Port}/";

    public static int Port =>
        int.TryParse(Environment.GetEnvironmentVariable("UPSMONITOR_PORT"), out var p) && p is > 0 and < 65536 ? p : DefaultPort;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public async Task RunAsync(CancellationToken ct)
    {
        using var listener = new HttpListener();
        listener.Prefixes.Add(Url);
        try
        {
            listener.Start();
        }
        catch (Exception ex) when (ex is HttpListenerException or System.Net.Sockets.SocketException or InvalidOperationException)
        {
            Console.WriteLine($"Interfața grafică nu poate porni pe {Url}: {ex.Message}");
            return;
        }
        Console.WriteLine($"Interfața grafică: {Url}");
        using var reg = ct.Register(() => { try { listener.Stop(); } catch { } });
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync().ConfigureAwait(false); }
            catch (Exception) when (ct.IsCancellationRequested) { break; }
            catch (HttpListenerException) { continue; }
            _ = Task.Run(() => HandleAsync(ctx, ct), CancellationToken.None);
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        try
        {
            res.Headers["Cache-Control"] = "no-store";
            res.Headers["X-Content-Type-Options"] = "nosniff";
            res.Headers["X-Frame-Options"] = "DENY";
            var host = (req.UserHostName ?? "").Split(':')[0];
            if (host is not ("127.0.0.1" or "localhost"))
            {
                await Send(res, 403, "text/plain", "Forbidden");
                return;
            }
            var path = req.Url?.AbsolutePath ?? "/";
            switch (req.HttpMethod, path)
            {
                case ("GET", "/" or "/index.html"):
                    await Send(res, 200, "text/html; charset=utf-8", Resource("index.html"));
                    break;
                case ("GET", "/logo.png"):
                    await Send(res, 200, "image/png", Resource("logo-ted.png"));
                    break;
                case ("GET", "/api/state"):
                    var view = Presenter.Build(engine.Snapshot, engine.RecentEvents(100));
                    await Send(res, 200, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(view, Json));
                    break;
                case ("POST", "/api/cancel-shutdown") when Trusted(req):
                    engine.CancelShutdown();
                    await SendJson(res, new UpsCommandResult(true, "Oprirea PC-ului a fost anulată (până la revenirea curentului)."));
                    break;
                case ("POST", "/api/command") when Trusted(req):
                    var body = await JsonSerializer.DeserializeAsync<CommandRequest>(req.InputStream, Json, ct);
                    if (body?.UpsId is null || !Enum.TryParse<UpsCommand>(body.Command, out var command))
                    {
                        await SendJson(res, new UpsCommandResult(false, "Cerere incompletă."), 400);
                        break;
                    }
                    UpsCommandResult result;
                    try { result = await engine.ExecuteCommandAsync(body.UpsId, command, ct); }
                    catch (Exception ex) when (ex is not OperationCanceledException) { result = new UpsCommandResult(false, ex.Message); }
                    await SendJson(res, result);
                    break;
                case ("POST", _):
                    await Send(res, 403, "text/plain", "Forbidden");
                    break;
                default:
                    await Send(res, 404, "text/plain", "Not found");
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or HttpListenerException or ObjectDisposedException or JsonException or OperationCanceledException)
        {
            try { res.Abort(); } catch { }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Interfața grafică: eroare la {req.HttpMethod} {req.Url?.AbsolutePath}: {ex}");
            try { await Send(res, 500, "text/plain; charset=utf-8", "Eroare internă: " + ex.Message); } catch { }
        }
        finally
        {
            try { res.Close(); } catch { }
        }
    }

    private static bool Trusted(HttpListenerRequest req) =>
        req.Headers["X-UPS-Monitor"] == "1" && (req.ContentType ?? "").StartsWith("application/json", StringComparison.OrdinalIgnoreCase);

    private sealed record CommandRequest(string? UpsId, string? Command);

    private static Task SendJson(HttpListenerResponse res, UpsCommandResult r, int status = 200) =>
        Send(res, status, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(r, Json));

    private static Task Send(HttpListenerResponse res, int status, string type, string text) =>
        Send(res, status, type, Encoding.UTF8.GetBytes(text));

    private static async Task Send(HttpListenerResponse res, int status, string type, byte[] body)
    {
        res.StatusCode = status;
        res.ContentType = type;
        res.ContentLength64 = body.Length;
        await res.OutputStream.WriteAsync(body);
    }

    private static readonly Dictionary<string, byte[]> Cache = new();

    private static byte[] Resource(string name)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(name, out var b)) return b;
            using var s = typeof(WebServer).Assembly.GetManifestResourceStream("UpsMonitor.Cli.Web." + name)
                          ?? throw new FileNotFoundException(name);
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return Cache[name] = ms.ToArray();
        }
    }
}
