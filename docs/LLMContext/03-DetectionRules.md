---
title: Detection rules
description: The environment variables that identify each tool, and the values that make them match.
---

Each [LLMContextKind](cref:Meziantou.Framework.LLMContext.LLMContextKind) is detected from one or more environment variables. A tool is detected when any of its variables matches:

| [LLMContextKind](cref:Meziantou.Framework.LLMContext.LLMContextKind) | Variables | Match when | Source |
| --- | --- | --- | --- |
| [ClaudeCode](cref:Meziantou.Framework.LLMContext.LLMContextKind.ClaudeCode) | `CLAUDECODE` | Set | [Claude Code documentation](https://code.claude.com/docs/en/env-vars) |
| [ClaudeCode](cref:Meziantou.Framework.LLMContext.LLMContextKind.ClaudeCode) | `CLAUDE_CODE_ENTRYPOINT` | Set | [.NET SDK](https://github.com/dotnet/sdk/blob/HEAD/src/Cli/dotnet/Telemetry/LLMEnvironmentDetectorForTelemetry.cs) |
| [Cursor](cref:Meziantou.Framework.LLMContext.LLMContextKind.Cursor) | `CURSOR_AGENT`, `CURSOR_EDITOR`, `CURSOR_AI` | Set | [.NET SDK](https://github.com/dotnet/sdk/blob/HEAD/src/Cli/dotnet/Telemetry/LLMEnvironmentDetectorForTelemetry.cs) |
| [Gemini](cref:Meziantou.Framework.LLMContext.LLMContextKind.Gemini) | `GEMINI_CLI` | True | [Gemini CLI](https://github.com/google-gemini/gemini-cli/blob/HEAD/packages/core/src/services/shellExecutionService.ts) |
| [GitHubCopilot](cref:Meziantou.Framework.LLMContext.LLMContextKind.GitHubCopilot) | `GITHUB_COPILOT_CLI_MODE` | True | [.NET SDK](https://github.com/dotnet/sdk/blob/HEAD/src/Cli/dotnet/Telemetry/LLMEnvironmentDetectorForTelemetry.cs) |
| [GitHubCopilot](cref:Meziantou.Framework.LLMContext.LLMContextKind.GitHubCopilot) | `GH_COPILOT_WORKING_DIRECTORY`, `COPILOT_CLI` | Set | [.NET SDK](https://github.com/dotnet/sdk/blob/HEAD/src/Cli/dotnet/Telemetry/LLMEnvironmentDetectorForTelemetry.cs) |
| [GitHubCopilot](cref:Meziantou.Framework.LLMContext.LLMContextKind.GitHubCopilot) | `COPILOT_AGENT` | Set | [Visual Studio Code](https://github.com/microsoft/vscode/blob/HEAD/src/vs/workbench/contrib/terminalContrib/chatAgentTools/browser/toolTerminalCreator.ts) |
| [Codex](cref:Meziantou.Framework.LLMContext.LLMContextKind.Codex) | `CODEX_THREAD_ID` | Set | [Codex](https://github.com/openai/codex/blob/HEAD/codex-rs/protocol/src/shell_environment.rs) |
| [Codex](cref:Meziantou.Framework.LLMContext.LLMContextKind.Codex) | `CODEX_CI` | Set | [Codex](https://github.com/openai/codex/blob/HEAD/codex-rs/core/src/unified_exec/process_manager.rs) |
| [Codex](cref:Meziantou.Framework.LLMContext.LLMContextKind.Codex) | `CODEX_SANDBOX` | Set | [Codex](https://github.com/openai/codex/blob/HEAD/codex-rs/core/src/spawn.rs) (macOS sandbox only) |
| [Codex](cref:Meziantou.Framework.LLMContext.LLMContextKind.Codex) | `CODEX_CLI` | Set | [.NET SDK](https://github.com/dotnet/sdk/blob/HEAD/src/Cli/dotnet/Telemetry/LLMEnvironmentDetectorForTelemetry.cs) |
| `Aider` | `OR_APP_NAME` | Equal to `Aider` | [Aider](https://github.com/Aider-AI/aider/blob/HEAD/aider/llm.py) |
| [Plandex](cref:Meziantou.Framework.LLMContext.LLMContextKind.Plandex) | `OR_APP_NAME` | Equal to `plandex` | [.NET SDK](https://github.com/dotnet/sdk/blob/HEAD/src/Cli/dotnet/Telemetry/LLMEnvironmentDetectorForTelemetry.cs) |
| [Amp](cref:Meziantou.Framework.LLMContext.LLMContextKind.Amp) | `AMP_CURRENT_THREAD_ID` | Set | Not published |
| [QwenCode](cref:Meziantou.Framework.LLMContext.LLMContextKind.QwenCode) | `QWEN_CODE` | Set | [Qwen Code](https://github.com/QwenLM/qwen-code/blob/HEAD/packages/core/src/services/shellExecutionService.ts) |
| [Droid](cref:Meziantou.Framework.LLMContext.LLMContextKind.Droid) | `DROID_CLI` | True | [.NET SDK](https://github.com/dotnet/sdk/blob/HEAD/src/Cli/dotnet/Telemetry/LLMEnvironmentDetectorForTelemetry.cs) |
| [OpenCode](cref:Meziantou.Framework.LLMContext.LLMContextKind.OpenCode) | `OPENCODE` | Set | [OpenCode](https://github.com/anomalyco/opencode/blob/HEAD/packages/core/src/tool/plugin/shell.ts) |
| [OpenCode](cref:Meziantou.Framework.LLMContext.LLMContextKind.OpenCode) | `OPENCODE_AI` | Set | .NET SDK (earlier versions) |
| [KimiCLI](cref:Meziantou.Framework.LLMContext.LLMContextKind.KimiCLI) | `KIMI_CLI` | True | [.NET SDK](https://github.com/dotnet/sdk/blob/HEAD/src/Cli/dotnet/Telemetry/LLMEnvironmentDetectorForTelemetry.cs) |
| `OpenHands` | `OR_APP_NAME` | Equal to `OpenHands` | [.NET SDK](https://github.com/dotnet/sdk/blob/HEAD/src/Cli/dotnet/Telemetry/LLMEnvironmentDetectorForTelemetry.cs) |
| [Goose](cref:Meziantou.Framework.LLMContext.LLMContextKind.Goose) | `GOOSE_TERMINAL` | Set | [Goose documentation](https://goose-docs.ai/docs/guides/environment-variables) |
| [Cline](cref:Meziantou.Framework.LLMContext.LLMContextKind.Cline) | `CLINE_ACTIVE` | Set | [Cline](https://github.com/cline/cline/blob/HEAD/apps/vscode/src/hosts/vscode/terminal/VscodeTerminalRegistry.ts) |
| [Cline](cref:Meziantou.Framework.LLMContext.LLMContextKind.Cline) | `CLINE_TASK_ID` | Set | [.NET SDK](https://github.com/dotnet/sdk/blob/HEAD/src/Cli/dotnet/Telemetry/LLMEnvironmentDetectorForTelemetry.cs) |
| [RooCode](cref:Meziantou.Framework.LLMContext.LLMContextKind.RooCode) | `ROO_ACTIVE` | Set | [Roo Code](https://github.com/RooCodeInc/Roo-Code/blob/HEAD/src/integrations/terminal/Terminal.ts) |
| [RooCode](cref:Meziantou.Framework.LLMContext.LLMContextKind.RooCode) | `ROO_CODE_TASK_ID` | Set | [.NET SDK](https://github.com/dotnet/sdk/blob/HEAD/src/Cli/dotnet/Telemetry/LLMEnvironmentDetectorForTelemetry.cs) |
| [Windsurf](cref:Meziantou.Framework.LLMContext.LLMContextKind.Windsurf) | `WINDSURF_SESSION` | Set | [.NET SDK](https://github.com/dotnet/sdk/blob/HEAD/src/Cli/dotnet/Telemetry/LLMEnvironmentDetectorForTelemetry.cs) |
| [GenericAgent](cref:Meziantou.Framework.LLMContext.LLMContextKind.GenericAgent) | `AGENT_CLI` | True | [.NET SDK](https://github.com/dotnet/sdk/blob/HEAD/src/Cli/dotnet/Telemetry/LLMEnvironmentDetectorForTelemetry.cs) |
| [GenericAgent](cref:Meziantou.Framework.LLMContext.LLMContextKind.GenericAgent) | `AI_AGENT` | Set, and no other rule matches | [Visual Studio Code](https://github.com/microsoft/vscode/blob/HEAD/src/vs/workbench/contrib/terminalContrib/chatAgentTools/browser/toolTerminalCreator.ts), [OpenCode](https://github.com/anomalyco/opencode/blob/HEAD/packages/core/src/tool/plugin/shell.ts) |
| [Antigravity](cref:Meziantou.Framework.LLMContext.LLMContextKind.Antigravity) | `ANTIGRAVITY_AGENT` | Set | [.NET SDK](https://github.com/dotnet/sdk/blob/HEAD/src/Cli/dotnet/Telemetry/LLMEnvironmentDetectorForTelemetry.cs) |
| [Augment](cref:Meziantou.Framework.LLMContext.LLMContextKind.Augment) | `AUGMENT_AGENT` | Set | [.NET SDK](https://github.com/dotnet/sdk/blob/HEAD/src/Cli/dotnet/Telemetry/LLMEnvironmentDetectorForTelemetry.cs) |

- **Set**: the variable exists and its value is not empty. Its value does not matter.
- **True**: the value is `1`, or `true`, `yes` or `on`, ignoring case. `0`, `false`, `no`, `off`, an empty value and any other value do not match.
- **Equal to**: the value is the given text, ignoring case.

The **Source** column links to the place that shows that the variable identifies the tool: the documentation or the source code of the tool when they are public, or else the list that the .NET SDK uses to detect these tools. The variables of a tool can change from one version to the next, so check its source when a tool is not detected.

## Variables that are not used

Some tools also set variables that a developer can set in any shell, such as configuration variables or the variables of an editor's terminal. They would detect a person as an agent, so they are ignored. For instance, `AMP_HOME`, a configuration variable, does not detect [Amp](cref:Meziantou.Framework.LLMContext.LLMContextKind.Amp): only `AMP_CURRENT_THREAD_ID`, which Amp sets in the commands it runs, does. `CURSOR_TRACE_ID` does not detect [Cursor](cref:Meziantou.Framework.LLMContext.LLMContextKind.Cursor) either: some versions of Cursor set it in every integrated terminal, including the ones a developer opens.

## Flag your own agent

`AGENT_CLI` and `AI_AGENT` are not tied to a tool. In the environment of the commands your own agent or automation runs, set `AGENT_CLI` to `1` or `true`, or `AI_AGENT` to the name of the agent: they are detected as [LLMContextKind.GenericAgent](cref:Meziantou.Framework.LLMContext.LLMContextKind.GenericAgent).

Several tools set `AI_AGENT` to their name in addition to their own variable, so `AI_AGENT` is only used when no other rule matches: in a command that OpenCode runs, [Detect](cref:Meziantou.Framework.LLMContext.LLMContextDetector.Detect) returns [OpenCode](cref:Meziantou.Framework.LLMContext.LLMContextKind.OpenCode) alone. To always get [GenericAgent](cref:Meziantou.Framework.LLMContext.LLMContextKind.GenericAgent), even when your agent is started from another tool, set `AGENT_CLI`.
