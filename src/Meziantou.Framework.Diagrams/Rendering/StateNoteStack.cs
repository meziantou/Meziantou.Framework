namespace Meziantou.Framework.Diagrams.Rendering;

/// <summary>The notes on one side of a state, one below the other.</summary>
internal sealed class StateNoteStack
{
    private const double Gap = 8;
    private readonly List<TextBlock> _notes;

    private StateNoteStack(List<TextBlock> notes)
    {
        _notes = notes;
        foreach (var note in notes)
        {
            var (width, height) = NoteRenderer.Measure(note);
            Width = Math.Max(Width, width);
            Height += height + (Height > 0 ? Gap : 0);
        }
    }

    public double Width { get; }

    public double Height { get; }

    public bool IsEmpty => _notes.Count is 0;

    public static StateNoteStack Create(IEnumerable<StateNote> notes, DiagramRenderContext context) => new([.. notes.Select(note => context.Text(note.Text, maxWidth: 200))]);

    /// <summary>Draws the notes next to a state, joined to it by dashed lines.</summary>
    /// <param name="target">The group of the state.</param>
    /// <param name="context">The context.</param>
    /// <param name="state">The rectangle of the state.</param>
    /// <param name="above">Whether the notes are above or below the state, or else on its left or its right.</param>
    /// <param name="gap">The space between the state and the notes.</param>
    /// <param name="isAfter">Whether the notes are below or on the right.</param>
    public void Draw(SceneGroup target, DiagramRenderContext context, SceneBounds state, bool above, double gap, bool isAfter)
    {
        var y = above ? (isAfter ? state.Bottom + gap : state.Y - gap - Height) : state.CenterY - (Height / 2);
        var previousBottom = above && isAfter ? state.Bottom : (double?)null;
        foreach (var note in _notes)
        {
            var (width, height) = NoteRenderer.Measure(note);
            var x = above ? state.CenterX : isAfter ? state.Right + gap + (width / 2) : state.X - gap - (width / 2);
            var centerY = y + (height / 2);
            if (above)
            {
                // The line goes from the state to the first note, then from a note to the next one
                if (previousBottom is { } bottom)
                {
                    AddLink(x, bottom, x, y);
                }

                previousBottom = y + height;
            }
            else
            {
                AddLink(isAfter ? state.Right : state.X, state.CenterY, isAfter ? x - (width / 2) : x + (width / 2), centerY);
            }

            NoteRenderer.Draw(target, context, note, x, centerY);
            y += height + Gap;
        }

        if (above && !isAfter && previousBottom is { } last)
        {
            AddLink(state.CenterX, last, state.CenterX, state.Y);
        }

        void AddLink(double x1, double y1, double x2, double y2) => target.Add(new SceneLine(x1, y1, x2, y2) { Stroke = context.Theme.LineColor, StrokeWidth = context.Theme.StrokeWidth, StrokeDashArray = [3, 3] });
    }
}
