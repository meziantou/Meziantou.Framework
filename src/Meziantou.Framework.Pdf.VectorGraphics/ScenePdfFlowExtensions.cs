using Meziantou.Framework.Pdf.VectorGraphics.Internal;
using Meziantou.Framework.VectorGraphics;

namespace Meziantou.Framework.Pdf.VectorGraphics;

/// <summary>Adds the scenes of <c>Meziantou.Framework.VectorGraphics</c> (charts, diagrams) to the flow documents of <c>Meziantou.Framework.Pdf</c>.</summary>
public static class ScenePdfFlowExtensions
{
    /// <summary>
    /// Lays a source out with the fonts of the options and adds it as a drawing of the flow (<see cref="PdfFlowContainer.Drawing"/>):
    /// vector shapes and text, scaled down to the width of the container and to the height of a page.
    /// </summary>
    /// <typeparam name="T">The type of the container.</typeparam>
    /// <param name="container">The container: the flow document, a cell of a table, the body of a list item.</param>
    /// <param name="source">The chart or the diagram.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults. <see cref="ScenePdfOptions.Tagged"/> and <see cref="ScenePdfOptions.StructureParent"/> are not used: the flow document tags the drawing.</param>
    /// <param name="width">The width of the drawing, in points, or <see langword="null"/> for the size of the scene times <see cref="ScenePdfOptions.Scale"/>. The height keeps the ratio of the scene.</param>
    /// <returns>The container.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The size of the scene or <paramref name="width"/> is not a positive finite number.</exception>
    /// <exception cref="NotSupportedException">An element has a filter (<see cref="SceneElement.Filter"/>): PDF has no filters.</exception>
    /// <exception cref="InvalidOperationException">The clipping paths and the masks nested in the ones of an element draw more than 20,000 elements.</exception>
    /// <exception cref="InsufficientExecutionStackException">The groups of the scene are nested too deep for the stack of the thread.</exception>
    public static T Scene<T>(this T container, ISceneSource source, ScenePdfOptions? options = null, double? width = null)
        where T : PdfFlowContainer
    {
        ArgumentNullException.ThrowIfNull(source);
        options ??= new ScenePdfOptions();
        return container.Scene(source.CreateScene(ScenePdfRenderer.CreateMeasurer(options)), options, width);
    }

    /// <summary>
    /// Adds a scene as a drawing of the flow (<see cref="PdfFlowContainer.Drawing"/>): vector shapes and text, scaled down to
    /// the width of the container and to the height of a page. In a tagged document, the drawing is a <c>Figure</c> whose
    /// alternate description is the title and the description of the scene, and its hyperlinks are <c>Link</c> elements of
    /// the figure; a scene without a title or a description is an artifact.
    /// </summary>
    /// <typeparam name="T">The type of the container.</typeparam>
    /// <param name="container">The container: the flow document, a cell of a table, the body of a list item.</param>
    /// <param name="scene">The scene, laid out with <see cref="ScenePdfRenderer.CreateMeasurer"/> so its texts fit.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults. <see cref="ScenePdfOptions.Tagged"/> and <see cref="ScenePdfOptions.StructureParent"/> are not used: the flow document tags the drawing.</param>
    /// <param name="width">The width of the drawing, in points, or <see langword="null"/> for the size of the scene times <see cref="ScenePdfOptions.Scale"/>. The height keeps the ratio of the scene.</param>
    /// <returns>The container.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The size of the scene or <paramref name="width"/> is not a positive finite number.</exception>
    /// <exception cref="NotSupportedException">An element has a filter (<see cref="SceneElement.Filter"/>): PDF has no filters.</exception>
    /// <exception cref="InvalidOperationException">The clipping paths and the masks nested in the ones of an element draw more than 20,000 elements.</exception>
    /// <exception cref="InsufficientExecutionStackException">The groups of the scene are nested too deep for the stack of the thread.</exception>
    public static T Scene<T>(this T container, Scene scene, ScenePdfOptions? options = null, double? width = null)
        where T : PdfFlowContainer
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(scene);
        options ??= new ScenePdfOptions();
        var scale = options.Scale;
        if (width is { } value)
        {
            if (!(value > 0) || !double.IsFinite(value))
                throw new ArgumentOutOfRangeException(nameof(width), width, "The width must be a positive finite number.");

            scale = value / scene.Width;
        }

        var drawingWidth = scene.Width * scale;
        var drawingHeight = scene.Height * scale;
        if (!(drawingWidth > 0) || !(drawingHeight > 0) || !double.IsFinite(drawingWidth) || !double.IsFinite(drawingHeight))
            throw new ArgumentOutOfRangeException(nameof(scene), "The size of the scene must be a positive finite number.");

        ScenePdfWriter.ThrowIfUnsupported(scene);
        var fonts = options.Fonts;
        container.Drawing(
            drawingWidth,
            drawingHeight,
            context => ScenePdfRenderer.Draw(context.Page, context.Content, scene, fonts, context.StructureElement, new PdfPoint(context.Bounds.Left, context.Bounds.Top), scale * context.Scale),
            ScenePdfRenderer.GetAlternateDescription(scene));
        return container;
    }
}
