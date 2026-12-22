namespace Meziantou.Framework.Language.Shell;

/// <summary>Identifies what a node, token, or trivium in a shell tree is.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Language.Shell.Tests/ShellSyntaxVisitorTests.cs" ref:region="SyntaxKind_CompareKind" ref:dedent="true">
/// var tree = ShellSyntaxTree.ParseText("ls -l | wc -l &amp;&amp; echo done", ShellDialect.Bash);
///
/// var commandCount = 0;
/// foreach (var node in tree.GetRoot().DescendantNodes())
/// {
///     if (node.Kind() == SyntaxKind.Command)
///     {
///         // handle a simple command
///         commandCount++;
///     }
/// }
///
/// Assert.Equal(3, commandCount);
/// </code>
/// </example>
public enum SyntaxKind
{
    None = 0,

    /// <summary>A list of nodes or tokens. Reserved for the list node the shared layer builds.</summary>
    List = 1,

    // ---- Nodes shared by every dialect ----
    ShellScript,
    StatementList,
    EmptyStatement,
    Command,
    Pipeline,
    CommandList,
    Redirection,
    Assignment,
    Word,
    LiteralWordPart,
    QuotedString,
    VariableReference,
    CommandSubstitution,
    EscapeSequence,
    Glob,
    RawExpression,
    BinaryExpression,
    PrefixUnaryExpression,
    PostfixUnaryExpression,
    GroupedExpression,
    ConditionalExpression,
    OperandExpression,
    EmbeddedExpression,
    SkippedText,

    // ---- Tokens shared by every dialect ----
    /// <summary>Unquoted literal text inside a word.</summary>
    BareTextToken,
    SingleQuoteToken,
    DoubleQuoteToken,
    DollarSingleQuoteToken,
    DollarDoubleQuoteToken,
    BacktickToken,
    DollarToken,
    DollarOpenParenToken,
    DollarOpenBraceToken,
    OpenParenToken,
    CloseParenToken,
    OpenBraceToken,
    CloseBraceToken,
    OpenBracketToken,
    CloseBracketToken,
    PipeToken,
    PipeAmpersandToken,
    AmpersandAmpersandToken,
    PipePipeToken,
    AmpersandToken,
    SemicolonToken,
    SemicolonSemicolonToken,
    SemicolonAmpersandToken,
    SemicolonSemicolonAmpersandToken,
    OpenBracketBracketToken,
    CloseBracketBracketToken,
    OpenParenParenToken,
    CloseParenParenToken,
    LessThanOpenParenToken,
    EqualsOpenParenToken,
    GreaterThanOpenParenToken,
    KeywordToken,
    ColonColonToken,
    DotToken,
    CommaToken,
    AtParenToken,
    AtBraceToken,
    DollarOpenParenPowerShellToken,
    ParameterToken,
    OperatorToken,
    NumberToken,
    HereStringStartToken,
    HereStringEndToken,
    GenericToken,
    LabelToken,
    QuestionQuestionToken,
    ColonToken,
    SplatToken,
    LessThanToken,
    GreaterThanToken,
    GreaterThanGreaterThanToken,
    GreaterThanPipeToken,
    LessThanAmpersandToken,
    GreaterThanAmpersandToken,
    LessThanGreaterThanToken,
    LessThanLessThanToken,
    LessThanLessThanDashToken,
    LessThanLessThanLessThanToken,
    AmpersandGreaterThanToken,
    AmpersandGreaterThanGreaterThanToken,
    EqualsToken,
    PlusEqualsToken,
    ExclamationToken,
    AsteriskToken,
    AsteriskAsteriskToken,
    QuestionToken,
    BracketExpressionToken,
    IoNumberToken,
    VariableNameToken,
    EscapeToken,
    BadToken,
    EndOfFileToken,

    // ---- Trivia shared by every dialect ----
    WhitespaceTrivia,
    EndOfLineTrivia,
    SingleLineCommentTrivia,
    CmdRemCommentTrivia,
    CmdDoubleColonCommentTrivia,
    MultiLineCommentTrivia,
    /// <summary>A backslash immediately followed by a line break, which joins two physical lines.</summary>
    LineContinuationTrivia,

    // ---- POSIX family (sh, bash, zsh) ----
    PosixIfStatement,
    PosixElifClause,
    PosixElseClause,
    PosixForStatement,
    PosixWhileStatement,
    PosixUntilStatement,
    PosixSelectStatement,
    PosixCaseStatement,
    PosixCaseClause,
    PosixFunctionDefinition,
    PosixSubshell,
    PosixGroup,
    PosixConditionalExpression,
    PosixArithmeticCommand,
    PosixArithmeticExpansion,
    PosixHereDocument,
    PosixProcessSubstitution,
    PosixArrayAssignment,
    PosixTimeStatement,
    PosixCoprocStatement,
    PosixHereDocumentBody,

    // ---- zsh extensions ----
    ZshForeachStatement,
    ZshRepeatStatement,
    ZshAlwaysStatement,

    // ---- Cmd family (cmd.exe batch) ----
    CmdCallStatement,
    CmdElseClause,
    CmdForStatement,
    CmdGotoStatement,
    CmdIfStatement,
    CmdLabelStatement,
    CmdParenthesizedBlock,
    CmdSetStatement,
    CmdVariableReference,

    // ---- PowerShell family (Windows PowerShell, PowerShell Core) ----
    PowerShellArrayExpression,
    PowerShellArrayLiteral,
    PowerShellAssignmentExpression,
    PowerShellAttribute,
    PowerShellBareWord,
    PowerShellBeginBlock,
    PowerShellBinaryExpression,
    PowerShellBreakStatement,
    PowerShellCastExpression,
    PowerShellCatchClause,
    PowerShellClassDefinition,
    PowerShellCleanBlock,
    PowerShellCommand,
    PowerShellContinueStatement,
    PowerShellDataStatement,
    PowerShellDoStatement,
    PowerShellDynamicParamBlock,
    PowerShellElseClause,
    PowerShellElseIfClause,
    PowerShellEndBlock,
    PowerShellEnumDefinition,
    PowerShellExitStatement,
    PowerShellExpandableString,
    PowerShellExpressionStatement,
    PowerShellFunctionDefinition,
    PowerShellFilterDefinition,
    PowerShellFinallyClause,
    PowerShellForEachStatement,
    PowerShellForStatement,
    PowerShellHashEntry,
    PowerShellHashLiteral,
    PowerShellHereString,
    PowerShellIfStatement,
    PowerShellIndex,
    PowerShellInvocation,
    PowerShellLabeledStatement,
    PowerShellMemberAccess,
    PowerShellNumberLiteral,
    PowerShellParamBlock,
    PowerShellParameter,
    PowerShellParenthesizedExpression,
    PowerShellPostfixUnaryExpression,
    PowerShellPrefixUnaryExpression,
    PowerShellProcessBlock,
    PowerShellRangeExpression,
    PowerShellReturnStatement,
    PowerShellScriptBlock,
    PowerShellStringLiteral,
    PowerShellSubExpression,
    PowerShellSwitchClause,
    PowerShellSwitchStatement,
    PowerShellTernaryExpression,
    PowerShellThrowStatement,
    PowerShellTrapStatement,
    PowerShellTryStatement,
    PowerShellTypeLiteral,
    PowerShellUnaryExpression,
    PowerShellUsingStatement,
    PowerShellVariableExpression,
    PowerShellWhileStatement,
    PowerShellWorkflowDefinition,

    // ---- Added after version 3.0.0; appended so the values above keep their numbers ----

    /// <summary>A POSIX compound command followed by redirections, as in <c>{ ...; } &gt; out</c>.</summary>
    PosixRedirectedStatement,

    /// <summary>The zsh <c>;|</c> case terminator, which tests the following patterns too.</summary>
    SemicolonPipeToken,

    /// <summary>The cmd operator <c>&gt;&gt;&amp;</c>, which redirects to another handle like <c>&gt;&amp;</c>.</summary>
    GreaterThanGreaterThanAmpersandToken,

    /// <summary>A PowerShell attribute in front of an expression, as in <c>[ValidateRange(1, 5)]$x</c>.</summary>
    PowerShellAttributedExpression,

    /// <summary>The <c>: base(...)</c> part of a PowerShell constructor.</summary>
    PowerShellBaseConstructorCall,

    /// <summary>A value of a PowerShell <c>enum</c>.</summary>
    PowerShellEnumMember,

    /// <summary>The <c>static</c> or <c>hidden</c> keyword of a PowerShell class member.</summary>
    PowerShellMemberModifier,

    /// <summary>A method or a constructor of a PowerShell class.</summary>
    PowerShellMethodDefinition,

    /// <summary>The <c>parallel</c> block of a Windows PowerShell workflow.</summary>
    PowerShellParallelBlock,

    /// <summary>A property of a PowerShell class.</summary>
    PowerShellPropertyDefinition,

    /// <summary>The <c>sequence</c> block of a Windows PowerShell workflow.</summary>
    PowerShellSequenceBlock,

    /// <summary>The <c>$[</c> of the deprecated bash and zsh arithmetic expansion, as in <c>$[1 + 2]</c>.</summary>
    DollarOpenBracketToken,

    /// <summary>The <c>${|</c> of the bash and zsh command substitution that expands to the value of <c>REPLY</c>.</summary>
    DollarOpenBracePipeToken,
}
