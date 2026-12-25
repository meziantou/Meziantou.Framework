using System.Runtime.InteropServices;

namespace Meziantou.Framework.WasmEngine.Text;

internal sealed partial class WatParser
{
    /// <summary>The locals and the labels of the code being encoded.</summary>
    private sealed class FunctionContext
    {
        // A label is hidden by a label of a nested block that has the same name: Previous is the index of the hidden label, or -1
        private readonly List<(string? Name, int Previous)> _labels = [];
        private readonly Dictionary<string, int> _labelIndices = new(StringComparer.Ordinal);

        /// <summary>The indices of the named locals, or null when there is none.</summary>
        public Dictionary<string, int>? Locals { get; private set; }

        public int LocalCount { get; private set; }

        /// <summary>Starts a function, or a constant expression.</summary>
        public void Reset(int parameterCount)
        {
            Locals = null;
            LocalCount = parameterCount;
        }

        public void NameLocal(string name, int index, int position)
        {
            Locals ??= new(StringComparer.Ordinal);
            if (Locals.ContainsKey(name))
                throw new WatException("duplicate local $" + name, position);

            Locals.Add(name, index);
        }

        public void AddLocal() => LocalCount++;

        public void PushLabel(string? name)
        {
            var previous = -1;
            if (name is not null)
            {
                if (_labelIndices.TryGetValue(name, out var hidden))
                {
                    previous = hidden;
                }

                _labelIndices[name] = _labels.Count;
            }

            _labels.Add((name, previous));
        }

        public void PopLabel()
        {
            var (name, previous) = _labels[^1];
            _labels.RemoveAt(_labels.Count - 1);
            if (name is null)
                return;

            if (previous < 0)
            {
                _labelIndices.Remove(name);
            }
            else
            {
                _labelIndices[name] = previous;
            }
        }

        /// <summary>Returns the number of blocks between the current instruction and the block of the label.</summary>
        public bool TryGetLabelDepth(string name, out int depth)
        {
            var found = _labelIndices.TryGetValue(name, out var index);
            depth = _labels.Count - 1 - index;
            return found;
        }
    }

    private enum FrameKind : byte
    {
        /// <summary>The instructions up to the end of a list.</summary>
        Instructions,

        /// <summary>The operands of a folded instruction, up to the end of its list: the instruction follows them.</summary>
        Operands,

        // The blocks that end at the keyword end. The items are the ones of the list that contains the block.
        Block,
        If,
        Try,
        TryCatchAll,

        // The folded blocks
        FoldedBlock,
        FoldedIfCondition,
        FoldedIfThen,
        FoldedIfElse,
        FoldedTry,
    }

    /// <summary>A list of instructions being encoded. The nesting of the instructions is on a stack of frames, not on the stack of the thread.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct Frame
    {
        public FrameKind Kind;
        public List<SNode> Items;

        /// <summary>The index of the next item.</summary>
        public int Index;

        /// <summary>The instruction that starts the block, or the folded instruction.</summary>
        public SNode? Start;

        public string? Label;

        /// <summary>The start of the bytes of the frame in <see cref="_pending"/>: the instruction of the operands, or the type of an if.</summary>
        public int PendingStart;
    }

    private readonly FunctionContext _context = new();
    private Frame[] _frames = new Frame[16];
    private int _frameCount;

    /// <summary>The bytes that follow the operands being encoded. It is a stack: the bytes of a nested frame follow the ones of the frame that contains it.</summary>
    private readonly ByteWriter _pending = new();

    private void PushFrame(FrameKind kind, List<SNode> items, int index, SNode? start = null, string? label = null, int pendingStart = 0)
    {
        if (_frameCount > SExpressionReader.MaxNesting)
            throw new WatException("nesting too deep", start?.Position ?? 0);

        if (_frameCount == _frames.Length)
        {
            Array.Resize(ref _frames, _frames.Length * 2);
        }

        _frames[_frameCount++] = new Frame { Kind = kind, Items = items, Index = index, Start = start, Label = label, PendingStart = pendingStart };
    }

    private void EncodeFunctionBody(List<SNode> items, int index, TypeUse typeUse)
    {
        _context.Reset(typeUse.ParameterCount);
        if (typeUse.ParameterNames is { } parameterNames)
        {
            for (var i = 0; i < parameterNames.Count; i++)
            {
                if (parameterNames[i] is { } name)
                {
                    _context.NameLocal(name, i, items[0].Position);
                }
            }
        }

        // The consecutive locals of the same type are a run
        var runs = new ByteWriter();
        var runCount = 0;
        var runLength = 0;
        var runType = new ByteWriter();
        var type = new ByteWriter();
        for (; index < items.Count && items[index].IsListOf("local"); index++)
        {
            var localItems = items[index].Items!;
            var typeIndex = 1;
            if (GetId(localItems, ref typeIndex) is { } name)
            {
                if (localItems.Count != 3)
                    throw new WatException("malformed local", items[index].Position);

                _context.NameLocal(name, _context.LocalCount, items[index].Position);
            }

            for (; typeIndex < localItems.Count; typeIndex++)
            {
                _context.AddLocal();
                type.Truncate(0);
                WriteValType(localItems[typeIndex], type);
                if (runLength > 0 && !type.WrittenSpan.SequenceEqual(runType.WrittenSpan))
                {
                    WriteRun();
                }

                if (runLength == 0)
                {
                    (runType, type) = (type, runType);
                }

                runLength++;
            }
        }

        if (runLength > 0)
        {
            WriteRun();
        }

        _body.Truncate(0);
        _body.Vector(runs, runCount);
        EncodeInstructions(items, index, _body);
        _body.Byte(0x0B);
        _code.U32((uint)_body.Length);
        _code.Append(_body);

        void WriteRun()
        {
            runs.U32((uint)runLength);
            runs.Append(runType);
            runCount++;
            runLength = 0;
        }
    }

    private int ResolveLabel(SNode node)
    {
        if (node is { IsList: false, Kind: TokenKind.Id })
        {
            if (!_context.TryGetLabelDepth(node.Text, out var labelDepth))
                throw new WatException("unknown label $" + node.Text, node.Position);

            return labelDepth;
        }

        if (TryReadIndexNumber(node, out var depth))
            return depth;

        throw new WatException("expected a label", node.Position);
    }

    private int ResolveLocal(SNode node)
    {
        if (node is { IsList: false, Kind: TokenKind.Id })
        {
            if (_context.Locals is null || !_context.Locals.TryGetValue(node.Text, out var index))
                throw new WatException("unknown local $" + node.Text, node.Position);

            return index;
        }

        if (TryReadIndexNumber(node, out var value))
            return value;

        throw new WatException("expected a local", node.Position);
    }

    /// <summary>Writes a block type: <c>(type x)? (param t)* (result t)*</c>.</summary>
    private void WriteBlockType(List<SNode> items, ref int index, ByteWriter writer)
    {
        if (index < items.Count && items[index].IsListOf("type"))
        {
            var typeUse = ParseTypeUse(items, ref index);
            if (typeUse.ParameterNames is not null)
                throw new WatException("malformed block type: named parameter", items[index - 1].Position);

            writer.S64(typeUse.TypeIndex);
            return;
        }

        if (index >= items.Count || (!items[index].IsListOf("param") && !items[index].IsListOf("result")))
        {
            writer.Byte(0x40);
            return;
        }

        var start = index;
        var signature = ReadSignature(items, ref index, allowNames: false);
        if (signature.ParameterCount > 0 || signature.ResultCount > 1)
        {
            writer.S64(GetImplicitType(signature, items, start));
        }
        else if (signature.FirstResult is { } result)
        {
            WriteValType(result, writer);
        }
        else
        {
            writer.Byte(0x40);
        }
    }

    /// <summary>Checks the optional label after <c>end</c> or <c>else</c>: it must be the label of the block.</summary>
    private static void CheckEndLabel(List<SNode> items, ref int index, string? label)
    {
        if (index < items.Count && items[index] is { IsList: false, Kind: TokenKind.Id } id)
        {
            if (id.Text != label)
                throw new WatException("mismatching label", id.Position);

            index++;
        }
    }

    private static bool IsBlockEnd(SNode node) => node is { IsList: false, Kind: TokenKind.Keyword, Text: "end" or "else" or "catch" or "catch_all" or "delegate" };

    /// <summary>Encodes the instructions from <paramref name="index"/> to the end of the list, plain or folded.</summary>
    private void EncodeInstructions(List<SNode> items, int index, ByteWriter writer)
    {
        PushFrame(FrameKind.Instructions, items, index);
        while (_frameCount > 0)
        {
            CheckCancellation();
            EncodeNext(ref _frames[_frameCount - 1], writer);
        }
    }

    /// <summary>
    /// Encodes the next instruction of a frame, or ends the frame. The frame must be updated before a frame is pushed, which
    /// can move the frames.
    /// </summary>
    private void EncodeNext(ref Frame frame, ByteWriter writer)
    {
        var items = frame.Items;
        var atEnd = frame.Index >= items.Count;
        switch (frame.Kind)
        {
            case FrameKind.Instructions:
                if (atEnd)
                {
                    _frameCount--;
                    return;
                }

                break;

            case FrameKind.Operands:
                if (atEnd)
                {
                    WritePending(frame.PendingStart, writer);
                    _frameCount--;
                    return;
                }

                if (!items[frame.Index].IsList)
                    throw new WatException("unexpected token " + items[frame.Index] + " in a folded instruction", items[frame.Index].Position);

                break;

            case FrameKind.FoldedBlock:
                if (atEnd)
                {
                    EndBlock(writer);
                    return;
                }

                break;

            case FrameKind.FoldedIfCondition:
                if (atEnd)
                    throw new WatException("expected (then ...)", frame.Start!.Position);

                if (!items[frame.Index].IsList)
                    throw new WatException("unexpected token " + items[frame.Index], items[frame.Index].Position);

                // The condition is the folded instructions before (then ...)
                if (items[frame.Index].IsListOf("then"))
                {
                    writer.Byte(0x04);
                    WritePending(frame.PendingStart, writer);
                    _context.PushLabel(frame.Label);
                    frame.Kind = FrameKind.FoldedIfThen;
                    PushFrame(FrameKind.Instructions, items[frame.Index++].Items!, 1);
                    return;
                }

                break;

            case FrameKind.FoldedIfThen when !atEnd && items[frame.Index].IsListOf("else"):
                writer.Byte(0x05);
                frame.Kind = FrameKind.FoldedIfElse;
                PushFrame(FrameKind.Instructions, items[frame.Index++].Items!, 1);
                return;

            case FrameKind.FoldedIfThen or FrameKind.FoldedIfElse:
                if (!atEnd)
                    throw new WatException("malformed if", frame.Start!.Position);

                EndBlock(writer);
                return;

            case FrameKind.FoldedTry:
                EncodeFoldedTryClause(ref frame, writer);
                return;

            default:
                if (atEnd || IsBlockEnd(items[frame.Index]))
                {
                    EndPlainBlockPart(ref frame, writer);
                    return;
                }

                break;
        }

        var node = items[frame.Index++];
        if (node.IsList)
        {
            EncodeFolded(node, writer);
        }
        else
        {
            EncodePlain(ref frame, node, writer);
        }
    }

    /// <summary>Moves the bytes of <see cref="_pending"/> from <paramref name="start"/> to the writer.</summary>
    private void WritePending(int start, ByteWriter writer)
    {
        writer.Bytes(_pending.WrittenSpan[start..]);
        _pending.Truncate(start);
    }

    /// <summary>Ends the block of the current frame.</summary>
    private void EndBlock(ByteWriter writer)
    {
        _context.PopLabel();
        writer.Byte(0x0B);
        _frameCount--;
    }

    /// <summary>Encodes the keyword that ends the instructions of a plain block: <c>end</c>, or the start of its next part.</summary>
    private void EndPlainBlockPart(ref Frame frame, ByteWriter writer)
    {
        var items = frame.Items;
        var start = frame.Start!;
        var keyword = frame.Index < items.Count ? items[frame.Index].Text : "";
        switch (keyword)
        {
            case "else" when frame.Kind == FrameKind.If:
                frame.Index++;
                CheckEndLabel(items, ref frame.Index, frame.Label);
                writer.Byte(0x05);
                frame.Kind = FrameKind.Block;
                return;

            case "catch" when frame.Kind == FrameKind.Try:
                frame.Index++;
                writer.Byte(0x07);
                writer.U32((uint)ResolveIndex(ExpectOperand(items, ref frame.Index, "a tag", start), _tagSpace));
                return;

            case "catch_all" when frame.Kind == FrameKind.Try:
                frame.Index++;
                writer.Byte(0x19);
                frame.Kind = FrameKind.TryCatchAll;
                return;

            case "delegate" when frame.Kind is FrameKind.Try or FrameKind.TryCatchAll:
                frame.Index++;
                _context.PopLabel();
                writer.Byte(0x18);
                writer.U32((uint)ResolveLabel(ExpectOperand(items, ref frame.Index, "a label", start)));
                _frameCount--;
                break;

            case "end":
                frame.Index++;
                CheckEndLabel(items, ref frame.Index, frame.Label);
                EndBlock(writer);
                break;

            default:
                throw new WatException("expected end", frame.Index < items.Count ? items[frame.Index].Position : start.Position);
        }

        // The items of the block are the ones of the frame that contains it
        _frames[_frameCount - 1].Index = frame.Index;
    }

    /// <summary>Encodes a plain instruction, whose keyword precedes the index of the frame.</summary>
    private void EncodePlain(ref Frame frame, SNode node, ByteWriter writer)
    {
        if (node.Kind != TokenKind.Keyword)
            throw new WatException("unexpected token " + node, node.Position);

        var items = frame.Items;
        var kind = node.Text switch
        {
            "block" or "loop" or "try_table" => FrameKind.Block,
            "if" => FrameKind.If,
            "try" => FrameKind.Try,
            _ => FrameKind.Instructions,
        };
        if (kind == FrameKind.Instructions)
        {
            EncodePlainInstruction(node, GetInstruction(node), items, ref frame.Index, writer);
            return;
        }

        var index = frame.Index;
        var label = StartBlock(node, items, ref index, writer);
        PushFrame(kind, items, index, node, label);
    }

    /// <summary>Encodes the start of a block: its opcode, its type and its catch clauses. Returns its label.</summary>
    private string? StartBlock(SNode node, List<SNode> items, ref int index, ByteWriter writer)
    {
        var label = GetId(items, ref index);
        writer.Byte(node.Text switch
        {
            "block" => 0x02,
            "loop" => 0x03,
            "if" => 0x04,
            "try" => 0x06,
            _ => 0x1F,
        });
        WriteBlockType(items, ref index, writer);
        if (node.Text == "try_table")
        {
            WriteCatchClauses(items, ref index, writer);
        }

        _context.PushLabel(label);
        return label;
    }

    private static InstructionInfo GetInstruction(SNode node)
    {
        if (!WatInstructions.TryGet(node.Text, out var info))
            throw new WatException("unknown operator " + node.Text, node.Position);

        return info;
    }

    /// <summary>Reads the immediate that follows a keyword (the tag of catch, the label of delegate): the text can end before it.</summary>
    private static SNode ExpectOperand(List<SNode> items, ref int index, string expected, SNode start)
    {
        if (index >= items.Count || items[index].IsList)
            throw new WatException("expected " + expected, index < items.Count ? items[index].Position : start.Position);

        return items[index++];
    }

    private void WriteCatchClauses(List<SNode> items, ref int index, ByteWriter writer)
    {
        var clauses = new ByteWriter();
        var count = 0;
        while (index < items.Count && items[index].Head is "catch" or "catch_ref" or "catch_all" or "catch_all_ref")
        {
            CheckCancellation();
            var clause = items[index].Items!;
            var hasTag = clause[0].Text is "catch" or "catch_ref";
            if (clause.Count != (hasTag ? 3 : 2))
                throw new WatException("malformed catch clause", items[index].Position);

            clauses.Byte(clause[0].Text switch
            {
                "catch" => 0,
                "catch_ref" => 1,
                "catch_all" => 2,
                _ => 3,
            });
            if (hasTag)
            {
                clauses.U32((uint)ResolveIndex(clause[1], _tagSpace));
            }

            clauses.U32((uint)ResolveLabel(clause[^1]));
            count++;
            index++;
        }

        writer.Vector(clauses, count);
    }

    private void EncodeFolded(SNode node, ByteWriter writer)
    {
        var items = node.Items!;
        if (items.Count == 0 || items[0] is not { IsList: false, Kind: TokenKind.Keyword } head)
            throw new WatException("malformed folded instruction", node.Position);

        var index = 1;
        switch (head.Text)
        {
            case "block" or "loop" or "try_table":
                StartBlock(head, items, ref index, writer);
                PushFrame(FrameKind.FoldedBlock, items, index, node);
                return;

            case "if":
            {
                // The condition precedes the instruction, and its type
                var label = GetId(items, ref index);
                var pendingStart = _pending.Length;
                WriteBlockType(items, ref index, _pending);
                PushFrame(FrameKind.FoldedIfCondition, items, index, node, label, pendingStart);
                return;
            }

            case "try":
                StartBlock(head, items, ref index, writer);
                if (index < items.Count && items[index].IsListOf("do"))
                {
                    PushFrame(FrameKind.FoldedTry, items, index + 1, node);
                    PushFrame(FrameKind.Instructions, items[index].Items!, 1);
                }
                else
                {
                    PushFrame(FrameKind.FoldedTry, items, index, node);
                }

                return;
        }

        // The immediates follow the operator, then the operands are folded instructions
        var start = writer.Length;
        EncodePlainInstruction(head, GetInstruction(head), items, ref index, writer);
        if (index < items.Count)
        {
            var pendingStart = _pending.Length;
            _pending.Bytes(writer.WrittenSpan[start..]);
            writer.Truncate(start);
            PushFrame(FrameKind.Operands, items, index, node, pendingStart: pendingStart);
        }
    }

    /// <summary>Encodes the next clause of a folded try: <c>(catch x instr*)</c>, <c>(catch_all instr*)</c> or <c>(delegate l)</c>.</summary>
    private void EncodeFoldedTryClause(ref Frame frame, ByteWriter writer)
    {
        var items = frame.Items;
        if (frame.Index >= items.Count)
        {
            EndBlock(writer);
            return;
        }

        var clause = items[frame.Index++];
        var clauseItems = clause.Items;
        switch (clause.Head)
        {
            case "catch":
                if (clauseItems!.Count < 2)
                    throw new WatException("malformed catch: expected a tag", clause.Position);

                writer.Byte(0x07);
                writer.U32((uint)ResolveIndex(clauseItems[1], _tagSpace));
                PushFrame(FrameKind.Instructions, clauseItems, 2);
                return;

            case "catch_all":
                writer.Byte(0x19);
                PushFrame(FrameKind.Instructions, clauseItems!, 1);
                return;

            case "delegate":
                if (clauseItems!.Count != 2)
                    throw new WatException("malformed delegate: expected a label", clause.Position);

                // (delegate label) ends the try
                if (frame.Index < items.Count)
                    throw new WatException("malformed try: a clause follows delegate", items[frame.Index].Position);

                _context.PopLabel();
                writer.Byte(0x18);
                writer.U32((uint)ResolveLabel(clauseItems[1]));
                _frameCount--;
                return;

            default:
                throw new WatException("malformed try", clause.Position);
        }
    }

    private static void WriteOpcode(InstructionInfo info, ByteWriter writer, uint? code = null)
    {
        if (info.Prefix != 0)
        {
            writer.Byte(info.Prefix);
            writer.U32(code ?? info.Code);
        }
        else
        {
            writer.Byte((byte)(code ?? info.Code));
        }
    }

    /// <summary>Reads an optional index, or returns false when the next item is not an index.</summary>
    private static bool TryReadIndex(List<SNode> items, ref int index, IndexSpace space, out int value)
    {
        value = 0;
        if (index >= items.Count || !TryResolveIndex(items[index], space, out value))
            return false;

        index++;
        return true;
    }

    private void EncodePlainInstruction(SNode node, InstructionInfo info, List<SNode> items, ref int index, ByteWriter writer)
    {
        switch (info.Immediate)
        {
            case Immediate.None:
                WriteOpcode(info, writer);
                return;

            case Immediate.Select:
            {
                if (index >= items.Count || !items[index].IsListOf("result"))
                {
                    writer.Byte(0x1B);
                    return;
                }

                var types = new ByteWriter();
                var typeCount = 0;
                for (; index < items.Count && items[index].IsListOf("result"); index++)
                {
                    foreach (var type in items[index].Items!.Skip(1))
                    {
                        WriteValType(type, types);
                        typeCount++;
                    }
                }

                writer.Byte(0x1C);
                writer.Vector(types, typeCount);
                return;
            }

            case Immediate.RefTest:
            {
                var type = new ByteWriter();
                var nullable = WriteRefType(Next(items, ref index, node), type);
                WriteOpcode(info, writer, info.Code + (nullable ? 1u : 0u));
                writer.Bytes(GetHeapType(type));
                return;
            }

            case Immediate.BrOnCast:
            {
                var label = ResolveLabel(Next(items, ref index, node));
                var first = new ByteWriter();
                var second = new ByteWriter();
                var nullable1 = WriteRefType(Next(items, ref index, node), first);
                var nullable2 = WriteRefType(Next(items, ref index, node), second);
                WriteOpcode(info, writer);
                writer.Byte((byte)((nullable1 ? 1 : 0) | (nullable2 ? 2 : 0)));
                writer.U32((uint)label);
                writer.Bytes(GetHeapType(first));
                writer.Bytes(GetHeapType(second));
                return;
            }
        }

        WriteOpcode(info, writer);
        switch (info.Immediate)
        {
            case Immediate.Label:
                writer.U32((uint)ResolveLabel(Next(items, ref index, node)));
                break;

            case Immediate.BrTable:
            {
                var labels = new List<int>();
                while (index < items.Count && items[index] is { IsList: false, Kind: TokenKind.Id or TokenKind.Number })
                {
                    CheckCancellation();
                    labels.Add(ResolveLabel(items[index++]));
                }

                if (labels.Count == 0)
                    throw new WatException("br_table requires a label", node.Position);

                writer.U32((uint)(labels.Count - 1));
                foreach (var label in labels)
                {
                    writer.U32((uint)label);
                }

                break;
            }

            case Immediate.Function:
                writer.U32((uint)ResolveIndex(Next(items, ref index, node), _functionSpace));
                break;

            case Immediate.CallIndirect:
            {
                TryReadIndex(items, ref index, _tableSpace, out var table);
                var typeUse = ParseTypeUse(items, ref index);
                if (typeUse.ParameterNames is not null)
                    throw new WatException("malformed call_indirect: named parameter", node.Position);

                writer.U32((uint)typeUse.TypeIndex);
                writer.U32((uint)table);
                break;
            }

            case Immediate.Type:
                writer.U32((uint)ResolveIndex(Next(items, ref index, node), _typeSpace));
                break;

            case Immediate.Local:
                writer.U32((uint)ResolveLocal(Next(items, ref index, node)));
                break;

            case Immediate.Global:
                writer.U32((uint)ResolveIndex(Next(items, ref index, node), _globalSpace));
                break;

            case Immediate.Tag:
                writer.U32((uint)ResolveIndex(Next(items, ref index, node), _tagSpace));
                break;

            case Immediate.Data:
                writer.U32((uint)ResolveIndex(Next(items, ref index, node), _dataSpace));
                break;

            case Immediate.Element:
                writer.U32((uint)ResolveIndex(Next(items, ref index, node), _elementSpace));
                break;

            case Immediate.Table:
            {
                TryReadIndex(items, ref index, _tableSpace, out var table);
                writer.U32((uint)table);
                break;
            }

            case Immediate.TableCopy:
            {
                var source = 0;
                if (TryReadIndex(items, ref index, _tableSpace, out var destination))
                {
                    source = ResolveIndex(Next(items, ref index, node), _tableSpace);
                }

                writer.U32((uint)destination);
                writer.U32((uint)source);
                break;
            }

            case Immediate.TableInit:
            {
                var first = Next(items, ref index, node);
                if (TryReadIndex(items, ref index, _elementSpace, out var segment))
                {
                    writer.U32((uint)segment);
                    writer.U32((uint)ResolveIndex(first, _tableSpace));
                }
                else
                {
                    writer.U32((uint)ResolveIndex(first, _elementSpace));
                    writer.U32(0);
                }

                break;
            }

            case Immediate.Memory:
            {
                TryReadIndex(items, ref index, _memorySpace, out var memory);
                writer.U32((uint)memory);
                break;
            }

            case Immediate.MemoryCopy:
            {
                var source = 0;
                if (TryReadIndex(items, ref index, _memorySpace, out var destination))
                {
                    source = ResolveIndex(Next(items, ref index, node), _memorySpace);
                }

                writer.U32((uint)destination);
                writer.U32((uint)source);
                break;
            }

            case Immediate.MemoryInit:
            {
                var first = Next(items, ref index, node);
                if (TryReadIndex(items, ref index, _dataSpace, out var segment))
                {
                    writer.U32((uint)segment);
                    writer.U32((uint)ResolveIndex(first, _memorySpace));
                }
                else
                {
                    writer.U32((uint)ResolveIndex(first, _dataSpace));
                    writer.U32(0);
                }

                break;
            }

            case Immediate.MemArg:
            {
                TryReadIndex(items, ref index, _memorySpace, out var memory);
                WriteMemArg(items, ref index, info.Alignment, writer, memory);
                break;
            }

            case Immediate.MemArgLane:
            {
                // memory? memarg lane: a number is the memory only when a lane, or an offset or an alignment, follows it
                var memory = 0;
                if (index < items.Count && (items[index].Kind == TokenKind.Id || (index + 1 < items.Count && (items[index + 1] is { IsList: false, Kind: TokenKind.Number } || IsMemArg(items[index + 1])))))
                {
                    TryReadIndex(items, ref index, _memorySpace, out memory);
                }

                WriteMemArg(items, ref index, info.Alignment, writer, memory);
                writer.Byte(ReadLane(Next(items, ref index, node)));
                break;
            }

            case Immediate.I32:
            {
                writer.S64(ReadInteger(Next(items, ref index, node), bits: 32));
                break;
            }

            case Immediate.I64:
            {
                writer.S64(ReadInteger(Next(items, ref index, node), bits: 64));
                break;
            }

            case Immediate.F32:
            {
                WriteLittleEndian(ReadFloat(Next(items, ref index, node), bits: 32), 4, writer);
                break;
            }

            case Immediate.F64:
            {
                WriteLittleEndian(ReadFloat(Next(items, ref index, node), bits: 64), 8, writer);
                break;
            }

            case Immediate.V128:
                WriteV128(items, ref index, node, writer);
                break;

            case Immediate.Shuffle:
                for (var i = 0; i < 16; i++)
                {
                    writer.Byte(ReadLane(Next(items, ref index, node)));
                }

                break;

            case Immediate.Lane:
                writer.Byte(ReadLane(Next(items, ref index, node)));
                break;

            case Immediate.HeapType:
                WriteHeapType(Next(items, ref index, node), writer);
                break;

            case Immediate.StructField:
            {
                var typeNode = Next(items, ref index, node);
                var typeIndex = ResolveIndex(typeNode, _typeSpace);
                writer.U32((uint)typeIndex);
                var field = Next(items, ref index, node);
                if (field is { IsList: false, Kind: TokenKind.Id })
                {
                    if (typeIndex >= _types.Count || !_types[typeIndex].FieldNames.TryGetValue(field.Text, out var fieldIndex))
                        throw new WatException("unknown field $" + field.Text, field.Position);

                    writer.U32((uint)fieldIndex);
                }
                else
                {
                    writer.U32((uint)ResolveIndex(field, _typeSpace));
                }

                break;
            }

            case Immediate.TwoTypes:
                writer.U32((uint)ResolveIndex(Next(items, ref index, node), _typeSpace));
                writer.U32((uint)ResolveIndex(Next(items, ref index, node), _typeSpace));
                break;

            case Immediate.TypeAndCount:
            {
                writer.U32((uint)ResolveIndex(Next(items, ref index, node), _typeSpace));
                var count = Next(items, ref index, node);
                if (!WatNumbers.TryParseUnsigned(GetNumberText(count), uint.MaxValue, out var value))
                    throw new WatException("malformed count", count.Position);

                writer.U32(value);
                break;
            }

            case Immediate.TypeAndData:
                writer.U32((uint)ResolveIndex(Next(items, ref index, node), _typeSpace));
                writer.U32((uint)ResolveIndex(Next(items, ref index, node), _dataSpace));
                break;

            case Immediate.TypeAndElement:
                writer.U32((uint)ResolveIndex(Next(items, ref index, node), _typeSpace));
                writer.U32((uint)ResolveIndex(Next(items, ref index, node), _elementSpace));
                break;

            case Immediate.Fence:
                writer.Byte(0);
                break;

            default:
                throw new WatException("unsupported immediate", node.Position);
        }
    }

    private static SNode Next(List<SNode> items, ref int index, SNode instruction)
    {
        if (index >= items.Count)
            throw new WatException("missing immediate of " + instruction, instruction.Position);

        return items[index++];
    }

    /// <summary>The heap type of a reference type written in <paramref name="type"/> (a shorthand is its heap type).</summary>
    private static ReadOnlySpan<byte> GetHeapType(ByteWriter type) => type.WrittenSpan[0] is 0x63 or 0x64 ? type.WrittenSpan[1..] : type.WrittenSpan;

    /// <summary>The text of a number: the infinities and the NaN are keywords. A string or an identifier is not a number.</summary>
    private static ReadOnlySpan<char> GetNumberText(SNode node)
    {
        if (node is not { IsList: false, Kind: TokenKind.Number or TokenKind.Keyword })
            throw new WatException("expected a number", node.Position);

        return node.Text.AsSpan();
    }

    public static long ReadInteger(SNode node, int bits)
    {
        if (!WatNumbers.TryParseInteger(GetNumberText(node), bits, out var value))
            throw new WatException("constant out of range", node.Position);

        return value;
    }

    /// <summary>Reads a float of 32 or 64 bits, and returns its bits.</summary>
    public static ulong ReadFloat(SNode node, int bits)
    {
        var text = GetNumberText(node);
        if (bits == 32 && WatNumbers.TryParseF32(text, out var single))
            return single;

        if (bits == 64 && WatNumbers.TryParseF64(text, out var value))
            return value;

        throw new WatException("constant out of range", node.Position);
    }

    public static void WriteLittleEndian(ulong value, int byteCount, ByteWriter writer)
    {
        for (var i = 0; i < byteCount; i++)
        {
            writer.Byte((byte)(value >> (8 * i)));
        }
    }

    private static byte ReadLane(SNode node)
    {
        if (node is not { IsList: false, Kind: TokenKind.Number } || !WatNumbers.TryParseUnsigned(node.Text.AsSpan(), 255, out var lane))
            throw new WatException("malformed lane index", node.Position);

        return (byte)lane;
    }

    /// <summary>Whether a node is the offset or the alignment of a memory access: <c>offset=n</c> or <c>align=n</c>.</summary>
    private static bool IsMemArg(SNode node) => IsMemArg(node, "offset=") || IsMemArg(node, "align=");

    private static bool IsMemArg(SNode node, string prefix) => node is { IsList: false, Kind: TokenKind.Keyword } && node.Text.StartsWith(prefix, StringComparison.Ordinal);

    private static bool TryReadMemArg(List<SNode> items, ref int index, string prefix, out ulong value)
    {
        value = 0;
        if (index >= items.Count || !IsMemArg(items[index], prefix))
            return false;

        if (!WatNumbers.TryParseUnsigned(items[index].Text.AsSpan(prefix.Length), ulong.MaxValue, out value))
            throw new WatException("malformed offset or alignment", items[index].Position);

        index++;
        return true;
    }

    private static void WriteMemArg(List<SNode> items, ref int index, int naturalAlignment, ByteWriter writer, int memory)
    {
        TryReadMemArg(items, ref index, "offset=", out var offset);
        var alignment = naturalAlignment;
        if (TryReadMemArg(items, ref index, "align=", out var value))
        {
            if (value == 0 || (value & (value - 1)) != 0)
                throw new WatException("alignment must be a power of two", items[index - 1].Position);

            alignment = WatNumbers.Log2(value);
        }

        if (memory != 0)
        {
            writer.U32((uint)alignment | 0x40);
            writer.U32((uint)memory);
        }
        else
        {
            writer.U32((uint)alignment);
        }

        writer.U32(offset);
    }

    private static void WriteV128(List<SNode> items, ref int index, SNode instruction, ByteWriter writer)
    {
        var shape = Next(items, ref index, instruction);
        var bits = shape is { IsList: false, Kind: TokenKind.Keyword } ? shape.Text switch
        {
            "i8x16" => 8,
            "i16x8" => 16,
            "i32x4" or "f32x4" => 32,
            "i64x2" or "f64x2" => 64,
            _ => 0,
        } : 0;
        if (bits == 0)
            throw new WatException("malformed lane shape", shape.Position);

        for (var i = 0; i < 128 / bits; i++)
        {
            var lane = Next(items, ref index, instruction);
            WriteLittleEndian(shape.Text[0] == 'f' ? ReadFloat(lane, bits) : (ulong)ReadInteger(lane, bits), bits / 8, writer);
        }
    }
}
