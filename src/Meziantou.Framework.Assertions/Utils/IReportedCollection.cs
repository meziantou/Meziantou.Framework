namespace Meziantou.Framework.Assertions;

/// <summary>A snapshot whose content is being written in a failure message.</summary>
internal interface IReportedCollection
{
    /// <summary>Ignores an exception thrown by the disposal of the sequence, as it would replace the failure.</summary>
    void IgnoreDisposeError();
}
