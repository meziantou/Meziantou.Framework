namespace Meziantou.Framework.Email.Internals;

/// <summary>Counts the embedded messages of an item, all levels together: the limit on their depth does not limit their number when the objects of a malformed file share their content.</summary>
internal sealed class EmbeddedMessageCounter
{
    private int _count;

    public void Increment(PstReadOptions options)
    {
        if (_count >= options.MaxEmbeddedMessageCount)
        {
            throw new EmailResourceLimitException($"The item has more than {options.MaxEmbeddedMessageCount} embedded messages.");
        }

        _count++;
    }
}
