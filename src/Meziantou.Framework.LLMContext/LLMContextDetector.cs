namespace Meziantou.Framework.LLMContext;

/// <summary>Detects known LLM and agentic execution contexts from environment variables.</summary>
public static class LLMContextDetector
{
    /// <summary>Detects all known LLM and agentic execution contexts in the current environment.</summary>
    /// <returns>The detected contexts, in a stable order.</returns>
    public static IReadOnlyList<LLMContextKind> Detect()
    {
        return Detect(Environment.GetEnvironmentVariable);
    }

    /// <summary>Determines whether the current environment is a known LLM or agentic execution context.</summary>
    /// <returns><see langword="true"/> when a known context is detected; otherwise, <see langword="false"/>.</returns>
    public static bool IsLLMContext()
    {
        return IsLLMContext(Environment.GetEnvironmentVariable);
    }

    internal static bool IsLLMContext(Func<string, string?> getEnvironmentVariable) => Detect(getEnvironmentVariable).Count > 0;

    internal static IReadOnlyList<LLMContextKind> Detect(Func<string, string?> getEnvironmentVariable)
    {
        var result = new List<LLMContextKind>();

        AddIf(LLMContextKind.ClaudeCode, IsAnyPresent("CLAUDECODE", "CLAUDE_CODE_ENTRYPOINT"));
        // Some versions of Cursor also set CURSOR_TRACE_ID in the terminal of a developer; CURSOR_AGENT is set in the commands its agent runs.
        AddIf(LLMContextKind.Cursor, IsAnyPresent("CURSOR_AGENT", "CURSOR_EDITOR", "CURSOR_AI"));
        AddIf(LLMContextKind.Gemini, IsBoolean("GEMINI_CLI"));
        AddIf(LLMContextKind.GitHubCopilot, IsBoolean("GITHUB_COPILOT_CLI_MODE") || IsAnyPresent("GH_COPILOT_WORKING_DIRECTORY", "COPILOT_CLI", "COPILOT_AGENT"));
        // CODEX_SANDBOX is only set in the macOS sandbox.
        AddIf(LLMContextKind.Codex, IsAnyPresent("CODEX_THREAD_ID", "CODEX_CI", "CODEX_CLI", "CODEX_SANDBOX"));
        AddIf(LLMContextKind.Aider, HasValue("OR_APP_NAME", "Aider"));
        AddIf(LLMContextKind.Plandex, HasValue("OR_APP_NAME", "plandex"));
        // AMP_HOME is a configuration variable a developer can set in any shell; Amp sets the thread id in the commands it runs.
        AddIf(LLMContextKind.Amp, IsAnyPresent("AMP_CURRENT_THREAD_ID"));
        AddIf(LLMContextKind.QwenCode, IsAnyPresent("QWEN_CODE"));
        AddIf(LLMContextKind.Droid, IsBoolean("DROID_CLI"));
        AddIf(LLMContextKind.OpenCode, IsAnyPresent("OPENCODE", "OPENCODE_AI"));
        AddIf(LLMContextKind.KimiCLI, IsBoolean("KIMI_CLI"));
        AddIf(LLMContextKind.OpenHands, HasValue("OR_APP_NAME", "OpenHands"));
        AddIf(LLMContextKind.Goose, IsAnyPresent("GOOSE_TERMINAL"));
        AddIf(LLMContextKind.Cline, IsAnyPresent("CLINE_ACTIVE", "CLINE_TASK_ID"));
        AddIf(LLMContextKind.RooCode, IsAnyPresent("ROO_ACTIVE", "ROO_CODE_TASK_ID"));
        AddIf(LLMContextKind.Windsurf, IsAnyPresent("WINDSURF_SESSION"));
        AddIf(LLMContextKind.GenericAgent, IsBoolean("AGENT_CLI"));
        AddIf(LLMContextKind.Antigravity, IsAnyPresent("ANTIGRAVITY_AGENT"));
        AddIf(LLMContextKind.Augment, IsAnyPresent("AUGMENT_AGENT"));

        // AI_AGENT contains the name of the agent. Several tools set it next to their own variable, so it only tells something new when no other rule matches.
        AddIf(LLMContextKind.GenericAgent, result.Count is 0 && IsAnyPresent("AI_AGENT"));

        return result;

        void AddIf(LLMContextKind context, bool condition)
        {
            if (condition)
            {
                result.Add(context);
            }
        }

        bool IsAnyPresent(params ReadOnlySpan<string> variables)
        {
            foreach (var variable in variables)
            {
                if (!string.IsNullOrEmpty(getEnvironmentVariable(variable)))
                    return true;
            }

            return false;
        }

        bool IsBoolean(string variable)
        {
            return getEnvironmentVariable(variable) is { } value &&
                (value is "1" ||
                 value.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                 value.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
                 value.Equals("on", StringComparison.OrdinalIgnoreCase));
        }

        bool HasValue(string variable, string expectedValue)
        {
            return string.Equals(getEnvironmentVariable(variable), expectedValue, StringComparison.OrdinalIgnoreCase);
        }
    }
}
