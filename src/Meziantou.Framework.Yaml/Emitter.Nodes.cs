using System.Diagnostics;
using Meziantou.Framework.Yaml.Events;
using Meziantou.Framework.Yaml.Nodes;

namespace Meziantou.Framework.Yaml;

// Writes a tree of nodes without going through the queue of events: the state functions of the emitter, replaced by a
// recursion over the nodes that calls the same functions in the same order, so the text is the one of the events of the
// nodes. The tree answers the questions that the queue answers by looking at the next events: whether a collection is
// empty, and whether a key is a simple key.
public partial class Emitter
{
    // The events that the nodes do not have: the value of a mapping entry without value, and the root of a document
    // without contents (see YamlNodeEventEnumerator)
    private static readonly Scalar NullValueScalar = new("null");
    private static readonly Scalar EmptyDocumentScalar = new(string.Empty);

    // The answer of CheckEmptyDocument for a document start written by EmitDocumentStartDirect, which has no next event
    private bool? _isDocumentEmpty;

    /// <summary>Gets a value indicating whether the emitter has no event waiting for the next ones, so it can write nodes directly.</summary>
    internal bool HasNoPendingEvent => _events.Count == 0;

    /// <summary>
    /// Writes an event that the emitter writes without waiting for the next ones, such as the start and the end of the
    /// stream and the end of a document, as <see cref="Emit"/> does, without going through the queue.
    /// </summary>
    internal void EmitWithoutLookAhead(ParsingEvent evt)
    {
        Debug.Assert(HasNoPendingEvent);
        Debug.Assert(evt is StreamStart or StreamEnd or DocumentEnd);
        AnalyzeEvent(evt);
        StateMachine(evt);
    }

    /// <summary>Writes the start of a document as <see cref="Emit"/> does once the first event of its contents is known.</summary>
    /// <param name="documentStart">The start of the document.</param>
    /// <param name="contents">The contents of the document: <see langword="null"/> for an empty document.</param>
    internal void EmitDocumentStartDirect(DocumentStart documentStart, YamlNode? contents)
    {
        Debug.Assert(HasNoPendingEvent);

        // The first event of the contents is an empty scalar: the document needs its "---" marker
        _isDocumentEmpty = contents switch
        {
            null => true,
            YamlValue value => string.IsNullOrEmpty(value.Scalar.Value),
            _ => false,
        };

        try
        {
            AnalyzeEvent(documentStart);
            StateMachine(documentStart);
        }
        finally
        {
            _isDocumentEmpty = null;
        }
    }

    /// <summary>Writes the contents of the document that <see cref="EmitDocumentStartDirect"/> started, as the events of the nodes would.</summary>
    /// <param name="contents">The contents of the document: <see langword="null"/> for an empty document.</param>
    internal void EmitDocumentContentDirect(YamlNode? contents)
    {
        Debug.Assert(HasNoPendingEvent);
        if (_state != EmitterState.YAML_EMIT_DOCUMENT_CONTENT_STATE)
        {
            throw new InvalidOperationException("Expected the contents of a document.");
        }

        var evt = contents is null ? EmptyDocumentScalar : GetNodeEvent(contents);
        AnalyzeEvent(evt);
        EmitNodeDirect(contents, evt, isRoot: true, isMapping: false, isSimpleKey: false);
        _state = EmitterState.YAML_EMIT_DOCUMENT_END_STATE;
    }

    private static NodeEvent GetNodeEvent(YamlNode node) => node switch
    {
        YamlValue value => value.Scalar,
        YamlMapping mapping => mapping.MappingStart,
        YamlSequence sequence => sequence.SequenceStart,
        _ => throw new ArgumentException($"The node type '{node.GetType()}' is not supported.", nameof(node)),
    };

    // EmitNode, for the node of the event, which AnalyzeEvent analyzed
    private void EmitNodeDirect(YamlNode? node, NodeEvent evt, bool isRoot, bool isMapping, bool isSimpleKey)
    {
        _isRootContext = isRoot;
        _isMappingContext = isMapping;
        _isSimpleKeyContext = isSimpleKey;

        switch (node)
        {
            case YamlMapping mapping:
                ProcessAnchor();
                ProcessTag();
                if (_flowLevel != 0 || _isCanonical || mapping.MappingStart.Style == YamlStyle.Flow || mapping.Count == 0)
                {
                    EmitFlowMappingDirect(mapping);
                }
                else
                {
                    EmitBlockMappingDirect(mapping);
                }

                break;

            case YamlSequence sequence:
                ProcessAnchor();
                ProcessTag();
                if (_flowLevel != 0 || _isCanonical || sequence.SequenceStart.Style == YamlStyle.Flow || sequence.Count == 0)
                {
                    EmitFlowSequenceDirect(sequence);
                }
                else
                {
                    EmitBlockSequenceDirect(sequence);
                }

                break;

            default:
                // A value, or the scalar that stands for a missing node
                SelectScalarStyle(evt);
                ProcessAnchor();
                ProcessTag();

                // WritePlainScalar writes a scalar without a space or a line break as it is: the indentation of the
                // scalar, which IncreaseIndent sets for the lines of the others, is not used
                if (_scalarData.Style is ScalarStyle.Plain && IsWrittenAsIs(_scalarData.Value))
                {
                    WritePlainScalarAsIs(_scalarData.Value);
                    break;
                }

                IncreaseIndent(true, false);
                ProcessScalar();
                _indent = _indents.Pop();
                break;
        }
    }

    // EmitBlockSequenceItem, for every item and the end of the sequence
    private void EmitBlockSequenceDirect(YamlSequence sequence)
    {
        IncreaseIndent(false, _isMappingContext && !_isIndentation);
        for (var i = 0; i < sequence.Count; i++)
        {
            var item = sequence[i];
            var evt = GetNodeEvent(item);
            AnalyzeEvent(evt);
            WriteIndent();
            WriteIndicator("-", true, false, true);
            EmitNodeDirect(item, evt, isRoot: false, isMapping: false, isSimpleKey: false);
        }

        _indent = _indents.Pop();
    }

    // EmitFlowSequenceItem, for every item and the end of the sequence
    private void EmitFlowSequenceDirect(YamlSequence sequence)
    {
        WriteIndicator("[", true, true, false);
        IncreaseIndent(true, false);
        ++_flowLevel;
        for (var i = 0; i < sequence.Count; i++)
        {
            var item = sequence[i];
            var evt = GetNodeEvent(item);
            AnalyzeEvent(evt);
            if (i > 0)
            {
                WriteIndicator(",", false, false, false);
            }

            if (_isCanonical || _column > _bestWidth)
            {
                WriteIndent();
            }

            EmitNodeDirect(item, evt, isRoot: false, isMapping: false, isSimpleKey: false);
        }

        --_flowLevel;
        _indent = _indents.Pop();
        if (_isCanonical && sequence.Count > 0)
        {
            WriteIndicator(",", false, false, false);
            WriteIndent();
        }

        WriteIndicator("]", false, false, false);
    }

    // EmitBlockMappingKey and EmitBlockMappingValue, for every entry and the end of the mapping
    private void EmitBlockMappingDirect(YamlMapping mapping)
    {
        IncreaseIndent(false, false);
        for (var i = 0; i < mapping.Count; i++)
        {
            var key = mapping.GetKey(i);
            var keyEvent = GetNodeEvent(key);
            AnalyzeEvent(keyEvent);
            WriteIndent();
            var isSimpleKey = CheckSimpleKeyDirect(key, keyEvent);
            if (!isSimpleKey)
            {
                WriteIndicator("?", true, false, true);
            }

            EmitNodeDirect(key, keyEvent, isRoot: false, isMapping: true, isSimpleKey: isSimpleKey);

            var value = mapping.GetValue(i);
            NodeEvent valueEvent = value is null ? NullValueScalar : GetNodeEvent(value);
            AnalyzeEvent(valueEvent);
            if (isSimpleKey)
            {
                WriteIndicator(":", false, false, false);
            }
            else
            {
                WriteIndent();
                WriteIndicator(":", true, false, true);
            }

            EmitNodeDirect(value, valueEvent, isRoot: false, isMapping: true, isSimpleKey: false);
        }

        _indent = _indents.Pop();
    }

    // EmitFlowMappingKey and EmitFlowMappingValue, for every entry and the end of the mapping
    private void EmitFlowMappingDirect(YamlMapping mapping)
    {
        WriteIndicator("{", true, true, false);
        IncreaseIndent(true, false);
        ++_flowLevel;
        for (var i = 0; i < mapping.Count; i++)
        {
            var key = mapping.GetKey(i);
            var keyEvent = GetNodeEvent(key);
            AnalyzeEvent(keyEvent);
            if (i > 0)
            {
                WriteIndicator(",", false, false, false);
            }

            if (_isCanonical || _column > _bestWidth)
            {
                WriteIndent();
            }

            var isSimpleKey = !_isCanonical && CheckSimpleKeyDirect(key, keyEvent);
            if (!isSimpleKey)
            {
                WriteIndicator("?", true, false, false);
            }

            EmitNodeDirect(key, keyEvent, isRoot: false, isMapping: true, isSimpleKey: isSimpleKey);

            var value = mapping.GetValue(i);
            NodeEvent valueEvent = value is null ? NullValueScalar : GetNodeEvent(value);
            AnalyzeEvent(valueEvent);
            if (isSimpleKey)
            {
                WriteIndicator(":", false, false, false);
            }
            else
            {
                if (_isCanonical || _column > _bestWidth)
                {
                    WriteIndent();
                }

                WriteIndicator(":", true, false, false);
            }

            EmitNodeDirect(value, valueEvent, isRoot: false, isMapping: true, isSimpleKey: false);
        }

        --_flowLevel;
        _indent = _indents.Pop();
        if (_isCanonical && mapping.Count > 0)
        {
            WriteIndicator(",", false, false, false);
            WriteIndent();
        }

        WriteIndicator("}", false, false, false);
    }

    // CheckSimpleKey, for the key that AnalyzeEvent analyzed. Like CheckSimpleKey, which checks whether a mapping is
    // empty with CheckEmptySequence, a mapping is never a simple key.
    private bool CheckSimpleKeyDirect(YamlNode key, NodeEvent keyEvent)
    {
        switch (key)
        {
            case YamlValue:
                if (_scalarData.IsMultiline || IsEmptyPlainScalar((Scalar)keyEvent))
                {
                    return false;
                }

                return SafeStringLength(_anchorData.Anchor) + SafeStringLength(_tagData.Handle) + SafeStringLength(_tagData.Suffix) + SafeStringLength(_scalarData.Value) <= MaxAliasLength;

            case YamlSequence sequence:
                if (sequence.Count != 0)
                {
                    return false;
                }

                return SafeStringLength(_anchorData.Anchor) + SafeStringLength(_tagData.Handle) + SafeStringLength(_tagData.Suffix) <= MaxAliasLength;

            default:
                return false;
        }
    }
}
