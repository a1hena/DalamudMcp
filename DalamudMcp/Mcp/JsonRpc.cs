using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DalamudMcp.Mcp;

/// <summary>
/// JSON-RPC 2.0 のエラーコード。
///
/// -32020〜-32099 は MCP 仕様が専有する範囲で、仕様が定義したコードしか使ってはいけない。
/// 独自のエラーは予約範囲外を使う。
/// </summary>
public static class JsonRpcErrorCode
{
    public const int ParseError = -32700;
    public const int InvalidRequest = -32600;
    public const int MethodNotFound = -32601;
    public const int InvalidParams = -32602;
    public const int InternalError = -32603;

    /// <summary>HTTP ヘッダと本文が食い違っている。</summary>
    public const int HeaderMismatch = -32020;

    /// <summary>クライアントが申告していない capability を必要とした。</summary>
    public const int MissingRequiredClientCapability = -32021;

    /// <summary>要求されたプロトコルバージョンに対応していない。</summary>
    public const int UnsupportedProtocolVersion = -32022;
}

/// <summary>JSON-RPC のメッセージ組み立て。</summary>
public static class JsonRpc
{
    /// <summary>
    /// 出力用の設定。既定のエンコーダは非 ASCII を \uXXXX に落とすため、
    /// 日本語のゾーン名やキャラ名が読めなくなる。JSON 本文にしか使わないので緩めてよい。
    /// </summary>
    public static readonly JsonSerializerOptions Output = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>人間が読むための整形付き。ツール結果のテキストブロックに使う。</summary>
    public static readonly JsonSerializerOptions Readable = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };

    public static JsonObject Result(JsonNode? id, JsonObject result) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["result"] = result,
    };

    public static JsonObject Error(JsonNode? id, int code, string message, JsonObject? data = null)
    {
        var error = new JsonObject
        {
            ["code"] = code,
            ["message"] = message,
        };

        if (data is not null)
        {
            error["data"] = data;
        }

        return new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id?.DeepClone(),
            ["error"] = error,
        };
    }
}
