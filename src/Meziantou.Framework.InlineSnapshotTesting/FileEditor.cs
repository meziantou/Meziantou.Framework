using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using Meziantou.Framework.InlineSnapshotTesting.Utils;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Meziantou.Framework.InlineSnapshotTesting;

internal static class FileEditor
{
    // A merge tool can keep the lock of another process while the user resolves the merge.
    private static readonly TimeSpan InterProcessLockTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan StaleTemporaryFileAge = TimeSpan.FromDays(1);
    private static int s_staleTemporaryFilesDeleted;

    private static readonly ConcurrentDictionary<FullPath, SourceFile> SourceFiles = new();

    public static void UpdateFile(CallerContext context, InlineSnapshotSettings settings, string? existingValue, string? newValue, CancellationToken cancellationToken = default)
    {
        // Without this check, the update fails with a FileNotFoundException that doesn't explain why the file is missing
        if (!File.Exists(context.FilePath))
        {
            throw new InlineSnapshotException($"""
                Cannot find the source file to update: '{context.FilePath}'.
                Inline snapshots are written in the source code, so the tests must run on the machine where the project was built, from the same location.
                If the build maps the source paths (deterministic build, such as '/_/'), register the actual location of the sources with '{nameof(InlineSnapshot)}.{nameof(InlineSnapshot.RegisterSourceRootMapping)}'.
                """);
        }

        try
        {
            UpdateFileCore(context, settings, existingValue, newValue, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InlineSnapshotException($"Cannot update the snapshot of the call to '{context.MethodName}' at {context.FilePath}:line {context.LineNumber}: {ex.Message}", ex);
        }
    }

    private static void UpdateFileCore(CallerContext context, InlineSnapshotSettings settings, string? existingValue, string? newValue, CancellationToken cancellationToken)
    {
        var sourceFile = SourceFiles.GetOrAdd(context.FilePath, _ => new());
        lock (sourceFile.Lock)
        {
            // The lock above only covers this process, while the test processes of the other target frameworks run
            // the same tests at the same time and edit the same files.
            var temporaryDirectory = GetTemporaryDirectory();
            using var interProcessLock = AcquireInterProcessLock(temporaryDirectory, context.FilePath);
            var history = sourceFile.History;
            history.Load(interProcessLock, File.GetLastWriteTimeUtc(interProcessLock.Name));

            var tempPath = sourceFile.TemporaryPath ??= CreateTemporaryFilePath(temporaryDirectory, context.FilePath);
            var reuseTemporaryFile = settings.SnapshotUpdateStrategy.ReuseTemporaryFile;
            var filePath = reuseTemporaryFile && File.Exists(tempPath) ? tempPath : context.FilePath;
            var content = SourceFileContent.Create(context.FilePath, File.ReadAllBytes(filePath), settings.FileEncoding);

            var edit = CreateEdit(context, settings, content, history.GetLineMap(context.GetCompiledFileHash(), content.Hash), existingValue, newValue, cancellationToken);
            if (edit is null)
                return;

            // Save the file
            // Create a temp file, show diff if needed, Move or let the tool update the file
            var newText = content.Text.WithChanges(edit.Value);
            var newContent = content.Encode(context.FilePath, newText.ToString());

            TemporaryPaths.CreateDirectory(tempPath.Parent.Parent);
            TemporaryPaths.CreateDirectory(tempPath.Parent);
            var tempFileInfo = new FileInfo(tempPath);
            if (tempFileInfo.Exists)
            {
                tempFileInfo.TrySetReadOnly(false);
            }

            File.WriteAllBytes(tempPath, newContent);

            // The attributes were read before the file was written, when it may not have existed. Adding the read-only flag
            // to those would also set Hidden, System and the other flags, and Windows then refuses to overwrite the file.
            tempFileInfo.Refresh();
            tempFileInfo.TrySetReadOnly(true);

            // The versions of the file are identified by their content, so this edit is only taken into account when the file
            // holds it: the user may reject it, and the strategy may discard the temporary file.
            var newHash = SourceFileContent.ComputeHash(newContent);
            history.Add(interProcessLock, content.Hash, newHash, SourceFileEdit.Create(content.Text, newText, edit.Value.Span, edit.Value.NewText ?? ""));

            settings.SnapshotUpdateStrategy.UpdateFile(settings, context.FilePath, tempPath);
            if (reuseTemporaryFile)
                return;

            // Diff tools allow partial merge or custom edits. Track these changes too, to locate the next snapshots.
            AddMergeEdit(context, settings, history, interProcessLock, content.Hash, newHash, newText);
        }
    }

    private static void AddMergeEdit(CallerContext context, InlineSnapshotSettings settings, SourceFileHistory history, FileStream interProcessLock, string oldHash, string newHash, SourceText newText)
    {
        SourceFileContent mergedContent;
        try
        {
            var bytes = File.ReadAllBytes(context.FilePath);
            if (SourceFileContent.ComputeHash(bytes) is var hash && (hash == oldHash || hash == newHash))
                return;

            mergedContent = SourceFileContent.Create(context.FilePath, bytes, settings.FileEncoding);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InlineSnapshotException)
        {
            // The snapshot is updated. The next ones are searched in the member containing the call.
            return;
        }

        history.Add(interProcessLock, newHash, mergedContent.Hash, SourceFileEdit.Create(newText, mergedContent.Text, new TextSpan(0, newText.Length), mergedContent.Text.ToString()));
    }

    /// <summary>Returns the change that writes the snapshot in the source file, or <see langword="null"/> when there is nothing to change.</summary>
    internal static TextChange? CreateEdit(CallerContext context, InlineSnapshotSettings settings, SourceFileContent content, SourceFileLineMap lineMap, string? existingValue, string? newValue, CancellationToken cancellationToken = default)
    {
        var sourceText = content.Text;
        var options = new CSharpParseOptions(preprocessorSymbols: context.GetCompilationDefines());
        var root = CSharpSyntaxTree.ParseText(sourceText, options, context.FilePath, cancellationToken).GetRoot(cancellationToken);

        var (invocationExpression, argumentExpression, isUpToDate) = FindInvocationToUpdate(context, settings.SnapshotComparer, sourceText, lineMap, root, existingValue, newValue);

        // The call was compiled with the previous snapshot, but the file already holds the new one. Another test
        // process, such as the one of another target framework, or a previous execution of the same call in a loop
        // or a theory already updated it.
        if (isUpToDate)
            return null;

        // Update node
        var indentation = settings.Indentation ?? DetectIndentation(root);
        var eol = settings.EndOfLine ?? DetectEndOfLine(sourceText);
        var startPosition = GetStartPosition(invocationExpression);

        LiteralExpressionSyntax newArgumentExpression;
        if (newValue is null)
        {
            newArgumentExpression = SyntaxFactory.LiteralExpression(SyntaxKind.NullLiteralExpression);
        }
        else
        {
            var formattedValue = CSharpStringLiteral.Create(newValue, context.FilterFormats(settings.AllowedStringFormats), indentation, startPosition, eol, settings.SnapshotComparer);
            newArgumentExpression = SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal(formattedValue, newValue));
        }

        SyntaxNode oldNode;
        SyntaxNode newNode;
        if (argumentExpression is not null)
        {
            oldNode = argumentExpression;
            newNode = newArgumentExpression
                    .WithLeadingTrivia(argumentExpression.GetLeadingTrivia())
                    .WithTrailingTrivia(argumentExpression.GetTrailingTrivia());
        }
        else
        {
            oldNode = invocationExpression;
            newNode = invocationExpression.AddArgumentListArguments(CreateArgument(context, invocationExpression, newArgumentExpression));
        }

        // Reformatting a snapshot that is already written the preferred way changes nothing. Rewriting the file would
        // still trigger a rebuild and the file watchers, and a merge tool strategy would open a diff with no difference.
        var newNodeText = newNode.ToFullString();
        if (oldNode.ToFullString() == newNodeText)
            return null;

        return new TextChange(oldNode.FullSpan, newNodeText);
    }

    /// <summary>
    /// Returns the directory of the lock files and of the temporary copies of the source files. All the test processes of a
    /// user share it, and no other user can access it.
    /// </summary>
    private static FullPath GetTemporaryDirectory()
    {
        // Windows and macOS have a temporary folder per user, while all the users of a Linux machine share /tmp
        var name = "Meziantou.Framework.InlineSnapshotTesting";
        if (!OperatingSystem.IsWindows())
        {
            name += string.Create(CultureInfo.InvariantCulture, $"-{TemporaryPaths.GetCurrentUserId()}");
        }

        var path = FullPath.GetTempPath() / name;
        EnsureTemporaryDirectory(path);
        return path;
    }

    /// <summary>Creates the directory, or checks that only the current user can change its content.</summary>
    internal static void EnsureTemporaryDirectory(FullPath path)
    {
        try
        {
            TemporaryPaths.EnsureRootDirectory(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InlineSnapshotException($"""
                Cannot use the temporary folder '{path}', which holds the copies of the source files to update: it cannot be created, or it is not a folder that only the current user can access.
                Delete it, or set the temporary folder of the process to a folder of the current user, for instance with the TMPDIR environment variable.
                """, ex);
        }
    }

    /// <summary>
    /// Returns a path in a directory of its own, so the temporary file keeps the name of the source file, which is what a
    /// merge tool shows. The files a merge tool strategy leaves behind are deleted once they are old enough.
    /// </summary>
    private static FullPath CreateTemporaryFilePath(FullPath temporaryDirectory, FullPath sourceFilePath)
    {
        var root = temporaryDirectory / "files";
        if (Interlocked.Exchange(ref s_staleTemporaryFilesDeleted, 1) == 0)
        {
            DeleteStaleTemporaryFiles(root);
        }

        return root / Guid.NewGuid().ToString("N") / sourceFilePath.Name;
    }

    /// <summary>
    /// A merge tool that does not block the test can still show a temporary file after the test process exits, so these
    /// files cannot be deleted when the process exits. The ones that have not been written for a day are deleted instead.
    /// </summary>
    internal static void DeleteStaleTemporaryFiles(FullPath root)
    {
        try
        {
            var directory = new DirectoryInfo(root);
            if (!directory.Exists)
                return;

            var threshold = DateTime.UtcNow - StaleTemporaryFileAge;
            foreach (var subdirectory in directory.EnumerateDirectories())
            {
                try
                {
                    var files = subdirectory.GetFiles();
                    var lastWriteTime = files.Select(file => file.LastWriteTimeUtc).Append(subdirectory.LastWriteTimeUtc).Max();
                    if (lastWriteTime >= threshold)
                        continue;

                    foreach (var file in files)
                    {
                        file.TrySetReadOnly(false);
                    }

                    subdirectory.Delete(recursive: true);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static FileStream AcquireInterProcessLock(FullPath temporaryDirectory, FullPath filePath)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(filePath.Value)));
        var lockPath = temporaryDirectory / (hash + ".lock");

        // The lock file is never deleted: deleting it while another process waits for it would let that process lock a
        // new file while a third one still holds the deleted one.
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                // The file also holds the edits of the source file, which must be written before the lock is released
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, bufferSize: 0);
            }
            catch (IOException ex) when (ex is not DirectoryNotFoundException)
            {
                if (stopwatch.Elapsed >= InterProcessLockTimeout)
                {
                    throw new InlineSnapshotException($"""
                        Cannot update '{filePath}': another process has been updating it for more than {InterProcessLockTimeout.TotalMinutes} minutes.
                        It may be another test process waiting for a merge tool started with '{nameof(SnapshotUpdateStrategy)}.{nameof(SnapshotUpdateStrategy.MergeToolSync)}' to close.
                        Lock file: {lockPath}
                        """, ex);
                }

                Thread.Sleep(50);
            }
        }
    }

    /// <summary>Finds the call to update, and reports whether its snapshot already holds <paramref name="newValue"/>.</summary>
    private static (InvocationExpressionSyntax Invocation, ExpressionSyntax? Argument, bool IsUpToDate) FindInvocationToUpdate(CallerContext context, SnapshotComparer comparer, SourceText sourceText, SourceFileLineMap lineMap, SyntaxNode root, string? existingValue, string? newValue)
    {
        // The line comes from the build, while the file may have been edited since. The line may now hold a call of
        // another member with the same snapshot, so only the calls of the member that made the call are candidates.
        var (invocations, callerMembers) = FindInvocationsAndCallerMembers(context, root);
        var candidates = FindInvocationsOnLine(context, lineMap, sourceText, root, invocations, callerMembers);

        var result = lineMap.Accuracy is SourceFileLineMapAccuracy.Unknown
            ? FindInvocationInMember(context, comparer, invocations, callerMembers, candidates, existingValue, newValue)
            : FindInvocationOnLine(context, comparer, lineMap, invocations, callerMembers, candidates, existingValue, newValue);

        return result ?? throw CreateInvocationNotFoundException(context, lineMap, candidates, existingValue);
    }

    /// <summary>Returns the calls that are on the line of the compiled call, in the current version of the file.</summary>
    private static List<InvocationExpressionSyntax> FindInvocationsOnLine(CallerContext context, SourceFileLineMap lineMap, SourceText sourceText, SyntaxNode root, List<InvocationExpressionSyntax> invocations, HashSet<SyntaxNode>? callerMembers)
    {
        // [CallerLineNumber] reports the line of the method name, which is not the first line of a multi-line call
        if (lineMap.MapLine(context.LineNumber - 1) is not { } lines)
            return [];

        var invocationsOnLine = invocations.FindAll(invocation =>
        {
            var line = sourceText.Lines.GetLineFromPosition(GetMethodNameToken(invocation).SpanStart).LineNumber;
            return line >= lines.First && line <= lines.Last;
        });

        var candidates = invocationsOnLine.FindAll(invocation => IsLineCandidate(callerMembers, invocation));

        // Nothing moved the call, so it is on the line even if its member cannot be matched from the syntax
        if (candidates.Count == 0 && lineMap.Accuracy is SourceFileLineMapAccuracy.Exact)
        {
            candidates = invocationsOnLine;
        }

        // Several calls on the same line: keep the ones in the statement the PDB attributes the call to. A lambda of this
        // statement has its own statements.
        if (candidates.Count > 1 && TryGetSequencePointNode(context, lineMap, sourceText, root) is { } sequencePointNode)
        {
            var inStatement = candidates.FindAll(candidate =>
                sequencePointNode.Span.Contains(candidate.Span) &&
                !candidate.AncestorsAndSelf().TakeWhile(ancestor => ancestor != sequencePointNode).Any(ancestor => ancestor is AnonymousFunctionExpressionSyntax));
            if (inStatement.Count > 0)
            {
                candidates = inStatement;
            }
        }

        return candidates;
    }

    /// <summary>Finds the call when the edits of the file are known, so that the call is on the line it was compiled on, moved by these edits.</summary>
    private static (InvocationExpressionSyntax Invocation, ExpressionSyntax? Argument, bool IsUpToDate)? FindInvocationOnLine(CallerContext context, SnapshotComparer comparer, SourceFileLineMap lineMap, List<InvocationExpressionSyntax> invocations, HashSet<SyntaxNode>? callerMembers, List<InvocationExpressionSyntax> candidates, string? existingValue, string? newValue)
    {
        var isExact = lineMap.Accuracy is SourceFileLineMapAccuracy.Exact;
        if (TryFindUniqueMatch(context, candidates, existingValue, out var match))
        {
            if (!isExact)
            {
                EnsureCallerMemberIsUnambiguous(context, callerMembers, invocations, match.Invocation, existingValue);
            }

            return (match.Invocation, match.Argument, IsUpToDate: false);
        }

        // The snapshot on the expected line already holds the new value. It is checked before searching the member for
        // the previous value, which could belong to another call that still has to be updated.
        if (TryFindFirstMatch(context, candidates, newValue, comparer, out match))
        {
            if (!isExact)
            {
                EnsureCallerMemberIsUnambiguous(context, callerMembers, invocations, match.Invocation, newValue);
            }

            return (match.Invocation, match.Argument, IsUpToDate: true);
        }

        // This is the call to update, but its snapshot cannot be replaced. Another call of the member with the same snapshot
        // is not the one that failed.
        if (candidates.Count > 0 && (isExact || candidates.TrueForAll(candidate => GetNonLiteralSnapshot(context, candidate) is not null)))
            return null;

        // The call is not where it is expected. The file may have been edited since the build, by the user, by another
        // test process, or by a merge tool. Search the whole member for a unique call whose snapshot is the expected one.
        var memberInvocations = invocations.FindAll(invocation => !candidates.Contains(invocation) && IsInCallerMember(callerMembers, invocation));
        if (TryFindUniqueMatch(context, memberInvocations, existingValue, out match))
            return (match.Invocation, match.Argument, IsUpToDate: false);

        if (TryFindFirstMatch(context, memberInvocations, newValue, comparer, out match))
            return (match.Invocation, match.Argument, IsUpToDate: true);

        return null;
    }

    /// <summary>
    /// Finds the call when the file changed in an unknown way since the build. The call on the recorded line may be another
    /// one that has the same snapshot, so the calls of the member are candidates whatever their line. The user may also have
    /// moved the calls, so their order does not tell them apart.
    /// </summary>
    private static (InvocationExpressionSyntax Invocation, ExpressionSyntax? Argument, bool IsUpToDate)? FindInvocationInMember(CallerContext context, SnapshotComparer comparer, List<InvocationExpressionSyntax> invocations, HashSet<SyntaxNode>? callerMembers, List<InvocationExpressionSyntax> lineCandidates, string? existingValue, string? newValue)
    {
        // The snapshot is only written in another format, so it does not matter if the call is another one
        var isSameSnapshot = existingValue == newValue || comparer.AreEqual(comparer.NormalizeValue(newValue), comparer.NormalizeValue(existingValue));
        if (isSameSnapshot && lineCandidates.Count == 1 && TryFindUniqueMatch(context, lineCandidates, existingValue, out var match))
            return (match.Invocation, match.Argument, IsUpToDate: false);

        var members = invocations.FindAll(invocation => IsLineCandidate(callerMembers, invocation));
        var existingMatches = FindMatches(context, members, existingValue);
        var newMatches = isSameSnapshot ? [] : FindMatches(context, members, newValue, comparer);
        if (existingMatches.Count == 0 && newMatches.Count == 0)
            return null;

        // The value of an expression, such as a constant, is unknown, so a call that has one may also be the one that failed
        if (!members.Exists(member => GetNonLiteralSnapshot(context, member) is not null))
        {
            // None of the calls has the previous value: whichever is the call, there is nothing to update
            if (existingMatches.Count == 0)
                return (newMatches[0].Invocation, newMatches[0].Argument, IsUpToDate: true);

            if (existingMatches.Count == 1 && newMatches.Count == 0)
                return (existingMatches[0].Invocation, existingMatches[0].Argument, IsUpToDate: false);
        }

        throw new InlineSnapshotException($"""
            Cannot tell which call to '{context.MethodName}' to update in {context.FilePath}: the file changed since the project was built, and several calls may be the one of line {context.LineNumber}, whose snapshot is <{existingValue}>.
            Rebuild the project and run the test again.
            """);
    }

    private static InlineSnapshotException CreateInvocationNotFoundException(CallerContext context, SourceFileLineMap lineMap, List<InvocationExpressionSyntax> candidates, string? existingValue)
    {
        if (candidates.Count == 0)
        {
            return new InlineSnapshotException($"""
                Cannot find the call to '{context.MethodName}' at {context.FilePath}:line {context.LineNumber} whose snapshot is <{existingValue}>.
                The source file was probably modified after the project was built. Rebuild the project and run the test again.
                """);
        }

        if (GetNonLiteralSnapshot(context, candidates[0]) is { } expression)
        {
            return new InlineSnapshotException($"""
                Cannot update the snapshot of the call to '{context.MethodName}' at {context.FilePath}:line {context.LineNumber}: the snapshot is the expression '{expression}', and only a string literal or null can be updated.
                Write the snapshot as a string literal in the call, or update the expression yourself.
                If the call is in a helper method that receives the snapshot, decorate the method with [{nameof(InlineSnapshotAssertionAttribute)}] and forward the caller information to update the call to the helper.
                """);
        }

        TryMatchArgument(context, candidates[0], existingValue, out _, out var actualValue);
        var reason = lineMap.Accuracy is SourceFileLineMapAccuracy.Exact
            ? "Another execution of the call, such as the one of another target framework or another iteration of a loop, already updated it with a different value. The value must be the same for all the executions of the call."
            : "The source file was probably modified after the project was built. Rebuild the project and run the test again.";
        return new InlineSnapshotException($"""
            Cannot update the snapshot of the call to '{context.MethodName}' at {context.FilePath}:line {context.LineNumber}: the snapshot in the source file is not the one the test ran with.
              - Snapshot the test ran with: <{existingValue}>
              - Snapshot in the source file: <{actualValue}>
            {reason}
            """);
    }

    /// <summary>
    /// Returns the calls of the method, and the declarations of the members that may have made the call, or
    /// <see langword="null"/> when the caller member is unknown, such as a constructor or top-level statements. Several
    /// members match when the name, the type and the number of parameters do not tell them apart, such as overloads with
    /// as many parameters. Both are found in a single walk of the tree.
    /// </summary>
    private static (List<InvocationExpressionSyntax> Invocations, HashSet<SyntaxNode>? CallerMembers) FindInvocationsAndCallerMembers(CallerContext context, SyntaxNode root)
    {
        var invocations = new List<InvocationExpressionSyntax>();
        var callerMembers = context.CallerMemberName is null ? null : new HashSet<SyntaxNode>();
        foreach (var node in root.DescendantNodes())
        {
            if (node is InvocationExpressionSyntax invocation)
            {
                if (IsInvocationOf(invocation, context.MethodName))
                {
                    invocations.Add(invocation);
                }
            }
            else if (callerMembers is not null && IsCallerMember(context, node))
            {
                callerMembers.Add(node);
            }
        }

        return (invocations, callerMembers);
    }

    /// <summary>
    /// A call on the recorded line is a candidate when it is in the caller member. When the file declares no member
    /// matching the caller, which happens for member kinds that cannot be matched from the syntax, the line is trusted.
    /// </summary>
    private static bool IsLineCandidate(HashSet<SyntaxNode>? callerMembers, SyntaxNode node) => callerMembers is null or { Count: 0 } || GetCallerMember(callerMembers, node) is not null;

    private static bool IsInCallerMember(HashSet<SyntaxNode>? callerMembers, SyntaxNode node) => callerMembers is null || GetCallerMember(callerMembers, node) is not null;

    private static SyntaxNode? GetCallerMember(HashSet<SyntaxNode> callerMembers, SyntaxNode node) => node.Ancestors().FirstOrDefault(callerMembers.Contains);

    /// <summary>
    /// The recorded line only identifies the call when no other member that may have made the call holds a matching
    /// snapshot. Otherwise, a stale line would update a call of the wrong member, so the update is refused.
    /// </summary>
    private static void EnsureCallerMemberIsUnambiguous(CallerContext context, HashSet<SyntaxNode>? callerMembers, List<InvocationExpressionSyntax> invocations, InvocationExpressionSyntax match, string? value)
    {
        if (callerMembers is not { Count: > 1 })
            return;

        var matchMember = GetCallerMember(callerMembers, match);
        foreach (var invocation in invocations)
        {
            var member = GetCallerMember(callerMembers, invocation);
            if (member is not null && member != matchMember && TryMatchArgument(context, invocation, value, out _, out _))
            {
                throw new InlineSnapshotException($"""
                    Cannot tell which call to '{context.MethodName}' to update in {context.FilePath}: several members named '{context.CallerMemberName}' contain a call whose snapshot is <{value}>, and the file may have changed since the build.
                    Rebuild the project and run the test again, or rename one of the members.
                    """);
            }
        }
    }

    /// <param name="comparer">
    /// The comparer to compare the snapshots with, or <see langword="null"/> to compare them exactly. The value that was compiled
    /// is the one of the file, while the literal that was written for a new value may have other line endings.
    /// </param>
    private static List<(InvocationExpressionSyntax Invocation, ExpressionSyntax? Argument)> FindMatches(CallerContext context, List<InvocationExpressionSyntax> invocations, string? value, SnapshotComparer? comparer = null)
    {
        var result = new List<(InvocationExpressionSyntax Invocation, ExpressionSyntax? Argument)>();
        foreach (var invocation in invocations)
        {
            if (TryMatchArgument(context, invocation, value, out var argument, out _, comparer))
            {
                result.Add((invocation, argument));
            }
        }

        return result;
    }

    private static bool TryFindFirstMatch(CallerContext context, List<InvocationExpressionSyntax> invocations, string? value, SnapshotComparer comparer, out (InvocationExpressionSyntax Invocation, ExpressionSyntax? Argument) match)
    {
        var matches = FindMatches(context, invocations, value, comparer);
        match = matches.Count > 0 ? matches[0] : default;
        return matches.Count > 0;
    }

    private static bool TryFindUniqueMatch(CallerContext context, List<InvocationExpressionSyntax> invocations, string? value, out (InvocationExpressionSyntax Invocation, ExpressionSyntax? Argument) match)
    {
        var matches = FindMatches(context, invocations, value);
        if (matches.Count > 1)
        {
            throw new InlineSnapshotException($"""
                Cannot tell which call to '{context.MethodName}' to update in {context.FilePath}: several calls near line {context.LineNumber} have the snapshot <{value}>.
                Write each call on its own line. If the source file was modified after the project was built, rebuild the project and run the test again.
                """);
        }

        match = matches.Count > 0 ? matches[0] : default;
        return matches.Count > 0;
    }

    /// <summary>Returns the outermost node starting where the PDB sequence point of the call starts, typically the statement.</summary>
    private static SyntaxNode? TryGetSequencePointNode(CallerContext context, SourceFileLineMap lineMap, SourceText sourceText, SyntaxNode root)
    {
        if (context.SequencePointLineNumber <= 0 || context.SequencePointColumnNumber <= 0)
            return null;

        if (lineMap.MapPosition(new LinePosition(context.SequencePointLineNumber - 1, context.SequencePointColumnNumber - 1)) is not { } linePosition || linePosition.Line >= sourceText.Lines.Count)
            return null;

        var line = sourceText.Lines[linePosition.Line];
        var position = line.Start + linePosition.Character;
        if (position >= line.End)
            return null;

        var token = root.FindToken(position);
        if (token.SpanStart != position)
            return null;

        SyntaxNode? result = null;
        for (var node = token.Parent; node is not null && node.SpanStart == position && node is not CompilationUnitSyntax; node = node.Parent)
        {
            result = node;
        }

        return result;
    }

    private static bool IsCallerMember(CallerContext context, SyntaxNode node)
    {
        var callerMemberName = context.CallerMemberName;
        var isCallerMember = node switch
        {
            MethodDeclarationSyntax method => method.Identifier.ValueText == callerMemberName && HasCallerParameterCount(context, method),
            LocalFunctionStatementSyntax localFunction => localFunction.Identifier.ValueText == callerMemberName,
            PropertyDeclarationSyntax property => IsAccessorOf(property.Identifier.ValueText, callerMemberName),
            EventDeclarationSyntax @event => IsAccessorOf(@event.Identifier.ValueText, callerMemberName),

            // The name of an indexer can be changed with [IndexerName], so any indexer may declare the accessor
            IndexerDeclarationSyntax => callerMemberName is not null && (callerMemberName.StartsWith("get_", StringComparison.Ordinal) || callerMemberName.StartsWith("set_", StringComparison.Ordinal)),
            OperatorDeclarationSyntax or ConversionOperatorDeclarationSyntax => callerMemberName is not null && callerMemberName.StartsWith("op_", StringComparison.Ordinal),
            DestructorDeclarationSyntax => callerMemberName == "Finalize",
            _ => false,
        };

        // A local function is declared in a member, not in a type
        if (!isCallerMember || node is LocalFunctionStatementSyntax || context.CallerTypeName is null)
            return isCallerMember;

        return GetDeclaringTypeName(node) is not { } typeName || typeName == context.CallerTypeName;

        static bool IsAccessorOf(string memberName, string? methodName)
        {
            if (methodName is null)
                return false;

            var separator = methodName.IndexOf('_', StringComparison.Ordinal);
            return separator > 0 && methodName.AsSpan(separator + 1).SequenceEqual(memberName);
        }

        static bool HasCallerParameterCount(CallerContext context, MethodDeclarationSyntax method)
        {
            // The method compiled for an extension block member also receives the receiver as a parameter
            if (context.CallerParameterCount < 0 || method.Parent is ExtensionBlockDeclarationSyntax)
                return true;

            return method.ParameterList.Parameters.Count == context.CallerParameterCount;
        }

        // Members of an extension block are compiled into the static class declaring the block
        static string? GetDeclaringTypeName(SyntaxNode node) => node.Ancestors()
            .OfType<BaseTypeDeclarationSyntax>()
            .FirstOrDefault(type => type is not ExtensionBlockDeclarationSyntax)?.Identifier.ValueText;
    }

    private static bool IsInvocationOf(InvocationExpressionSyntax invocation, string methodName)
    {
        var token = GetMethodNameToken(invocation);
        return token.ValueText == methodName;
    }

    private static SyntaxToken GetMethodNameToken(InvocationExpressionSyntax invocation)
    {
        return invocation.Expression switch
        {
            // Dummy.MethodName(), Dummy.MethodName<T>()
            MemberAccessExpressionSyntax memberAccess => memberAccess.Name.Identifier,

            // Dummy?.MethodName()
            MemberBindingExpressionSyntax memberBinding => memberBinding.Name.Identifier,

            // MethodName(), MethodName<T>()
            SimpleNameSyntax name => name.Identifier,
            _ => default,
        };
    }

    /// <summary>
    /// Returns the argument indexes that may hold the snapshot, the most likely first. An extension method called with
    /// the extension syntax does not receive its first parameter as an argument. Without a semantic model, the receiver
    /// is classified from the syntax: when it cannot be told whether it is a value or the type declaring the method, both
    /// indexes are returned.
    /// </summary>
    private static int[] GetArgumentIndexes(CallerContext context, InvocationExpressionSyntax invocation)
    {
        if (!context.IsExtensionMethod || context.ParameterIndex == 0)
            return [context.ParameterIndex];

        var extensionSyntaxIndex = context.ParameterIndex - 1;
        return invocation.Expression switch
        {
            MemberBindingExpressionSyntax => [extensionSyntaxIndex],
            MemberAccessExpressionSyntax memberAccess => GetReceiverKind(memberAccess.Expression, context.DeclaringTypeName) switch
            {
                ReceiverKind.Value => [extensionSyntaxIndex],
                ReceiverKind.DeclaringType => [context.ParameterIndex],
                _ => [extensionSyntaxIndex, context.ParameterIndex],
            },

            // A classic extension method has no implicit receiver, so a call without one is a static call. Inside an
            // extension block, the receiver parameter may be implicit.
            _ when invocation.Ancestors().Any(ancestor => ancestor is ExtensionBlockDeclarationSyntax) => [context.ParameterIndex, extensionSyntaxIndex],
            _ => [context.ParameterIndex],
        };
    }

    private static ReceiverKind GetReceiverKind(ExpressionSyntax receiver, string? declaringTypeName)
    {
        switch (receiver)
        {
            case IdentifierNameSyntax identifier:
                var name = identifier.Identifier.ValueText;
                if (name == declaringTypeName)
                    return ReceiverKind.DeclaringType;

                var root = identifier.SyntaxTree.GetRoot();

                // A local, a parameter or a member with the same name hides the alias
                var declaresValue = DeclaresValue(root, name);
                if (FindAliasTarget(identifier, name) is { } aliasTarget)
                    return !declaresValue && GetRightmostName(aliasTarget) == declaringTypeName ? ReceiverKind.DeclaringType : ReceiverKind.Unknown;

                // The name may also be an alias declared in another file, such as a global using
                return declaresValue && !DeclaresType(root, name) ? ReceiverKind.Value : ReceiverKind.Unknown;

            // Namespace.Type, Type.NestedType, or value.Member: only the type declaring the method can be the
            // receiver of the static call, and an alias cannot be qualified
            case MemberAccessExpressionSyntax memberAccess:
                return memberAccess.Name.Identifier.ValueText == declaringTypeName ? ReceiverKind.DeclaringType : ReceiverKind.Value;

            // global::Type, extern_alias::Type
            case AliasQualifiedNameSyntax aliasQualified:
                return aliasQualified.Name.Identifier.ValueText == declaringTypeName ? ReceiverKind.DeclaringType : ReceiverKind.Unknown;

            case GenericNameSyntax or PredefinedTypeSyntax:
                return ReceiverKind.Unknown;

            // Literals, invocations, object creations, this, parenthesized expressions, and so on
            default:
                return ReceiverKind.Value;
        }

        static TypeSyntax? FindAliasTarget(SyntaxNode node, string name)
        {
            foreach (var ancestor in node.Ancestors())
            {
                var usings = ancestor switch
                {
                    CompilationUnitSyntax compilationUnit => compilationUnit.Usings,
                    BaseNamespaceDeclarationSyntax @namespace => @namespace.Usings,
                    _ => default,
                };

                foreach (var usingDirective in usings)
                {
                    if (usingDirective.Alias?.Name.Identifier.ValueText == name)
                        return usingDirective.NamespaceOrType;
                }
            }

            return null;
        }

        static string? GetRightmostName(TypeSyntax type)
        {
            var name = type switch
            {
                QualifiedNameSyntax qualified => qualified.Right,
                AliasQualifiedNameSyntax aliasQualified => aliasQualified.Name,
                SimpleNameSyntax simple => simple,
                _ => null,
            };

            return name is IdentifierNameSyntax identifier ? identifier.Identifier.ValueText : null;
        }

        static bool DeclaresValue(SyntaxNode root, string name)
        {
            return root.DescendantNodes().Any(node => node switch
            {
                VariableDeclaratorSyntax variable => variable.Identifier.ValueText == name,
                ParameterSyntax parameter => parameter.Identifier.ValueText == name,
                SingleVariableDesignationSyntax designation => designation.Identifier.ValueText == name,
                ForEachStatementSyntax forEach => forEach.Identifier.ValueText == name,
                CatchDeclarationSyntax catchDeclaration => catchDeclaration.Identifier.ValueText == name,
                PropertyDeclarationSyntax property => property.Identifier.ValueText == name,
                EventDeclarationSyntax @event => @event.Identifier.ValueText == name,
                FromClauseSyntax from => from.Identifier.ValueText == name,
                LetClauseSyntax let => let.Identifier.ValueText == name,
                JoinClauseSyntax join => join.Identifier.ValueText == name,
                JoinIntoClauseSyntax joinInto => joinInto.Identifier.ValueText == name,
                QueryContinuationSyntax continuation => continuation.Identifier.ValueText == name,
                _ => false,
            });
        }

        static bool DeclaresType(SyntaxNode root, string name)
        {
            return root.DescendantNodes().Any(node => node switch
            {
                BaseTypeDeclarationSyntax type => type.Identifier.ValueText == name,
                DelegateDeclarationSyntax @delegate => @delegate.Identifier.ValueText == name,
                _ => false,
            });
        }
    }

    /// <summary>Finds the argument holding the snapshot and reports whether it matches the value the method received.</summary>
    /// <param name="argumentExpression">The argument holding the snapshot, or <see langword="null"/> when the argument is omitted.</param>
    private static bool TryMatchArgument(CallerContext context, InvocationExpressionSyntax invocation, string? existingValue, out ExpressionSyntax? argumentExpression, out string? actualValue, SnapshotComparer? comparer = null)
    {
        var arguments = invocation.ArgumentList.Arguments;
        foreach (var argument in arguments)
        {
            if (argument.NameColon is { Name.Identifier.ValueText: var name } && name == context.ParameterName)
            {
                argumentExpression = argument.Expression;
                return ExpressionSyntaxMatchesValue(argument.Expression, existingValue, comparer, out actualValue);
            }
        }

        argumentExpression = null;
        actualValue = null;
        var found = false;
        var isMostLikelyIndex = true;
        foreach (var index in GetArgumentIndexes(context, invocation))
        {
            if (index < arguments.Count && arguments[index].NameColon is null)
            {
                if (ExpressionSyntaxMatchesValue(arguments[index].Expression, existingValue, comparer, out var value))
                {
                    // Updating the wrong one would change the input of the test instead of its snapshot
                    if (found)
                    {
                        throw new InlineSnapshotException($"""
                            Cannot tell which argument of the call to '{context.MethodName}' holds the snapshot: it cannot be told from the syntax whether the call uses the extension syntax, and two arguments hold <{existingValue}>.
                            Name the argument ({context.ParameterName}: ...) to update it.
                            """);
                    }

                    argumentExpression = arguments[index].Expression;
                    actualValue = value;
                    found = true;
                }
                else if (isMostLikelyIndex)
                {
                    actualValue = value;
                }
            }
            else if (!found && (existingValue is null || existingValue == context.ParameterDefaultValue))
            {
                // The argument is omitted, so the method received the default value of the parameter
                actualValue = existingValue;
                return true;
            }

            isMostLikelyIndex = false;
        }

        return found;
    }

    private static ArgumentSyntax CreateArgument(CallerContext context, InvocationExpressionSyntax invocation, ExpressionSyntax expression)
    {
        var arguments = invocation.ArgumentList.Arguments;
        var argument = SyntaxFactory.Argument(expression);

        // A positional argument only binds to the snapshot parameter when every parameter before it has an argument.
        // Otherwise, it would silently bind to another optional parameter.
        // When the index depends on whether the call uses the extension syntax, a named argument binds either way.
        var indexes = GetArgumentIndexes(context, invocation);
        if (indexes.Length > 1 || indexes[0] != arguments.Count || arguments.Any(existingArgument => existingArgument.NameColon is not null))
        {
            argument = argument.WithNameColon(SyntaxFactory.NameColon(SyntaxFactory.IdentifierName(context.ParameterName)).WithTrailingTrivia(SyntaxFactory.Space));
        }

        return arguments.Count > 0 ? argument.WithLeadingTrivia(SyntaxFactory.Space) : argument;
    }

    private static int GetStartPosition(InvocationExpressionSyntax invocationExpression)
    {
        var line = invocationExpression.Expression.GetLocation().GetLineSpan().EndLinePosition.Line;
        var lineText = invocationExpression.SyntaxTree.GetText().Lines[line].ToString();
        return lineText.Length - lineText.AsSpan().TrimStart().Length;
    }

    /// <summary>Returns the expression holding the snapshot when it is not a literal, which is the only expression that can be updated.</summary>
    private static ExpressionSyntax? GetNonLiteralSnapshot(CallerContext context, InvocationExpressionSyntax invocation)
    {
        var arguments = invocation.ArgumentList.Arguments;
        if (arguments.FirstOrDefault(argument => argument.NameColon?.Name.Identifier.ValueText == context.ParameterName) is { } namedArgument)
            return IsLiteral(namedArgument.Expression) ? null : namedArgument.Expression;

        // Several arguments may hold the snapshot when the receiver is unknown. One of the others may be the input of the test.
        ExpressionSyntax? result = null;
        foreach (var index in GetArgumentIndexes(context, invocation))
        {
            if (index >= arguments.Count || arguments[index].NameColon is not null || IsLiteral(arguments[index].Expression))
                return null;

            result ??= arguments[index].Expression;
        }

        return result;

        static bool IsLiteral(ExpressionSyntax expression) => expression.IsKind(SyntaxKind.NullLiteralExpression) || expression.IsKind(SyntaxKind.StringLiteralExpression);
    }

    private static bool ExpressionSyntaxMatchesValue(ExpressionSyntax? expression, string? value, SnapshotComparer? comparer, out string? actualValue)
    {
        if (expression is not null)
        {
            if (expression.IsKind(SyntaxKind.NullLiteralExpression))
            {
                actualValue = null;
                return actualValue == value || (comparer is not null && comparer.AreEqual(comparer.NormalizeValue(value), comparer.NormalizeValue(actualValue)));
            }
            else if (expression.IsKind(SyntaxKind.StringLiteralExpression))
            {
                var literalExpression = (LiteralExpressionSyntax)expression;
                actualValue = (string?)literalExpression.Token.Value;
                return actualValue == value || (comparer is not null && comparer.AreEqual(comparer.NormalizeValue(value), comparer.NormalizeValue(actualValue)));
            }
        }

        actualValue = null;
        return false;
    }

    /// <summary>
    /// Returns the whitespace at the start of the first indented line. The lines that do not start with a token, such as the
    /// ones of a comment or of a multi-line string, may be aligned differently.
    /// </summary>
    internal static string DetectIndentation(SyntaxNode root)
    {
        foreach (var token in root.DescendantTokens())
        {
            // The trailing whitespace of a line belongs to the last token of the line, so the leading one starts a line
            if (token.Span.IsEmpty || token.LeadingTrivia is not [.., var trivia] || !trivia.IsKind(SyntaxKind.WhitespaceTrivia) || !IsStartOfLine(token.LeadingTrivia))
                continue;

            var whitespace = trivia.ToString();
            var length = whitespace.AsSpan().IndexOfAnyExcept(whitespace[0]);
            if (whitespace[0] is ' ' or '\t')
                return length < 0 ? whitespace : whitespace[..length];
        }

        // Fallback
        return "    ";

        // The whitespace that follows a comment is not an indentation
        static bool IsStartOfLine(SyntaxTriviaList trivia)
        {
            return trivia.Count < 2 || trivia[^2].IsKind(SyntaxKind.EndOfLineTrivia) || trivia[^2].IsDirective || trivia[^2].IsKind(SyntaxKind.DisabledTextTrivia) || trivia[^2].IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia);
        }
    }

    internal static string DetectEndOfLine(SourceText sourceText)
    {
        foreach (var line in sourceText.Lines)
        {
            var span = line.SpanIncludingLineBreak;
            if (span.Length == 0)
                continue;

            if (span.Length >= 2 && sourceText[span.End - 2] == '\r' && sourceText[span.End - 1] == '\n')
                return "\r\n";

            if (span.Length >= 1 && sourceText[span.End - 1] == '\n')
                return "\n";
        }

        return Environment.NewLine;
    }

    private enum ReceiverKind
    {
        Unknown,
        Value,
        DeclaringType,
    }

    private sealed class SourceFile
    {
        public Lock Lock { get; } = new();

        /// <summary>The temporary copy of the file, which the strategies that reuse it keep between the updates.</summary>
        public FullPath? TemporaryPath { get; set; }

        public SourceFileHistory History { get; } = new();
    }
}
