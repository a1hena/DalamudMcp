using System.Text.Json.Nodes;

namespace DalamudMcp.Mcp;

/// <summary>
/// ツールの分類。
///
/// <see cref="Mutating"/> はゲームを操作するツール。現時点では 1 つも存在しないが、
/// 後から足せるように登録側で分類だけ持たせてある。
/// </summary>
public enum ToolKind
{
    ReadOnly,
    Mutating,
}

/// <param name="Name">ツール名。英数と <c>_ - .</c> のみ。</param>
/// <param name="Title">表示名。</param>
/// <param name="Description">LLM が読む説明。</param>
/// <param name="InputSchema">JSON Schema 2020-12。引数なしなら additionalProperties: false。</param>
/// <param name="Kind">読み取り専用か、ゲームを操作するか。</param>
/// <param name="Handler">呼び出し本体。構造化結果を返す。</param>
public sealed record McpTool(
    string Name,
    string Title,
    string Description,
    JsonObject InputSchema,
    ToolKind Kind,
    Func<JsonObject, Task<JsonNode?>> Handler);

/// <summary>ツールの登録簿。登録順に <c>tools/list</c> へ出す（決定的な順序が要求されている）。</summary>
public sealed class ToolRegistry
{
    private readonly List<McpTool> tools = [];

    public void Register(McpTool tool)
    {
        if (tools.Any(t => t.Name == tool.Name))
        {
            throw new InvalidOperationException($"Tool '{tool.Name}' is already registered.");
        }

        tools.Add(tool);
    }

    /// <summary>登録されているすべてのツール。無効化したものも含む（UI 表示用）。</summary>
    public IReadOnlyList<McpTool> All() => tools;

    /// <summary>今のクライアントへ見せてよいツール。</summary>
    public IReadOnlyList<McpTool> Visible()
        => [.. tools.Where(IsEnabled)];

    /// <summary>公開対象か。書き込み系の封印と、個別の無効化の両方を見る。</summary>
    public static bool IsEnabled(McpTool tool)
    {
        if (tool.Kind == ToolKind.Mutating && !DalamudMcp.C.AllowMutatingTools)
        {
            return false;
        }

        return !DalamudMcp.C.DisabledTools.Contains(tool.Name);
    }

    /// <summary>UI からの個別トグル。</summary>
    public static void SetEnabled(McpTool tool, bool enabled)
    {
        if (enabled)
        {
            DalamudMcp.C.DisabledTools.Remove(tool.Name);
        }
        else if (!DalamudMcp.C.DisabledTools.Contains(tool.Name))
        {
            DalamudMcp.C.DisabledTools.Add(tool.Name);
        }

        DalamudMcp.C.Save();
    }

    public McpTool? Find(string name) => Visible().FirstOrDefault(t => t.Name == name);

    /// <summary>引数を取らないツール用のスキーマ。</summary>
    public static JsonObject NoArguments() => new()
    {
        ["type"] = "object",
        ["additionalProperties"] = false,
    };
}
