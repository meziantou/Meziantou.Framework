using Meziantou.Framework.DependencyScanning.Internals;
using Meziantou.Framework.Language;
using Meziantou.Framework.Language.Json;
using JsonPathExpression = Meziantou.Framework.Json.JsonPath;

namespace Meziantou.Framework.DependencyScanning;

internal sealed class JsonLocation : Location
{
    internal JsonLocation(ScanFileContext context, string jsonPath)
        : this(context.FileSystem, context.FullPath, jsonPath, -1, -1)
    {
    }

    internal JsonLocation(ScanFileContext context, string jsonPath, int column, int length)
        : this(context.FileSystem, context.FullPath, jsonPath, column, length)
    {

    }

    internal JsonLocation(IFileSystem fileSystem, string filePath, string jsonPath, int column, int length)
        : base(fileSystem, filePath)
    {
        JsonPath = jsonPath;
        StartPosition = column;
        Length = length;
    }

    public string JsonPath { get; }
    public int StartPosition { get; set; }
    public int Length { get; private set; }

    public override bool IsUpdatable => CanWriteFile;

    private protected override bool TracksWrittenValue => true;

    protected internal override async Task UpdateCoreAsync(string? oldValue, string newValue, CancellationToken cancellationToken)
    {
        // JSON can only write half of a surrogate pair as an escape sequence, and the file could not be read back
        if (ContainsLoneSurrogate(newValue))
            throw new ArgumentException("The new value contains an unpaired surrogate", nameof(newValue));

        if (oldValue is null)
            throw new DependencyScannerException("The value expected at the location is unknown, so the file cannot be updated safely. Provide the expected value.");

        var stream = FileSystem.OpenReadWrite(FilePath);
        try
        {
            var file = await StreamUtilities.ReadForUpdateAsync(stream, isXml: false, cancellationToken).ConfigureAwait(false);
            var syntaxTree = JsonSyntaxTree.ParseText(file.Text);
            var updatedContent = ReplaceValue(syntaxTree, oldValue, newValue).ToFullString();
            await StreamUtilities.WriteForUpdateAsync(stream, file, updatedContent, cancellationToken).ConfigureAwait(false);

            if (StartPosition >= 0)
            {
                Length = newValue.Length;
            }

            SetCurrentValue(newValue);
            NotifyValueReplaced(Math.Max(0, StartPosition), oldValue, newValue);
        }
        finally
        {
            await stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    public override string ToString()
    {
        return string.Create(CultureInfo.InvariantCulture, $"{FilePath}:{JsonPath}");
    }

    private bool HoldsValue(string currentValue, string value)
    {
        if (StartPosition < 0)
            return string.Equals(currentValue, value, StringComparison.Ordinal);

        return StartPosition <= currentValue.Length && currentValue.AsSpan(StartPosition).StartsWith(value, StringComparison.Ordinal);
    }

    private protected override void OnValueReplaced(Location other, int start, string oldValue, string newValue)
    {
        if (other is not JsonLocation location ||
            !string.Equals(location.JsonPath, JsonPath, StringComparison.Ordinal) ||
            !string.Equals(location.FilePath, FilePath, StringComparison.Ordinal))
        {
            return;
        }

        if (TryFollowValue(Math.Max(0, StartPosition), start, oldValue, newValue))
        {
            if (StartPosition >= 0)
            {
                Length = newValue.Length;
            }
        }
        else if (StartPosition >= start + oldValue.Length)
        {
            StartPosition += newValue.Length - oldValue.Length;
        }
    }

    private static bool ContainsLoneSurrogate(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (!char.IsSurrogate(value[i]))
                continue;

            if (i + 1 >= value.Length || !char.IsSurrogatePair(value[i], value[i + 1]))
                return true;

            i++;
        }

        return false;
    }

    private JsonStringSyntax? FindString(JsonSyntaxTree syntaxTree)
    {
        if (!JsonPathExpression.TryParse(JsonPath, out var path) || path.EvaluateValue(syntaxTree) is not JsonStringSyntax node)
            return null;

        // The scan does not report the values under a name that an object holds twice, as only one of them is used
        for (SyntaxNode? current = node; current is not null; current = current.Parent)
        {
            if (current is JsonMemberSyntax { Parent: JsonObjectSyntax parent } member && parent.Members.Count(other => string.Equals(other.Name, member.Name, StringComparison.Ordinal)) > 1)
                return null;
        }

        return node;
    }

    private JsonDocumentSyntax ReplaceValue(JsonSyntaxTree syntaxTree, string oldValue, string newValue)
    {
        var stringNode = FindString(syntaxTree) ?? throw new DependencyScannerException("Dependency not found. File was probably modified since last scan.");
        var currentValue = stringNode.Value;

        // The locations that share the string follow the updates of each other, so the value is never searched elsewhere
        if (!HoldsValue(currentValue, oldValue))
            throw new DependencyScannerException($"Expected value '{oldValue}' was not found at the recorded location in the current value '{currentValue}'. The file was probably modified since last scan.");

        EnsureSiblingsHoldTheirValues((sibling, value) => sibling is not JsonLocation location || (location.FindString(syntaxTree) is { } node && location.HoldsValue(node.Value, value)));

        var start = Math.Max(0, StartPosition);
        var updatedValue = string.Concat(currentValue.AsSpan(0, start), newValue, currentValue.AsSpan(start + oldValue.Length));
        if (string.Equals(updatedValue, currentValue, StringComparison.Ordinal))
            return syntaxTree.GetRoot();

        // Replacing the token rebuilds the nodes above it and leaves the rest of the document as it was, so the file
        // comes back byte for byte the same apart from this one value.
        var updatedToken = SyntaxFactory.Literal(updatedValue).WithTriviaFrom(stringNode.StringToken);

        return syntaxTree.GetRoot().ReplaceToken(stringNode.StringToken, updatedToken);
    }
}
