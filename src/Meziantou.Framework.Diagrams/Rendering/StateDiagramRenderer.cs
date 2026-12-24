using Meziantou.Framework.Diagrams.Layout;

namespace Meziantou.Framework.Diagrams.Rendering;

internal static class StateDiagramRenderer
{
    private const double NoteGap = 16;

    // The space along the flow between the notes and the transitions that go around them, and the length of the transitions
    // beside the notes, which holds an arrowhead
    private const double NoteClearance = 8;
    private const double NoteStub = 12;

    public static SceneBounds Render(StateDiagram diagram, DiagramRenderContext context, SceneGroup group)
    {
        var theme = context.Theme;
        var horizontal = diagram.Direction.IsHorizontal();
        var model = new GraphModel { Direction = diagram.Direction.ToLayout() };
        var clusters = new Dictionary<StateDiagramState, GraphCluster>(ReferenceEqualityComparer.Instance);
        var nodes = new Dictionary<StateDiagramState, GraphNode>(ReferenceEqualityComparer.Instance);
        var notesOf = new Dictionary<StateDiagramState, List<StateNote>>(ReferenceEqualityComparer.Instance);
        foreach (var note in diagram.Notes)
        {
            if (!notesOf.TryGetValue(note.State, out var list))
            {
                notesOf[note.State] = list = [];
            }

            list.Add(note);
        }
        foreach (var state in diagram.States)
        {
            AddState(state, parent: null, depth: 0);
        }

        foreach (var transition in diagram.Transitions)
        {
            var (from, fromCluster) = Resolve(transition.From);
            var (to, toCluster) = Resolve(transition.To);
            model.Edges.Add(new GraphEdge
            {
                Source = from,
                SourceCluster = fromCluster,
                Target = to,
                TargetCluster = toCluster,
                Label = transition.Label is { IsEmpty: false } label ? context.Text(label) : null,
                Color = theme.LineColor,
                MarkerColor = theme.LineColor,
                StrokeWidth = theme.StrokeWidth,
                EndMarker = EdgeMarker.Arrow,
                LabelColor = theme.TextColor,
                LabelBackground = theme.EdgeLabelBackground,
                CssClass = "transition",
            });
        }

        // The notes of a composite state are nodes next to it
        foreach (var (state, notes) in notesOf)
        {
            if (!state.IsComposite || !clusters.TryGetValue(state, out var cluster))
                continue;

            foreach (var note in notes)
            {
                var noteNode = NoteRenderer.CreateNote(model, context, note.Text, cluster.Parent);
                model.Edges.Add(new GraphEdge { Source = noteNode, TargetCluster = cluster, Color = theme.LineColor, StrokeWidth = theme.StrokeWidth, StrokeDashArray = [3, 3], CssClass = "note-link" });
            }
        }

        return GraphRenderer.Render(model, context, group);

        (GraphNode? Node, GraphCluster? Cluster) Resolve(StateDiagramState state)
        {
            if (clusters.TryGetValue(state, out var cluster))
                return (null, cluster);

            if (!nodes.TryGetValue(state, out var node))
            {
                node = CreateNode(state, cluster: null);
                nodes[state] = node;
            }

            return (node, null);
        }

        void AddState(StateDiagramState state, GraphCluster? parent, int depth)
        {
            if (nodes.ContainsKey(state) || clusters.ContainsKey(state))
                return;

            if (!state.IsComposite)
            {
                nodes[state] = CreateNode(state, parent);
                return;
            }

            if (depth > Nesting.MaxGroupDepth)
            {
                // The composite states nested too deeply have no frame: they are nodes, next to the states they contain
                foreach (var nested in Nesting.Descendants(state, item => item.Regions.SelectMany(region => region.States)).Prepend(state))
                {
                    if (!nodes.ContainsKey(nested) && !clusters.ContainsKey(nested))
                    {
                        nodes[nested] = CreateNode(nested, parent);
                    }
                }

                return;
            }

            var style = ResolveStyle(state);
            var title = context.Text(state.Label ?? state.Id, style.FontSize, style.Bold ?? false, style.Italic ?? false);
            var header = title.Height + 12;
            var cluster = new GraphCluster { Parent = parent, TitleSpace = header, TitleWidth = title.Width + 16, Direction = state.Direction?.ToLayout() };
            cluster.Draw = (target, bounds) =>
            {
                var stateGroup = target.Add(new SceneGroup { CssClass = StyleHelpers.ToCssClass(state.CssClasses, "composite-state"), Opacity = style.Opacity ?? 1 });
                stateGroup.SetDataAttribute("id", state.Id);
                var stroke = style.Stroke ?? theme.NodeBorderColor;
                stateGroup.Add(new SceneRectangle(bounds.X, bounds.Y, bounds.Width, bounds.Height) { Fill = style.Fill ?? theme.CompositeTitleBackground, Stroke = stroke, StrokeWidth = style.StrokeWidth ?? theme.StrokeWidth, CornerRadius = 5 });
                stateGroup.Add(new SceneRectangle(bounds.X + 1, bounds.Y + header, Math.Max(0, bounds.Width - 2), Math.Max(0, bounds.Height - header - 1)) { Fill = theme.CompositeBackground });
                stateGroup.Add(new SceneLine(bounds.X, bounds.Y + header, bounds.Right, bounds.Y + header) { Stroke = stroke, StrokeWidth = theme.StrokeWidth });
                title.Draw(stateGroup, bounds.CenterX, bounds.Y + (header / 2), style.TextColor ?? theme.NodeTextColor);
            };
            clusters[state] = cluster;
            model.Clusters.Add(cluster);
            if (state.Regions.Count == 1)
            {
                foreach (var child in state.Regions[0].States)
                {
                    AddState(child, cluster, depth + 1);
                }

                return;
            }

            // Concurrent regions: dashed frames side by side
            foreach (var region in state.Regions)
            {
                var regionCluster = new GraphCluster { Parent = cluster, TitleSpace = 0 };
                regionCluster.Draw = (target, bounds) => target.Add(new SceneRectangle(bounds.X, bounds.Y, bounds.Width, bounds.Height) { Stroke = theme.NodeBorderColor, StrokeWidth = theme.StrokeWidth, StrokeDashArray = [5, 5], CssClass = "region" });
                model.Clusters.Add(regionCluster);
                foreach (var child in region.States)
                {
                    AddState(child, regionCluster, depth + 1);
                }
            }
        }

        GraphNode CreateNode(StateDiagramState state, GraphCluster? cluster)
        {
            var style = ResolveStyle(state);
            var label = context.Text(state.Label ?? state.Id, style.FontSize, style.Bold ?? false, style.Italic ?? false, maxWidth: 200);
            var shape = state.Kind switch
            {
                StateKind.Start => new ShapeDrawing { Width = 14, Height = 14, Outline = Geometry.Ellipse(0, 0, 7, 7), ShowLabel = false },
                StateKind.End => new ShapeDrawing { Width = 14, Height = 14, Outline = Geometry.Ellipse(0, 0, 7, 7), ShowLabel = false },
                StateKind.Choice => new ShapeDrawing { Width = 28, Height = 28, Outline = Geometry.Polygon((0, -14), (14, 0), (0, 14), (-14, 0)), ShowLabel = false },
                StateKind.Fork or StateKind.Join => horizontal
                    ? new ShapeDrawing { Width = 10, Height = 70, Outline = Shapes.Rectangle(10, 70), ShowLabel = false }
                    : new ShapeDrawing { Width = 70, Height = 10, Outline = Shapes.Rectangle(70, 10), ShowLabel = false },
                _ => Shapes.Create(FlowchartNodeShape.RoundedRectangle, Math.Max(label.Width, 30), label.Height),
            };

            var node = model.AddNode(shape.Width, shape.Height, cluster);
            var notes = notesOf.TryGetValue(state, out var stateNotes) ? stateNotes : [];
            var leftNotes = StateNoteStack.Create(notes.Where(note => note.Position is StateNotePosition.Left), context);
            var rightNotes = StateNoteStack.Create(notes.Where(note => note.Position is StateNotePosition.Right), context);

            // The notes are across the flow, where no transition goes: beside the state in a vertical diagram, above and below it
            // in a horizontal one. The state is offset from the center of the node by its notes.
            var flowIsHorizontal = false;
            var offset = default(LayoutPoint);
            node.Intersect = (center, toward) => shape.Intersect(new LayoutPoint(center.X + offset.X, center.Y + offset.Y), toward);
            if (notes.Count > 0)
            {
                node.Arrange = horizontal =>
                {
                    flowIsHorizontal = horizontal;
                    var before = leftNotes.IsEmpty ? 0 : (horizontal ? leftNotes.Height : leftNotes.Width) + NoteGap;
                    var after = rightNotes.IsEmpty ? 0 : (horizontal ? rightNotes.Height : rightNotes.Width) + NoteGap;
                    if (horizontal)
                    {
                        node.Width = Math.Max(Math.Max(leftNotes.Width, rightNotes.Width) + (2 * NoteClearance), shape.Width + (2 * NoteStub));
                        node.Height = before + shape.Height + after;
                        offset = new LayoutPoint(0, (before - after) / 2);
                    }
                    else
                    {
                        node.Width = before + shape.Width + after;
                        node.Height = Math.Max(Math.Max(leftNotes.Height, rightNotes.Height) + (2 * NoteClearance), shape.Height + (2 * NoteStub));
                        offset = new LayoutPoint((before - after) / 2, 0);
                    }
                };

                // The transitions turn before the notes, then go straight to the state
                node.Approach = (center, from) => flowIsHorizontal
                    ? Approach(center, new LayoutPoint(from.X < center.X ? -1 : 1, 0), node.Width / 2)
                    : Approach(center, new LayoutPoint(0, from.Y < center.Y ? -1 : 1), node.Height / 2);
            }

            node.Draw = (target, x, y) =>
            {
                var stateGroup = target.Add(new SceneGroup { CssClass = StyleHelpers.ToCssClass(state.CssClasses, "state"), Opacity = style.Opacity ?? 1 });
                stateGroup.SetDataAttribute("id", state.Id);
                var stateX = x + offset.X;
                y += offset.Y;
                switch (state.Kind)
                {
                    case StateKind.Start:
                        stateGroup.Add(new SceneCircle(stateX, y, 7) { Fill = style.Fill ?? theme.SpecialStateColor, Stroke = style.Stroke ?? theme.SpecialStateColor });
                        break;
                    case StateKind.End:
                        stateGroup.Add(new SceneCircle(stateX, y, 7) { Fill = style.Fill ?? theme.InnerEndBackground, Stroke = style.Stroke ?? theme.SpecialStateColor, StrokeWidth = 1.5 });
                        stateGroup.Add(new SceneCircle(stateX, y, 4.5) { Fill = theme.SpecialStateColor });
                        break;
                    case StateKind.Fork or StateKind.Join:
                        StyleHelpers.DrawShape(stateGroup, shape, stateX, y, style.Fill ?? theme.SpecialStateColor, style.Stroke ?? theme.SpecialStateColor, theme.StrokeWidth, dashes: null);
                        break;
                    default:
                        StyleHelpers.DrawShape(stateGroup, shape, stateX, y, style.Fill ?? theme.NodeBackground, style.Stroke ?? theme.NodeBorderColor, style.StrokeWidth ?? theme.StrokeWidth, style.StrokeDashArray);
                        if (state.Kind is StateKind.Normal)
                        {
                            label.Draw(stateGroup, stateX, y, style.TextColor ?? theme.NodeTextColor);
                        }

                        break;
                }

                var bounds = new SceneBounds(stateX - (shape.Width / 2), y - (shape.Height / 2), shape.Width, shape.Height);
                leftNotes.Draw(stateGroup, context, bounds, flowIsHorizontal, NoteGap, isAfter: false);
                rightNotes.Draw(stateGroup, context, bounds, flowIsHorizontal, NoteGap, isAfter: true);
            };
            return node;

            IReadOnlyList<LayoutPoint> Approach(LayoutPoint center, LayoutPoint side, double half)
            {
                // The second point keeps the curve straight beside the notes
                var x = center.X + offset.X;
                var y = center.Y + offset.Y;
                var inside = half - (NoteStub / 2);
                return [new(x + (side.X * half), y + (side.Y * half)), new(x + (side.X * inside), y + (side.Y * inside))];
            }
        }

        DiagramStyle ResolveStyle(StateDiagramState state)
        {
            var style = new DiagramStyle();
            if (state.Kind is StateKind.Normal && diagram.ClassDefinitions.TryGetValue("default", out var defaultStyle))
            {
                style = style.Merge(defaultStyle);
            }

            foreach (var name in state.CssClasses)
            {
                if (diagram.ClassDefinitions.TryGetValue(name, out var classStyle))
                {
                    style = style.Merge(classStyle);
                }
            }

            return style.Merge(state.Style);
        }
    }
}
