using System.IO;
using System.Net;
using System.Text;

namespace DalamudMcp.Mcp;

/// <summary>
/// HttpListener による Streamable HTTP トランスポート。
///
/// 127.0.0.1 のみに bind する。非管理者権限だと URL 予約が無くて bind に失敗することがあるため、
/// 失敗は例外にせず <see cref="LastError"/> に残して false を返す
/// （その場合は TcpListener 実装へ差し替える。この層だけを置き換えれば済むように分けてある）。
///
/// 受信は専用スレッド 1 本。各リクエストの処理はスレッドプールに投げる。
/// ゲームスレッド待ちで詰まるので、受信ループを塞いではいけない。
/// </summary>
public sealed class HttpListenerTransport(int port, Func<McpHttpRequest, Task<McpHttpResponse>> handler) : IDisposable
{
    private HttpListener? listener;
    private Thread? thread;
    private volatile bool stopping;

    public int Port { get; } = port;

    public string Endpoint => $"http://127.0.0.1:{Port}/mcp";

    public bool IsRunning => listener?.IsListening == true;

    /// <summary>直近の起動失敗の内容。UI で表示する。</summary>
    public string? LastError { get; private set; }

    /// <summary>処理したリクエストの累計。</summary>
    public int RequestCount { get; private set; }

    public bool Start()
    {
        if (IsRunning)
        {
            return true;
        }

        stopping = false;
        LastError = null;

        var candidate = new HttpListener { Prefixes = { $"http://127.0.0.1:{Port}/" } };

        try
        {
            candidate.Start();
        }
        catch (HttpListenerException ex)
        {
            // 5 = ERROR_ACCESS_DENIED（URL 予約が無い）、183 = 既に使われている
            LastError = ex.ErrorCode == 5
                ? $"Access denied while binding port {Port}. A URL reservation may be required: "
                + $"netsh http add urlacl url=http://127.0.0.1:{Port}/ user=%USERNAME%"
                : $"Could not bind port {Port}: {ex.Message} (code {ex.ErrorCode})";

            Log.Error(LastError);
            candidate.Close();
            return false;
        }
        catch (Exception ex)
        {
            LastError = $"Could not start the listener: {ex.Message}";
            Log.Error(LastError);
            candidate.Close();
            return false;
        }

        listener = candidate;

        thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "DalamudMcp.Http",
        };
        thread.Start();

        Log.Info($"Listening on {Endpoint}");
        return true;
    }

    public void Stop()
    {
        stopping = true;

        var current = listener;
        listener = null;

        if (current is not null)
        {
            try
            {
                current.Stop();
                current.Close();
            }
            catch (Exception ex)
            {
                Log.Warning($"Error while stopping the listener: {ex.Message}");
            }
        }

        thread = null;
    }

    private void Loop()
    {
        var current = listener;

        while (!stopping && current is not null && current.IsListening)
        {
            HttpListenerContext context;

            try
            {
                context = current.GetContext();
            }
            catch (HttpListenerException)
            {
                // Stop() で叩き起こされた
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (InvalidOperationException)
            {
                break;
            }

            RequestCount++;
            _ = Task.Run(() => ProcessAsync(context));
        }
    }

    private async Task ProcessAsync(HttpListenerContext context)
    {
        try
        {
            var request = await ReadRequestAsync(context.Request).ConfigureAwait(false);
            var response = await handler(request).ConfigureAwait(false);
            await WriteResponseAsync(context.Response, response).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Error($"Unhandled error while serving a request: {ex}");

            try
            {
                await WriteResponseAsync(context.Response, McpHttpResponse.Text(500, "Internal error"))
                    .ConfigureAwait(false);
            }
            catch (Exception inner)
            {
                Log.Debug($"Could not write the error response: {inner.Message}");
            }
        }
    }

    private static async Task<McpHttpRequest> ReadRequestAsync(HttpListenerRequest request)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var key in request.Headers.AllKeys)
        {
            if (key is not null)
            {
                headers[key] = request.Headers[key] ?? "";
            }
        }

        string body;

        using (var reader = new StreamReader(request.InputStream, request.ContentEncoding ?? Encoding.UTF8))
        {
            body = await reader.ReadToEndAsync().ConfigureAwait(false);
        }

        return new McpHttpRequest(
            request.HttpMethod,
            request.Url?.AbsolutePath ?? "/",
            headers,
            body);
    }

    private static async Task WriteResponseAsync(HttpListenerResponse response, McpHttpResponse payload)
    {
        var bytes = Encoding.UTF8.GetBytes(payload.Body);

        response.StatusCode = payload.StatusCode;
        response.ContentType = payload.ContentType;
        response.ContentLength64 = bytes.Length;

        await response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        response.Close();
    }

    public void Dispose() => Stop();
}
