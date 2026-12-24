namespace Meziantou.Framework.DnsClient.Internal;

/// <summary>What a denial of existence is being asked to prove.</summary>
internal enum DenialKind
{
    /// <summary>That a name, or a type at a name, does not exist. NSEC3 opt-out spans cannot prove this.</summary>
    NameOrData,

    /// <summary>
    /// That a name, or a type at a name, does not exist, unless the name is an unsigned delegation. NSEC3 opt-out spans prove
    /// this, but the result is not secure.
    /// </summary>
    NameOrDataWithOptOut,

    /// <summary>That no secure delegation exists at a name. NSEC3 opt-out spans do prove this.</summary>
    Delegation,
}
