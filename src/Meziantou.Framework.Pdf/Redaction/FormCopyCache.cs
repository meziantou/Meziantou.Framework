using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Redaction;

/// <summary>
/// The copies of the forms a page got while its content is rewritten: two paintings of a form that give the same content
/// use the same copy. Without it, forms that paint each other several times are copied once per painting, which grows
/// exponentially with their depth.
/// </summary>
internal sealed class FormCopyCache
{
    private readonly Dictionary<Key, PdfReference> _copies = [];

    /// <summary>Finds the copy of a form that has a content.</summary>
    /// <param name="form">The form.</param>
    /// <param name="resources">The resources of the form: its own, or those of the content that paints it.</param>
    /// <param name="content">The new content of the form.</param>
    /// <param name="reference">The copy.</param>
    public bool TryGet(PdfStream form, PdfDictionary? resources, RedactedContent content, [NotNullWhen(true)] out PdfReference? reference) => _copies.TryGetValue(new Key(form, resources, content), out reference);

    public void Add(PdfStream form, PdfDictionary? resources, RedactedContent content, PdfReference reference) => _copies.Add(new Key(form, resources, content), reference);

    private readonly struct Key(PdfStream form, PdfDictionary? resources, RedactedContent content) : IEquatable<Key>
    {
        private readonly PdfStream _form = form;
        private readonly PdfDictionary? _resources = resources;
        private readonly RedactedContent _content = content;
        private readonly int _hashCode = GetHashCode(form, content);

        public bool Equals(Key other) => _hashCode == other._hashCode && ReferenceEquals(_form, other._form) && ReferenceEquals(_resources, other._resources) && _content.IsSame(other._content);

        public override bool Equals([NotNullWhen(true)] object? obj) => obj is Key other && Equals(other);

        public override int GetHashCode() => _hashCode;

        private static int GetHashCode(PdfStream form, RedactedContent content)
        {
            var hash = new HashCode();
            hash.Add(form, ReferenceEqualityComparer.Instance);
            hash.AddBytes(content.Data);
            return hash.ToHashCode();
        }
    }
}
