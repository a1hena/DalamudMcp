using System.Text.Json.Nodes;

namespace DalamudMcp.Mcp;

/// <param name="Uri">リソース URI。</param>
/// <param name="Name">短い名前。</param>
/// <param name="Description">説明。</param>
/// <param name="Reader">中身を返す。ツールのハンドラと同じものを使い回す。</param>
public sealed record McpResource(
    string Uri,
    string Name,
    string Description,
    Func<JsonObject, Task<JsonNode?>> Reader);

/// <summary>
/// リソースの登録簿。
///
/// 中身はツールと同じものを、引数なしの固定ビューとして公開する。
/// ツールを呼ばずに状態を読みたいクライアント向け。
/// </summary>
public sealed class ResourceRegistry
{
    private readonly List<McpResource> resources = [];

    /// <summary>登録済みのツールを、指定した URI のビューとして公開する。</summary>
    public void RegisterFromTool(ToolRegistry tools, string toolName, string uri)
    {
        var tool = tools.Find(toolName);

        if (tool is null)
        {
            return;
        }

        resources.Add(new McpResource(
            Uri: uri,
            Name: tool.Title,
            Description: $"{tool.Description} (Equivalent to calling the {toolName} tool with no arguments.)",
            Reader: tool.Handler));
    }

    public IReadOnlyList<McpResource> All() => resources;

    public McpResource? Find(string uri) => resources.FirstOrDefault(r => r.Uri == uri);
}
