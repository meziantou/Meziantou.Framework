namespace Meziantou.Framework.Pdf.Optimization;

/// <summary>What removes the scripts of an XFA form.</summary>
internal enum XfaScriptRemoval
{
    /// <summary>The form has no script.</summary>
    None,

    /// <summary>The scripts are removed from the packets.</summary>
    RemoveScripts,

    /// <summary>The form is removed: its packets cannot be read, or cannot be changed one by one.</summary>
    RemoveForm,
}
