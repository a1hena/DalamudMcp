namespace DalamudMcp.Mcp;

/// <summary>トランスポートから受け取った HTTP リクエスト。ヘッダ名は大文字小文字を無視して引ける。</summary>
public sealed class McpHttpRequest(string httpMethod, string path, Dictionary<string, string> headers, string body)
{
    public string HttpMethod { get; } = httpMethod;
    public string Path { get; } = path;
    public string Body { get; } = body;

    private readonly Dictionary<string, string> headers =
        new(headers, StringComparer.OrdinalIgnoreCase);

    public string? Header(string name) => headers.TryGetValue(name, out var value) ? value : null;
}

/// <param name="StatusCode">HTTP ステータス。</param>
/// <param name="ContentType">Content-Type。本文が空なら無視される。</param>
/// <param name="Body">本文。</param>
public sealed record McpHttpResponse(int StatusCode, string ContentType, string Body)
{
    public static McpHttpResponse Json(int statusCode, string body) => new(statusCode, "application/json", body);

    public static McpHttpResponse Text(int statusCode, string body) => new(statusCode, "text/plain; charset=utf-8", body);

    public static McpHttpResponse Empty(int statusCode) => new(statusCode, "text/plain; charset=utf-8", "");
}
