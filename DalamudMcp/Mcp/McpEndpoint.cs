using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DalamudMcp.Game;

namespace DalamudMcp.Mcp;

/// <summary>
/// MCP エンドポイント本体。HTTP レベルの検証と JSON-RPC のディスパッチ。
///
/// dual-era サーバとして動く。
///   modern (2026-07-28) … params._meta にバージョンを載せるステートレス方式。
///                         ヘッダと本文の一致検証、resultType、server/discover が要求される。
///   legacy (2025-11-25 以前) … initialize でセッションを張る方式。
/// どちらで話しかけられたかはリクエスト単位で判定する。
/// </summary>
public sealed class McpEndpoint(ToolRegistry registry, ResourceRegistry resources)
{
    private const int MaxBodyBytes = 1 * 1024 * 1024;

    /// <summary>
    /// キャッシュヒント（<c>ttlMs</c>）の値。
    ///
    /// 一覧は設定のトグルで変わるので短め。リソースはゲームの状態そのものなので毎回取り直させる。
    /// </summary>
    private static class CacheTtlMs
    {
        public const int Discover = 60_000;
        public const int Lists = 30_000;
        public const int LiveState = 0;
    }

    /// <summary>直近のリクエストの記録。UI 表示とデバッグ用。</summary>
    public string? LastRequestSummary => RequestLog.Last()?.Describe();

    /// <summary>処理中に分かったことを <see cref="RequestLog"/> へ渡すための入れ物。</summary>
    private sealed class RequestTrace
    {
        public string Method = "(unparsed)";
        public string? ToolName;
    }

    /// <summary>1 リクエストを処理し、結果を <see cref="RequestLog"/> に残す。</summary>
    public async Task<McpHttpResponse> HandleAsync(McpHttpRequest request)
    {
        var trace = new RequestTrace();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        McpHttpResponse response;

        try
        {
            response = await HandleCoreAsync(request, trace).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Error($"Unhandled error in the endpoint: {ex}");
            response = ErrorResponse(500, null, JsonRpcErrorCode.InternalError, ex.Message);
        }

        stopwatch.Stop();

        RequestLog.Add(new RequestLogEntry(
            DateTime.Now,
            trace.Method,
            trace.ToolName,
            response.StatusCode,
            stopwatch.ElapsedMilliseconds,
            ExtractError(response)));

        return response;
    }

    /// <summary>失敗レスポンスから JSON-RPC のエラーメッセージを取り出す。UI 表示用。</summary>
    private static string? ExtractError(McpHttpResponse response)
    {
        if (response.StatusCode is 200 or 202 || response.Body.Length == 0)
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(response.Body)?["error"]?["message"]?.GetValue<string>() ?? response.Body;
        }
        catch (JsonException)
        {
            return response.Body;
        }
    }

    private async Task<McpHttpResponse> HandleCoreAsync(McpHttpRequest request, RequestTrace trace)
    {
        // ── HTTP レベルの検証 ────────────────────────────────────

        if (request.Path is not ("/mcp" or "/"))
        {
            return McpHttpResponse.Text(404, "Not found. The MCP endpoint is /mcp.");
        }

        // DNS リバインディング対策。Origin があるなら localhost 由来でなければ拒否する。
        var origin = request.Header("Origin");
        if (origin is not null && !IsLocalOrigin(origin))
        {
            Log.Warning($"Rejected a request with a non-local Origin: {origin}");
            return ErrorResponse(403, null, JsonRpcErrorCode.InvalidRequest, "Forbidden origin.");
        }

        if (!string.Equals(request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
        {
            // 2026-07-28 では GET ストリームと DELETE(セッション終了) が廃止されている。
            return ErrorResponse(405, null, JsonRpcErrorCode.InvalidRequest,
                "Only POST is supported on the MCP endpoint.");
        }

        if (!IsAuthorized(request))
        {
            return ErrorResponse(401, null, JsonRpcErrorCode.InvalidRequest, "Missing or invalid bearer token.");
        }

        if (Encoding.UTF8.GetByteCount(request.Body) > MaxBodyBytes)
        {
            return ErrorResponse(413, null, JsonRpcErrorCode.InvalidRequest, "Request body is too large.");
        }

        // ── JSON-RPC の解析 ─────────────────────────────────────

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(request.Body);
        }
        catch (JsonException ex)
        {
            return ErrorResponse(400, null, JsonRpcErrorCode.ParseError, $"Parse error: {ex.Message}");
        }

        if (root is JsonArray)
        {
            // バッチは 2025-06-18 で廃止されている。
            return ErrorResponse(400, null, JsonRpcErrorCode.InvalidRequest, "Batched requests are not supported.");
        }

        if (root is not JsonObject message)
        {
            return ErrorResponse(400, null, JsonRpcErrorCode.InvalidRequest, "The body must be a JSON-RPC object.");
        }

        var method = message["method"]?.GetValue<string>();
        if (string.IsNullOrEmpty(method))
        {
            return ErrorResponse(400, null, JsonRpcErrorCode.InvalidRequest, "Missing 'method'.");
        }

        var id = message["id"];
        var parameters = message["params"] as JsonObject;

        trace.Method = method;
        trace.ToolName = method switch
        {
            "tools/call" => parameters?["name"]?.GetValue<string>(),
            "resources/read" => parameters?["uri"]?.GetValue<string>(),
            _ => null,
        };

        // id が無いものは通知。応答してはいけないので 202 を返して終わり。
        if (id is null)
        {
            Log.Debug($"Notification: {method}");
            return McpHttpResponse.Empty(202);
        }

        var modern = IsModernRequest(request, parameters);

        if (modern)
        {
            var rejection = ValidateModernRequest(request, method, parameters, id);
            if (rejection is not null)
            {
                return rejection;
            }
        }

        try
        {
            return await DispatchAsync(method, parameters, id, modern).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Error($"{method} failed: {ex}");
            return ErrorResponse(500, id, JsonRpcErrorCode.InternalError, ex.Message);
        }
    }

    // ── ディスパッチ ────────────────────────────────────────────

    private async Task<McpHttpResponse> DispatchAsync(string method, JsonObject? parameters, JsonNode? id, bool modern)
    {
        switch (method)
        {
            case "server/discover":
                return Ok(id, Discover(), modern, CacheTtlMs.Discover);

            case "initialize":
                // legacy クライアントの入口。
                return Ok(id, Initialize(parameters), modern: false);

            case "ping":
                return Ok(id, new JsonObject(), modern);

            case "tools/list":
                return Ok(id, ListTools(), modern, CacheTtlMs.Lists);

            case "tools/call":
                return await CallToolAsync(parameters, id, modern).ConfigureAwait(false);

            case "resources/list":
                return Ok(id, ListResources(), modern, CacheTtlMs.Lists);

            case "resources/read":
                return await ReadResourceAsync(parameters, id, modern).ConfigureAwait(false);

            default:
                // modern では未知メソッドは 404 + -32601 と決まっている。legacy は 200。
                return ErrorResponse(modern ? 404 : 200, id, JsonRpcErrorCode.MethodNotFound,
                    $"Method not found: {method}");
        }
    }

    private static JsonObject Discover() => new()
    {
        ["supportedVersions"] = new JsonArray([.. McpProtocol.SupportedVersions.Select(v => (JsonNode)v)]),
        ["capabilities"] = McpProtocol.Capabilities(),
        ["instructions"] = McpProtocol.Instructions,
    };

    private static JsonObject Initialize(JsonObject? parameters)
    {
        var requested = parameters?["protocolVersion"]?.GetValue<string>();

        // legacy クライアントには legacy のバージョンを返す。
        // 要求が対応済みの legacy バージョンならそれを、そうでなければ一番新しい legacy を返す。
        var agreed = requested is not null && McpProtocol.LegacyVersions.Contains(requested)
            ? requested
            : McpProtocol.LegacyVersions[0];

        var clientName = parameters?["clientInfo"]?["name"]?.GetValue<string>() ?? "unknown";
        Log.Info($"initialize from {clientName} (requested {requested ?? "none"}, serving {agreed})");

        return new JsonObject
        {
            ["protocolVersion"] = agreed,
            ["capabilities"] = McpProtocol.Capabilities(),
            ["serverInfo"] = McpProtocol.ServerInfo(),
            ["instructions"] = McpProtocol.Instructions,
        };
    }

    private JsonObject ListTools()
    {
        var tools = new JsonArray();

        foreach (var tool in registry.Visible())
        {
            tools.Add(new JsonObject
            {
                ["name"] = tool.Name,
                ["title"] = tool.Title,
                ["description"] = tool.Description,
                ["inputSchema"] = tool.InputSchema.DeepClone(),
            });
        }

        return new JsonObject { ["tools"] = tools };
    }

    private JsonObject ListResources()
    {
        var list = new JsonArray();

        foreach (var resource in resources.All())
        {
            list.Add(new JsonObject
            {
                ["uri"] = resource.Uri,
                ["name"] = resource.Name,
                ["description"] = resource.Description,
                ["mimeType"] = "application/json",
            });
        }

        return new JsonObject { ["resources"] = list };
    }

    private async Task<McpHttpResponse> ReadResourceAsync(JsonObject? parameters, JsonNode? id, bool modern)
    {
        var uri = parameters?["uri"]?.GetValue<string>();

        if (string.IsNullOrEmpty(uri))
        {
            return ErrorResponse(400, id, JsonRpcErrorCode.InvalidParams, "Missing 'uri'.");
        }

        var resource = resources.Find(uri);

        if (resource is null)
        {
            return ErrorResponse(200, id, JsonRpcErrorCode.InvalidParams, $"Unknown resource: {uri}");
        }

        JsonNode? value;

        try
        {
            value = await resource.Reader(new JsonObject()).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is GameStateTimeoutException or InvalidOperationException)
        {
            Log.Warning($"{uri}: {ex.Message}");
            value = new JsonObject { ["error"] = ex.Message };
        }

        return Ok(id, new JsonObject
        {
            ["contents"] = new JsonArray(new JsonObject
            {
                ["uri"] = uri,
                ["mimeType"] = "application/json",
                ["text"] = (value ?? new JsonObject()).ToJsonString(JsonRpc.Readable),
            }),
        }, modern, CacheTtlMs.LiveState);
    }

    private async Task<McpHttpResponse> CallToolAsync(JsonObject? parameters, JsonNode? id, bool modern)
    {
        var name = parameters?["name"]?.GetValue<string>();
        if (string.IsNullOrEmpty(name))
        {
            return ErrorResponse(400, id, JsonRpcErrorCode.InvalidParams, "Missing 'name'.");
        }

        var tool = registry.Find(name);
        if (tool is null)
        {
            return ErrorResponse(200, id, JsonRpcErrorCode.InvalidParams, $"Unknown tool: {name}");
        }

        var arguments = parameters?["arguments"] as JsonObject ?? new JsonObject();

        try
        {
            var value = await tool.Handler(arguments).ConfigureAwait(false);
            return Ok(id, ToolResult(value, isError: false), modern);
        }
        catch (GameStateTimeoutException ex)
        {
            // ゲームが tick していないだけなので、プロトコルエラーにせず
            // ツール実行エラーとして返す。呼び出し側が状況を読めるようにする。
            Log.Warning($"{name}: {ex.Message}");
            return Ok(id, ToolResult(new JsonObject { ["error"] = ex.Message }, isError: true), modern);
        }
        catch (Exception ex)
        {
            Log.Error($"{name} threw: {ex}");
            return Ok(id, ToolResult(new JsonObject { ["error"] = ex.Message }, isError: true), modern);
        }
    }

    /// <summary>
    /// ツール結果。構造化結果を <c>structuredContent</c> に、その JSON 文字列を
    /// テキストブロックにも入れる（後者は仕様が後方互換のために推奨している）。
    /// </summary>
    private static JsonObject ToolResult(JsonNode? value, bool isError)
    {
        var node = value ?? new JsonObject();
        var text = node.ToJsonString(JsonRpc.Readable);

        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject
            {
                ["type"] = "text",
                ["text"] = text,
            }),
            ["structuredContent"] = node.DeepClone(),
            ["isError"] = isError,
        };
    }

    // ── era 判定と modern の検証 ────────────────────────────────

    private static bool IsModernRequest(McpHttpRequest request, JsonObject? parameters)
    {
        var fromBody = parameters?["_meta"]?[McpProtocol.MetaProtocolVersion]?.GetValue<string>();
        if (fromBody is not null)
        {
            return McpProtocol.IsModernVersion(fromBody);
        }

        var fromHeader = request.Header(McpProtocol.HeaderProtocolVersion);
        return fromHeader is not null && McpProtocol.IsModernVersion(fromHeader);
    }

    /// <summary>modern リクエストの検証。問題があればそのレスポンスを、無ければ null を返す。</summary>
    private static McpHttpResponse? ValidateModernRequest(
        McpHttpRequest request, string method, JsonObject? parameters, JsonNode? id)
    {
        var meta = parameters?["_meta"] as JsonObject;
        var version = meta?[McpProtocol.MetaProtocolVersion]?.GetValue<string>();

        if (version is null)
        {
            return ErrorResponse(400, id, JsonRpcErrorCode.InvalidParams,
                $"Missing '{McpProtocol.MetaProtocolVersion}' in params._meta.");
        }

        if (!McpProtocol.IsSupportedVersion(version))
        {
            return ErrorResponse(400, id, JsonRpcErrorCode.UnsupportedProtocolVersion,
                "Unsupported protocol version", new JsonObject
                {
                    ["supported"] = new JsonArray([.. McpProtocol.SupportedVersions.Select(v => (JsonNode)v)]),
                    ["requested"] = version,
                });
        }

        var strict = DalamudMcp.C.StrictHeaderValidation;

        // ヘッダと本文の食い違いは常に拒否する。欠落は strict のときだけ拒否する。
        var headerVersion = request.Header(McpProtocol.HeaderProtocolVersion);
        if (headerVersion is null)
        {
            if (strict)
            {
                return HeaderMismatch(id, $"missing {McpProtocol.HeaderProtocolVersion} header.");
            }
        }
        else if (headerVersion != version)
        {
            return HeaderMismatch(id,
                $"{McpProtocol.HeaderProtocolVersion} header '{headerVersion}' does not match body value '{version}'.");
        }

        var headerMethod = request.Header(McpProtocol.HeaderMethod);
        if (headerMethod is null)
        {
            if (strict)
            {
                return HeaderMismatch(id, $"missing {McpProtocol.HeaderMethod} header.");
            }
        }
        else if (headerMethod != method)
        {
            return HeaderMismatch(id,
                $"{McpProtocol.HeaderMethod} header '{headerMethod}' does not match body value '{method}'.");
        }

        // Mcp-Name は tools/call・resources/read・prompts/get で要求される。
        var expectedName = method switch
        {
            "tools/call" or "prompts/get" => parameters?["name"]?.GetValue<string>(),
            "resources/read" => parameters?["uri"]?.GetValue<string>(),
            _ => null,
        };

        if (expectedName is not null)
        {
            var headerName = DecodeHeaderValue(request.Header(McpProtocol.HeaderName));
            if (headerName is null)
            {
                if (strict)
                {
                    return HeaderMismatch(id, $"missing {McpProtocol.HeaderName} header.");
                }
            }
            else if (headerName != expectedName)
            {
                return HeaderMismatch(id,
                    $"{McpProtocol.HeaderName} header '{headerName}' does not match body value '{expectedName}'.");
            }
        }

        if (strict && meta?[McpProtocol.MetaClientCapabilities] is null)
        {
            return ErrorResponse(400, id, JsonRpcErrorCode.InvalidParams,
                $"Missing '{McpProtocol.MetaClientCapabilities}' in params._meta.");
        }

        return null;
    }

    /// <summary>ヘッダ値の Base64 センチネル (=?base64?...?=) を解く。</summary>
    private static string? DecodeHeaderValue(string? value)
    {
        const string prefix = "=?base64?";
        const string suffix = "?=";

        if (value is null
            || !value.StartsWith(prefix, StringComparison.Ordinal)
            || !value.EndsWith(suffix, StringComparison.Ordinal))
        {
            return value;
        }

        var encoded = value[prefix.Length..^suffix.Length];

        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
        }
        catch (FormatException)
        {
            return value;
        }
    }

    // ── 応答の組み立て ─────────────────────────────────────────

    /// <summary>
    /// 成功応答。modern では resultType と serverInfo を足す。
    ///
    /// <paramref name="cacheTtlMs"/> を渡すとキャッシュヒントも足す。
    /// 仕様上、server/discover・tools/list・resources/list・resources/read の
    /// <c>resultType: "complete"</c> な結果には **必須**（無いとクライアントに弾かれる）。
    /// </summary>
    private static McpHttpResponse Ok(JsonNode? id, JsonObject result, bool modern, int? cacheTtlMs = null)
    {
        if (modern)
        {
            if (cacheTtlMs is { } ttl)
            {
                result["ttlMs"] = ttl;

                // このサーバはローカルの 1 ユーザー専用で、内容も設定やキャラの状態で変わる。
                // 共有キャッシュに載せてよいものは無いので常に private。
                result["cacheScope"] = "private";
            }

            // resultType を先頭に置きたいので詰め替える。
            var decorated = new JsonObject { ["resultType"] = "complete" };

            foreach (var key in result.Select(pair => pair.Key).ToList())
            {
                var value = result[key];
                result.Remove(key);
                decorated[key] = value;
            }

            decorated["_meta"] = new JsonObject
            {
                [McpProtocol.MetaServerInfo] = McpProtocol.ServerInfo(),
            };

            result = decorated;
        }

        return McpHttpResponse.Json(200, JsonRpc.Result(id, result).ToJsonString(JsonRpc.Output));
    }

    private static McpHttpResponse HeaderMismatch(JsonNode? id, string message)
        => ErrorResponse(400, id, JsonRpcErrorCode.HeaderMismatch, $"Header mismatch: {message}");

    private static McpHttpResponse ErrorResponse(
        int statusCode, JsonNode? id, int code, string message, JsonObject? data = null)
        => McpHttpResponse.Json(statusCode, JsonRpc.Error(id, code, message, data).ToJsonString(JsonRpc.Output));

    // ── 認証 ───────────────────────────────────────────────────

    private static bool IsAuthorized(McpHttpRequest request)
    {
        var expected = DalamudMcp.C.AuthToken;
        if (string.IsNullOrEmpty(expected))
        {
            return true;
        }

        var header = request.Header("Authorization");
        return header is not null
            && header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            && string.Equals(header["Bearer ".Length..].Trim(), expected, StringComparison.Ordinal);
    }

    private static bool IsLocalOrigin(string origin)
    {
        if (origin == "null")
        {
            return true;
        }

        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return uri.Host is "127.0.0.1" or "localhost" or "[::1]" or "::1";
    }
}
