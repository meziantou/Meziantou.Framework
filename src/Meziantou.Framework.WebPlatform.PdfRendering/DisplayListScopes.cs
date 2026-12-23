using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.PdfRendering;

/// <summary>
/// The scopes of a display list: where the scope of each save and of each layer ends, and the blend modes of the drawings of each
/// layer. They are read once for the whole list: reading the items of a scope when it is written would read the items of a nested
/// scope as many times as it has ancestors.
/// </summary>
internal sealed class DisplayListScopes
{
    /// <summary>The index after the restore of the save or of the layer at each index (0 for the other items).</summary>
    private readonly int[] _ends;
    private readonly HashSet<int> _blendedLayers = [];
    private readonly HashSet<int> _porterDuffLayers = [];

    public DisplayListScopes(DisplayList displayList)
    {
        var items = displayList.Items;
        _ends = items.Length == 0 ? [] : new int[items.Length];

        // The start of each open scope, and the layer it is in (-1 outside of the layers)
        var saved = new Stack<(int Start, int ParentLayer)>();
        var layer = -1;
        for (var i = 0; i < items.Length; i++)
        {
            switch (items[i])
            {
                case SaveLayerItem nested:
                    AddBlendMode(layer, nested.BlendMode);
                    saved.Push((i, layer));
                    layer = i;
                    break;

                case SaveItem:
                    saved.Push((i, layer));
                    break;

                case RestoreItem:
                    if (saved.TryPop(out var scope))
                    {
                        _ends[scope.Start] = i + 1;
                        layer = scope.ParentLayer;
                    }

                    break;

                case var item:
                    if (PdfGeometry.GetPaint(item) is { } paint)
                    {
                        AddBlendMode(layer, paint.BlendMode);
                    }

                    break;
            }
        }

        foreach (var (start, _) in saved)
        {
            _ends[start] = items.Length;
        }

        void AddBlendMode(int layer, BlendMode mode)
        {
            if (layer < 0 || mode == BlendMode.Normal)
                return;

            _blendedLayers.Add(layer);
            if (IsPorterDuff(mode))
            {
                _porterDuffLayers.Add(layer);
            }
        }
    }

    /// <summary>The scopes of an empty display list.</summary>
    public static DisplayListScopes Empty { get; } = new(DisplayList.Empty);

    /// <summary>Returns the index after the restore that ends the scope started by the save or the layer at an index (the end of the list when nothing ends it).</summary>
    public int GetEnd(int start) => _ends[start];

    /// <summary>Whether drawings of the layer at an index, or its nested layers (not their drawings), have a blend mode: the layer is an isolated group.</summary>
    public bool HasBlendedDrawings(int layer) => _blendedLayers.Contains(layer);

    /// <summary>Whether drawings of the layer at an index, or its nested layers (not their drawings), are composited with a Porter-Duff operator.</summary>
    public bool HasPorterDuffDrawings(int layer) => _porterDuffLayers.Contains(layer);

    /// <summary>Whether a blend mode is a Porter-Duff operator other than source-over, which PDF does not have.</summary>
    public static bool IsPorterDuff(BlendMode mode) => mode is not BlendMode.Normal && mode < BlendMode.Multiply;
}
