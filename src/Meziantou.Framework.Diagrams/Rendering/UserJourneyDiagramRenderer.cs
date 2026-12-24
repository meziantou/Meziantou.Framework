namespace Meziantou.Framework.Diagrams.Rendering;

/// <summary>
/// Draws the user journeys as Mermaid: the legend of the actors on the left, the sections above their tasks, a face per
/// task at the height of its score, and an arrow for the time.
/// </summary>
internal static class UserJourneyDiagramRenderer
{
    private const double TaskWidth = 150;
    private const double MinBoxHeight = 50;
    private const double BoxTextMargin = 2;
    private const double TaskMargin = 50;
    private const double SectionY = 50;
    private const double FaceTop = 300;
    private const double FaceStep = 30;
    private const double LineBottom = 450;
    private const double ActorStep = 10;
    private const double FaceRadius = 15;
    private const double ActorRadius = 7;
    private const double LegendLabelWidth = 360;
    private const double LeftMargin = 150;

    // The colors of the actors and of the faces of Mermaid
    private static readonly SceneColor[] ActorColors = [(SceneColor)"#8FBC8F", (SceneColor)"#7CFC00", (SceneColor)"#00FFFF", (SceneColor)"#20B2AA", (SceneColor)"#B0E0E6", (SceneColor)"#FFFFE0"];
    private static readonly SceneColor FaceColor = (SceneColor)"#FFF8DC";
    private static readonly SceneColor FaceStroke = (SceneColor)"#999999";
    private static readonly SceneColor DetailColor = (SceneColor)"#666666";

    public static SceneBounds Render(UserJourneyDiagram diagram, DiagramRenderContext context, SceneGroup group)
    {
        var theme = context.Theme;
        var bounds = new BoundsBuilder();
        var actors = diagram.GetActors();
        var actorColors = new Dictionary<string, SceneColor>(StringComparer.Ordinal);
        for (var i = 0; i < actors.Count; i++)
        {
            actorColors[actors[i]] = ActorColors[i % ActorColors.Length];
        }

        // The legend: a dot and the name of each actor
        var legend = group.Add(new SceneGroup { CssClass = "legend" });
        var legendWidth = 0.0;
        var y = 60.0;
        foreach (var actor in actors)
        {
            var label = context.Text(actor, maxWidth: LegendLabelWidth);
            legend.Add(new SceneCircle(20, y, ActorRadius) { Fill = actorColors[actor], Stroke = SceneColor.Black, StrokeWidth = 1 });
            label.Draw(legend, 40 + (label.Width / 2), y - 7 + (label.Height / 2), theme.TextColor);
            bounds.Add(new SceneBounds(20 - ActorRadius, y - ActorRadius, 40 + label.Width - (20 - ActorRadius), Math.Max(2 * ActorRadius, label.Height)));
            if (label.Width > 75)
            {
                legendWidth = Math.Max(legendWidth, label.Width);
            }

            y += Math.Max(20, label.Height);
        }

        // The boxes are high enough for their texts, and what is below them moves down
        var sectionTexts = new Dictionary<UserJourneySection, TextBlock>(ReferenceEqualityComparer.Instance);
        var taskTexts = new Dictionary<UserJourneyTask, TextBlock>(ReferenceEqualityComparer.Instance);
        foreach (var section in diagram.Sections)
        {
            if (section.Tasks.Count is 0)
                continue;

            sectionTexts[section] = context.Text(section.Name, context.FontSize * 0.875, maxWidth: GetSectionWidth(section) - 10);
            foreach (var task in section.Tasks)
            {
                taskTexts[task] = context.Text(task.Name, context.FontSize * 0.875, maxWidth: TaskWidth - 10);
            }
        }

        var sectionHeight = GetBoxHeight(sectionTexts.Values);
        var taskHeight = GetBoxHeight(taskTexts.Values);
        var taskY = SectionY + sectionHeight + 10;
        var shift = sectionHeight + taskHeight - (2 * MinBoxHeight);
        var lineBottom = LineBottom + shift;
        var left = LeftMargin + legendWidth;
        var fills = GetSectionFills(theme);
        var tasksGroup = group.Add(new SceneGroup { CssClass = "tasks" });
        var index = 0;
        var sectionNumber = 0;
        var lastX = left;
        foreach (var section in diagram.Sections)
        {
            if (section.Tasks.Count is 0)
                continue;

            var fill = fills[sectionNumber % fills.Length];
            var sectionX = left + (index * (TaskMargin + TaskWidth));
            var sectionWidth = GetSectionWidth(section);
            var sectionGroup = tasksGroup.Add(new SceneGroup { CssClass = "journey-section section-type-" + (sectionNumber % fills.Length).ToString(System.Globalization.CultureInfo.InvariantCulture) });
            sectionGroup.Add(new SceneRectangle(sectionX, SectionY, sectionWidth, sectionHeight) { Fill = fill, Stroke = DetailColor, StrokeWidth = 1, CornerRadius = 3 });
            sectionTexts[section].Draw(sectionGroup, sectionX + (sectionWidth / 2), SectionY + (sectionHeight / 2), theme.PrimaryTextColor);
            bounds.Add(new SceneBounds(sectionX, SectionY, sectionWidth, sectionHeight));
            foreach (var task in section.Tasks)
            {
                var x = left + (index * (TaskMargin + TaskWidth));
                DrawTask(tasksGroup, context, task, taskTexts[task], new SceneBounds(x, taskY, TaskWidth, taskHeight), FaceTop + shift, lineBottom, fill, actorColors);
                bounds.Add(new SceneBounds(x, taskY, TaskWidth, lineBottom - taskY));
                lastX = x;
                index++;
            }

            sectionNumber++;
        }

        // The arrow of the time, under the sections, as far as the last task
        if (index > 0)
        {
            var arrowEnd = lastX + TaskWidth + 46;
            var arrowY = (MinBoxHeight * 4) + shift;
            var arrow = group.Add(new SceneGroup { CssClass = "time" });
            arrow.Add(new SceneLine(left, arrowY, arrowEnd - 12, arrowY) { Stroke = theme.TextColor, StrokeWidth = 4 });
            arrow.Add(new ScenePath(Geometry.Polygon((arrowEnd, arrowY), (arrowEnd - 14, arrowY - 7), (arrowEnd - 14, arrowY + 7))) { Fill = theme.TextColor });
            bounds.Add(new SceneBounds(left, arrowY - 7, arrowEnd - left, 14));
        }

        return bounds.ToBounds();

        static double GetSectionWidth(UserJourneySection section) => (TaskWidth * section.Tasks.Count) + (TaskMargin * (section.Tasks.Count - 1));

        // A box that grows keeps its text apart from the dots of the actors, on its top side
        static double GetBoxHeight(IEnumerable<TextBlock> texts)
        {
            var textHeight = texts.Select(text => text.Height).DefaultIfEmpty().Max();
            return textHeight + (2 * BoxTextMargin) <= MinBoxHeight ? MinBoxHeight : textHeight + (2 * (ActorRadius + BoxTextMargin));
        }
    }

    private static void DrawTask(SceneGroup target, DiagramRenderContext context, UserJourneyTask task, TextBlock name, SceneBounds box, double faceTop, double lineBottom, SceneColor fill, Dictionary<string, SceneColor> actorColors)
    {
        var center = box.X + (TaskWidth / 2);
        var taskGroup = target.Add(new SceneGroup { CssClass = "task" });
        taskGroup.Add(new SceneLine(center, box.Y, center, lineBottom) { Stroke = DetailColor, StrokeWidth = 1, StrokeDashArray = [4, 2] });

        // The face: the higher the score, the higher the face; it smiles above 3 and is sad below 3
        var score = double.IsFinite(task.Score) ? task.Score : 0;
        var faceY = faceTop + ((5 - Math.Clamp(score, 0, 5)) * FaceStep);
        var face = taskGroup.Add(new SceneGroup { CssClass = "face" });
        face.Add(new SceneCircle(center, faceY, FaceRadius) { Fill = FaceColor, Stroke = FaceStroke, StrokeWidth = 2 });
        face.Add(new SceneCircle(center - (FaceRadius / 3), faceY - (FaceRadius / 3), 1.5) { Fill = DetailColor, Stroke = DetailColor, StrokeWidth = 2 });
        face.Add(new SceneCircle(center + (FaceRadius / 3), faceY - (FaceRadius / 3), 1.5) { Fill = DetailColor, Stroke = DetailColor, StrokeWidth = 2 });
        var mouth = FaceRadius / 2;
        if (score > 3)
        {
            face.Add(new ScenePath(new PathBuilder().MoveTo(center - mouth, faceY + 2).ArcTo(mouth, mouth, 0, false, false, center + mouth, faceY + 2).Build()) { Stroke = DetailColor, StrokeWidth = 1.5, CssClass = "mouth" });
        }
        else if (score < 3)
        {
            face.Add(new ScenePath(new PathBuilder().MoveTo(center - mouth, faceY + 7).ArcTo(mouth, mouth, 0, false, true, center + mouth, faceY + 7).Build()) { Stroke = DetailColor, StrokeWidth = 1.5, CssClass = "mouth" });
        }
        else
        {
            face.Add(new SceneLine(center - 5, faceY + 7, center + 5, faceY + 7) { Stroke = DetailColor, StrokeWidth = 1, CssClass = "mouth" });
        }

        taskGroup.Add(new SceneRectangle(box.X, box.Y, box.Width, box.Height) { Fill = fill, Stroke = DetailColor, StrokeWidth = 1, CornerRadius = 3 });

        // The dots of many actors are closer, to stay on the box
        var actorX = box.X + 14;
        var actorStep = Math.Min(ActorStep, (TaskWidth - (2 * ActorStep)) / Math.Max(1, task.Actors.Count - 1));
        foreach (var actor in task.Actors)
        {
            if (actorColors.TryGetValue(actor, out var color))
            {
                taskGroup.Add(new SceneCircle(actorX, box.Y, ActorRadius) { Fill = color, Stroke = SceneColor.Black, StrokeWidth = 1, Tooltip = actor });
                actorX += actorStep;
            }
        }

        name.Draw(taskGroup, center, box.CenterY, context.Theme.PrimaryTextColor);
    }

    /// <summary>Returns the colors of the sections, as the <c>fillType</c> variables of Mermaid: the primary and the secondary colors, turned by 64 and 128 degrees.</summary>
    internal static SceneColor[] GetSectionFills(DiagramTheme theme) =>
    [
        theme.PrimaryColor,
        theme.SecondaryColor,
        RotateHue(theme.PrimaryColor, 64),
        RotateHue(theme.SecondaryColor, 64),
        RotateHue(theme.PrimaryColor, -64),
        RotateHue(theme.SecondaryColor, -64),
        RotateHue(theme.PrimaryColor, 128),
    ];

    private static SceneColor RotateHue(SceneColor color, double degrees)
    {
        var r = color.R / 255.0;
        var g = color.G / 255.0;
        var b = color.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var lightness = (max + min) / 2;
        if (max == min)
            return color;

        var delta = max - min;
        var saturation = lightness > 0.5 ? delta / (2 - max - min) : delta / (max + min);
        double hue;
        if (max == r)
        {
            hue = ((g - b) / delta) + (g < b ? 6 : 0);
        }
        else if (max == g)
        {
            hue = ((b - r) / delta) + 2;
        }
        else
        {
            hue = ((r - g) / delta) + 4;
        }

        return SceneColor.FromHsl((hue * 60) + degrees, saturation, lightness, color.A / 255.0);
    }
}
