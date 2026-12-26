using System.Text;

namespace Meziantou.Framework.Mermaid.Internals.StateDiagrams;

/// <summary>
/// Writes a <see cref="StateDiagram"/> as Mermaid. Every state is declared in its region before the transitions, so the
/// states mentioned by the transitions are already in their region; the start and end states are written <c>[*]</c>, in
/// the region they belong to.
/// </summary>
internal static class StateDiagramWriter
{
    public static void Write(StringBuilder builder, StateDiagram diagram)
    {
        var configuration = new List<string>();
        if (diagram.Padding != 8)
        {
            configuration.Add("diagramPadding: " + MermaidStyle.Number(diagram.Padding));
        }

        MermaidWriterHelpers.WriteFrontMatter(builder, diagram, "state", configuration);
        builder.Append("stateDiagram-v2\n");
        if (diagram.Direction is not DiagramDirection.TopToBottom)
        {
            builder.Append("    direction ").Append(MermaidCommon.FormatDirection(diagram.Direction)).Append('\n');
        }

        MermaidWriterHelpers.WriteAccessibility(builder, diagram, 1);

        // The region of each state, to write the transitions of the start and end states in it
        var regionOf = new Dictionary<StateDiagramState, StateDiagramRegion?>(ReferenceEqualityComparer.Instance);
        foreach (var state in diagram.States)
        {
            regionOf.TryAdd(state, null);
        }

        foreach (var state in diagram.EnumerateStates())
        {
            foreach (var region in state.Regions)
            {
                foreach (var child in region.States)
                {
                    regionOf.TryAdd(child, region);
                }
            }
        }

        var used = ValidateSpecialStates(diagram, regionOf);
        var transitionsOf = new Dictionary<StateDiagramRegion, List<StateTransition>>(ReferenceEqualityComparer.Instance);
        var rootTransitions = new List<StateTransition>();
        foreach (var transition in diagram.Transitions)
        {
            var special = IsSpecial(transition.From) ? transition.From : IsSpecial(transition.To) ? transition.To : null;
            var region = special is not null && regionOf.TryGetValue(special, out var specialRegion) ? specialRegion : null;
            if (IsSpecial(transition.From) && IsSpecial(transition.To) && regionOf.GetValueOrDefault(transition.From) != regionOf.GetValueOrDefault(transition.To))
                throw new ArgumentException("A transition between start or end states of different regions cannot be written as Mermaid.", nameof(diagram));

            if (region is null)
            {
                rootTransitions.Add(transition);
            }
            else
            {
                if (!transitionsOf.TryGetValue(region, out var list))
                {
                    transitionsOf[region] = list = [];
                }

                list.Add(transition);
            }
        }

        var context = new WriterContext(transitionsOf, used);
        foreach (var state in diagram.States)
        {
            WriteState(builder, state, 1, context);
        }

        // A state of no region that a transition or a note names is declared too
        foreach (var state in diagram.Transitions.SelectMany(transition => new[] { transition.From, transition.To }).Concat(diagram.Notes.Select(note => note.State)).Distinct())
        {
            if (!regionOf.ContainsKey(state) && !context.Written.Contains(state))
            {
                WriteState(builder, state, 1, context);
            }
        }

        foreach (var transition in rootTransitions)
        {
            WriteTransition(builder, transition, 1, context);
        }

        foreach (var note in diagram.Notes)
        {
            var position = note.Position is StateNotePosition.Left ? "left" : "right";
            var lines = MermaidText.EncodePlain(note.Text.Text).Split("<br>").Select(line => line.Trim()).ToList();
            if (lines.Count == 1)
            {
                builder.Append("    note ").Append(position).Append(" of ").Append(FormatId(note.State)).Append(" : ").Append(lines[0]).Append('\n');
            }
            else
            {
                builder.Append("    note ").Append(position).Append(" of ").Append(FormatId(note.State)).Append('\n');
                foreach (var line in lines)
                {
                    if (line is "end note")
                        throw new ArgumentException("A note cannot contain the line 'end note' in Mermaid.", nameof(diagram));

                    builder.Append("        ").Append(line).Append('\n');
                }

                builder.Append("    end note\n");
            }
        }

        foreach (var (name, style) in diagram.ClassDefinitions)
        {
            ValidateClassName(name);
            builder.Append("    classDef ").Append(name).Append(' ').Append(MermaidStyle.Format(style)).Append('\n');
        }

        foreach (var state in context.Written)
        {
            if (IsSpecial(state))
                continue;

            foreach (var className in state.CssClasses)
            {
                ValidateClassName(className);
                builder.Append("    class ").Append(FormatId(state)).Append(' ').Append(className).Append('\n');
            }

            if (!MermaidStyle.IsEmpty(state.Style))
            {
                builder.Append("    style ").Append(FormatId(state)).Append(' ').Append(MermaidStyle.Format(state.Style!)).Append('\n');
            }
        }
    }

    /// <summary>
    /// Checks that the start and end states read back: Mermaid has one start state and one end state in each region, written
    /// <c>[*]</c>, whose kind comes from the side of the transition.
    /// </summary>
    /// <returns>The states of the transitions.</returns>
    private static HashSet<StateDiagramState> ValidateSpecialStates(StateDiagram diagram, Dictionary<StateDiagramState, StateDiagramRegion?> regionOf)
    {
        var used = new HashSet<StateDiagramState>(ReferenceEqualityComparer.Instance);
        foreach (var transition in diagram.Transitions)
        {
            if (transition.To.Kind is StateKind.Start)
                throw new ArgumentException($"A transition ends at the start state '{transition.To.Id}': it cannot be written as Mermaid.", nameof(diagram));

            if (transition.From.Kind is StateKind.End)
                throw new ArgumentException($"A transition starts at the end state '{transition.From.Id}': it cannot be written as Mermaid.", nameof(diagram));

            used.Add(transition.From);
            used.Add(transition.To);
        }

        var root = new StateDiagramRegion();
        var states = new Dictionary<(StateDiagramRegion Region, StateKind Kind), StateDiagramState>();
        foreach (var state in regionOf.Keys.Concat(used).Where(IsSpecial))
        {
            var region = regionOf.GetValueOrDefault(state) ?? root;
            if (!states.TryAdd((region, state.Kind), state) && states[(region, state.Kind)] != state)
                throw new ArgumentException($"The state '{state.Id}' cannot be written as Mermaid: a region has one start state and one end state.", nameof(diagram));

            if (state.IsComposite || !MermaidStyle.IsEmpty(state.Style))
                throw new ArgumentException($"The start or end state '{state.Id}' cannot be written as Mermaid: it has regions or a style.", nameof(diagram));

            if (state.Kind is StateKind.End && (!used.Contains(state) || state.Label is { IsEmpty: false }))
                throw new ArgumentException($"The end state '{state.Id}' cannot be written as Mermaid: it has a label, or no transition ends at it.", nameof(diagram));
        }

        return used;
    }

    private static void WriteState(StringBuilder builder, StateDiagramState state, int indent, WriterContext context)
    {
        if (IsSpecial(state))
        {
            // A start state is a statement when no transition uses it
            if (!context.Used.Contains(state))
            {
                builder.AppendIndent(indent).Append(FormatReference(state, context)).Append('\n');
            }

            WriteLabel(builder, state, "[*]", indent);
            return;
        }

        if (!context.Written.Add(state) || !context.Ids.Add(state.Id))
            throw new ArgumentException($"The state '{state.Id}' is in the diagram twice.", nameof(state));

        if (indent > 64)
            throw new ArgumentException("The composite states are nested too deeply.", nameof(state));

        var id = FormatId(state);
        builder.AppendIndent(indent).Append("state ").Append(id);
        builder.Append(state.Kind switch
        {
            StateKind.Choice => " <<choice>>",
            StateKind.Fork => " <<fork>>",
            StateKind.Join => " <<join>>",
            _ => string.Empty,
        });

        if (state.IsComposite)
        {
            builder.Append(" {\n");
            if (state.Direction is { } direction)
            {
                builder.AppendIndent(indent + 1).Append("direction ").Append(MermaidCommon.FormatDirection(direction)).Append('\n');
            }

            for (var i = 0; i < state.Regions.Count; i++)
            {
                if (i > 0)
                {
                    builder.AppendIndent(indent + 1).Append("--\n");
                }

                var region = state.Regions[i];
                foreach (var child in region.States)
                {
                    WriteState(builder, child, indent + 1, context);
                }

                if (context.TransitionsOf.TryGetValue(region, out var transitions))
                {
                    foreach (var transition in transitions)
                    {
                        WriteTransition(builder, transition, indent + 1, context);
                    }
                }
            }

            builder.AppendIndent(indent).Append("}\n");
        }
        else
        {
            builder.Append('\n');
        }

        WriteLabel(builder, state, id, indent);
    }

    private static void WriteLabel(StringBuilder builder, StateDiagramState state, string id, int indent)
    {
        if (state.Label is not { } label)
            return;

        if (label.IsEmpty)
        {
            // Mermaid has no empty description: the state would show its identifier instead of nothing
            if (state.Kind is StateKind.Normal)
                throw new ArgumentException($"The state '{state.Id}' has an empty label, which cannot be written as Mermaid: use null to show its identifier.", nameof(state));

            return;
        }

        // A description without text is ignored: a label with blank lines is one description
        var lines = MermaidText.EncodePlain(label.Text).Split("<br>").Select(line => line.Trim()).ToList();
        if (lines.Contains(string.Empty, StringComparer.Ordinal))
        {
            lines = [string.Join("<br>", lines)];
        }

        foreach (var line in lines.Where(line => line.Length > 0))
        {
            builder.AppendIndent(indent).Append(id).Append(" : ").Append(line).Append('\n');
        }
    }

    private static void WriteTransition(StringBuilder builder, StateTransition transition, int indent, WriterContext context)
    {
        builder.AppendIndent(indent).Append(FormatReference(transition.From, context)).Append(" --> ").Append(FormatReference(transition.To, context));
        if (transition.Label is { IsEmpty: false } label)
        {
            var text = MermaidText.EncodePlain(label.Text).Trim();
            if (text.Length > 0)
            {
                builder.Append(" : ").Append(text);
            }
        }

        builder.Append('\n');
    }

    private static bool IsSpecial(StateDiagramState state) => state.Kind is StateKind.Start or StateKind.End;

    private static string FormatReference(StateDiagramState state, WriterContext context)
    {
        if (!IsSpecial(state))
            return FormatId(state);

        // The class statement cannot name a start or end state: the first reference has its classes
        if (!context.Written.Add(state) || state.CssClasses.Count is 0)
            return "[*]";

        foreach (var className in state.CssClasses)
        {
            if (className.Length is 0 || !className.All(c => char.IsLetterOrDigit(c) || c is '_' or '-'))
                throw new ArgumentException($"The class name '{className}' cannot be written as Mermaid after a start or end state: use letters, digits, '_' and '-'.", nameof(state));
        }

        return "[*]:::" + string.Join(":::", state.CssClasses);
    }

    private static string FormatId(StateDiagramState state)
    {
        if (!StateDiagramParser.IsValidId(state.Id) || StateDiagramParser.IsKeyword(state.Id))
            throw new ArgumentException($"The state '{state.Id}' cannot be written as Mermaid.", nameof(state));

        return state.Id;
    }

    private static void ValidateClassName(string name)
    {
        if (name.Length is 0 || MermaidCommon.IsComment(name) || name.Any(c => char.IsWhiteSpace(c) || c is ',' or ';'))
            throw new ArgumentException($"The class name '{name}' cannot be written as Mermaid.", nameof(name));
    }

    private sealed class WriterContext(Dictionary<StateDiagramRegion, List<StateTransition>> transitionsOf, HashSet<StateDiagramState> used)
    {
        /// <summary>Gets the states of the transitions.</summary>
        public HashSet<StateDiagramState> Used { get; } = used;

        public HashSet<StateDiagramState> Written { get; } = new(ReferenceEqualityComparer.Instance);

        public HashSet<string> Ids { get; } = new(StringComparer.Ordinal);

        public Dictionary<StateDiagramRegion, List<StateTransition>> TransitionsOf { get; } = transitionsOf;
    }
}
