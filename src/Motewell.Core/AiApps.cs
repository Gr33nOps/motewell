using System.Text.RegularExpressions;

namespace Motewell.Core;

/// <summary>
/// AI assistants and coding agents. They often work in the background for hours while looking idle, so Motewell never
/// picks them by itself when it frees memory or calms the processor. The user still can, one by one.
/// </summary>
public static partial class AiApps
{
    /// <summary>Settings, sign-ins, sandboxes and chats, relative to the user's folder. Nothing in them is ever cleaned.</summary>
    internal static readonly string[] Homes =
    [
        ".claude", ".codex", ".gemini", ".antigravity", ".cursor", ".windsurf", ".codeium", ".copilot", ".continue", ".aider",
        ".agents", ".kiro", ".trae", ".qwen", ".opencode", @".config\opencode", @".local\share\opencode", ".ollama", ".lmstudio"
    ];

    /// <summary>Variables that move such a folder elsewhere.</summary>
    internal static readonly string[] HomeVariables = ["CLAUDE_CONFIG_DIR", "CODEX_HOME", "OLLAMA_MODELS"];

    [GeneratedRegex(@"(^|[\\/])[.@]?(claude|codex|chatgpt|openai|antigravity|gemini|cursor|windsurf|copilot|opencode|ollama|lm[ -]?studio|kiro|trae)([ ._-][^\\/]*)?([\\/]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex KnownName();

    /// <param name="path">The program's path. Helpers inside an AI app's folder count as part of it.</param>
    public static bool Contains(string path) => KnownName().IsMatch(path);
}
