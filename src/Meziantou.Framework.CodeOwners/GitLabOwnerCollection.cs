namespace Meziantou.Framework.CodeOwners;

/// <summary>The owners that GitLab finds in a text, without duplicates (<c>Gitlab::CodeOwners::ReferenceExtractor</c>).</summary>
internal struct GitLabOwnerCollection
{
    // Above this number, the duplicated owners are found with a set, so that the time does not grow with the square of the number of owners
    private const int MaxOwnersToCompare = 8;

    // The limits of the regular expressions of GitLab
    private const int MaxEmailLocalPartLength = 100;
    private const int MaxEmailDomainLength = 255;
    private const int MaxNamePartLength = 256;
    private const int MaxNamePartCount = 21;

    private HashSet<CodeOwner>? _knownOwners;

    public GitLabOwnerCollection()
    {
    }

    public List<CodeOwner> Owners { get; } = [];

    /// <summary>
    /// Gets a value indicating whether the list of the owners is not a text with the same owners. GitLab reads <c>(@user-</c> as the address <c>(@user</c> and the user <c>user-</c>,
    /// but <c>(@user @user-</c> has a third owner, the user <c>user</c>.
    /// </summary>
    public bool IsAmbiguous { get; private set; }

    /// <summary>Adds the owners found in a word, which has no whitespace. A word can have several owners, such as <c>@user1,@user2</c>.</summary>
    /// <returns><see langword="true"/> when the word has an owner; otherwise, <see langword="false"/>.</returns>
    public bool AddReferences(ReadOnlySpan<char> word)
    {
        var hasReference = false;
        var emailStartIndex = 0;
        var atIndex = word.IndexOf('@');
        while (atIndex >= 0)
        {
            var afterAt = word[(atIndex + 1)..];
            var nextAtIndex = afterAt.IndexOf('@');

            // The '@' of a name or of a role does not follow a letter, a digit, a '_' or a '@'
            var canStartName = atIndex is 0 || !(word[atIndex - 1] is '@' || IsWordCharacter(word[atIndex - 1]));

            var domainLength = atIndex > emailStartIndex ? GetEmailDomainLength(nextAtIndex < 0 ? afterAt : afterAt[..nextAtIndex]) : 0;
            var nextEmailStartIndex = atIndex + 1 + domainLength;
            if (domainLength > 0)
            {
                Add(CodeOwner.EmailAddress(word[Math.Max(emailStartIndex, atIndex - MaxEmailLocalPartLength)..nextEmailStartIndex].ToString()));
                hasReference = true;
                IsAmbiguous |= canStartName;
            }

            emailStartIndex = nextEmailStartIndex;
            if (canStartName)
            {
                if (nextAtIndex is 0)
                {
                    // A role must be the end of the word
                    if (IsRole(afterAt[1..]))
                    {
                        Add(CodeOwner.Role(afterAt[1..].ToString()));
                        return true;
                    }
                }
                else if (GetNameLength(afterAt) is > 0 and var nameLength)
                {
                    Add(CodeOwner.Username(afterAt[..nameLength].ToString()));
                    hasReference = true;
                }
            }

            atIndex = nextAtIndex < 0 ? -1 : atIndex + 1 + nextAtIndex;
        }

        return hasReference;
    }

    private void Add(CodeOwner owner)
    {
        if (_knownOwners is null && Owners.Count >= MaxOwnersToCompare)
        {
            _knownOwners = [.. Owners];
        }

        if (_knownOwners is not null ? _knownOwners.Add(owner) : !Owners.Contains(owner))
        {
            Owners.Add(owner);
        }
    }

    /// <summary>Gets the length of the domain at the start of a text, or 0. It ends with a letter, a digit or a '_', so it does not include the punctuation that follows it.</summary>
    private static int GetEmailDomainLength(ReadOnlySpan<char> text)
    {
        var length = Math.Min(text.Length, MaxEmailDomainLength);
        while (length > 0 && !IsWordCharacter(text[length - 1]))
        {
            length--;
        }

        return length;
    }

    /// <summary>Gets the length of the user or group at the start of a text, or 0. The parts of the path of a group are separated by a '/'.</summary>
    private static int GetNameLength(ReadOnlySpan<char> text)
    {
        var length = 0;
        var partIndex = 0;
        for (var partCount = 1; partCount <= MaxNamePartCount; partCount++)
        {
            var part = text[partIndex..];
            var end = 0;
            while (end < part.Length && (IsWordCharacter(part[end]) || part[end] is '-' or '.'))
            {
                end++;
            }

            var partLength = GetNamePartLength(part[..end]);
            if (partLength is 0)
                break;

            length = partIndex + partLength;
            if (partLength != end || end == part.Length || part[end] is not '/')
                break;

            partIndex = length + 1;
        }

        return length;
    }

    /// <summary>Gets the length of the longest valid name at the start of a text: a name does not start with a '-', and does not end with a '.', '.git' or '.atom'.</summary>
    private static int GetNamePartLength(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty || text[0] is '-')
            return 0;

        var length = Math.Min(text.Length, MaxNamePartLength);
        while (length > 0 && (text[length - 1] is '.' || text[..length].EndsWith(".git", StringComparison.Ordinal) || text[..length].EndsWith(".atom", StringComparison.Ordinal)))
        {
            length--;
        }

        return length;
    }

    private static bool IsRole(ReadOnlySpan<char> role)
    {
        role = GetSingularRole(role);
        return role.Equals("developer", StringComparison.OrdinalIgnoreCase)
            || role.Equals("maintainer", StringComparison.OrdinalIgnoreCase)
            || role.Equals("owner", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Removes the 's' at the end of the name of a role.</summary>
    public static ReadOnlySpan<char> GetSingularRole(ReadOnlySpan<char> role) => role is [.., 's' or 'S'] ? role[..^1] : role;

    /// <summary>The <c>\w</c> of the regular expressions of Ruby, which only matches ASCII characters.</summary>
    private static bool IsWordCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c is '_';
}
