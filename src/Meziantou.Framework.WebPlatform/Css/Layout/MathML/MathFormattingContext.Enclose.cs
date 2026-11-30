namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>The notations of menclose that are not rules (https://w3c.github.io/mathml/#presm_menclose).</summary>
internal enum MathEncloseShape : byte
{
    None,
    RoundedBox,
    Ellipse,
    LongDivision,
    PhasorAngle,
    UpDiagonal,
    DownDiagonal,
    NorthEastArrow,
    SouthEastArrow,
    NorthWestArrow,
    SouthWestArrow,
    NorthEastSouthWestArrow,
    NorthWestSouthEastArrow,
    UpArrow,
    DownArrow,
    LeftArrow,
    RightArrow,
    UpDownArrow,
    LeftRightArrow,
}

// The layout of menclose
internal sealed partial class MathFormattingContext
{
    /// <summary>The sides of the content of a menclose that have a rule, and the space they reserve.</summary>
    [Flags]
    private enum EncloseSides : byte
    {
        None = 0,
        Left = 1,
        Right = 2,
        Top = 4,
        Bottom = 8,
        All = Left | Right | Top | Bottom,
    }

    /// <summary>
    /// https://w3c.github.io/mathml/#presm_menclose: the content (the anonymous mrow) with the notations of the <c>notation</c>
    /// attribute (<c>longdiv</c> by default). The rules of the sides are separated from the content by 0.4em; the sides are
    /// physical, but the symbols of <c>longdiv</c> and <c>phasorangle</c> are at the inline-start side. The unknown notations and the deprecated <c>radical</c> are ignored.
    /// </summary>
    private static MathContent LayoutEnclose(LayoutContext context, ContainerBox box, MathStretchConstraint? stretch, MathMode mode)
    {
        var boxes = GetInFlowChildren(box);
        var children = new MathChild[boxes.Count];
        for (var i = 0; i < boxes.Count; i++)
        {
            children[i] = Measure(context, box, boxes[i], stretch, mode);
        }

        var inner = children.Length > 0 ? children[0] : default;
        var parameters = MathFontParameters.Get(box.Style);
        var thickness = parameters.FractionRuleThickness;
        var gap = 0.4 * parameters.EmSize;

        var rightToLeft = IsRightToLeft(box);
        var startSide = rightToLeft ? EncloseSides.Right : EncloseSides.Left;
        var rules = EncloseSides.None;
        var spaces = EncloseSides.None;
        var hasVerticalStrike = false;
        var hasHorizontalStrike = false;
        var hasCircle = false;
        var shapes = new List<MathEncloseShape>();
        foreach (var notation in (box.Element?.GetAttributeValue("notation") ?? "longdiv").Split([' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries))
        {
            var shape = MathEncloseShape.None;
            switch (notation)
            {
                case "box":
                    rules |= EncloseSides.All;
                    break;
                case "left":
                    rules |= EncloseSides.Left;
                    break;
                case "right":
                    rules |= EncloseSides.Right;
                    break;
                case "top":
                    rules |= EncloseSides.Top;
                    break;
                case "bottom":
                    rules |= EncloseSides.Bottom;
                    break;
                case "actuarial":
                    rules |= EncloseSides.Top | EncloseSides.Right;
                    break;
                case "madruwb":
                    rules |= EncloseSides.Bottom | EncloseSides.Right;
                    break;
                case "longdiv":
                    rules |= EncloseSides.Top;
                    spaces |= startSide;
                    shape = MathEncloseShape.LongDivision;
                    break;
                case "phasorangle":
                    rules |= EncloseSides.Bottom;
                    spaces |= startSide;
                    shape = MathEncloseShape.PhasorAngle;
                    break;
                case "roundedbox":
                    spaces |= EncloseSides.All;
                    shape = MathEncloseShape.RoundedBox;
                    break;
                case "circle":
                    hasCircle = true;
                    break;
                case "verticalstrike":
                    hasVerticalStrike = true;
                    break;
                case "horizontalstrike":
                    hasHorizontalStrike = true;
                    break;
                default:
                    shape = notation switch
                    {
                        "updiagonalstrike" => MathEncloseShape.UpDiagonal,
                        "downdiagonalstrike" => MathEncloseShape.DownDiagonal,
                        "updiagonalarrow" or "northeastarrow" => MathEncloseShape.NorthEastArrow,
                        "southeastarrow" => MathEncloseShape.SouthEastArrow,
                        "northwestarrow" => MathEncloseShape.NorthWestArrow,
                        "southwestarrow" => MathEncloseShape.SouthWestArrow,
                        "northeastsouthwestarrow" => MathEncloseShape.NorthEastSouthWestArrow,
                        "northwestsoutheastarrow" => MathEncloseShape.NorthWestSouthEastArrow,
                        "uparrow" => MathEncloseShape.UpArrow,
                        "downarrow" => MathEncloseShape.DownArrow,
                        "leftarrow" => MathEncloseShape.LeftArrow,
                        "rightarrow" => MathEncloseShape.RightArrow,
                        "updownarrow" => MathEncloseShape.UpDownArrow,
                        "leftrightarrow" => MathEncloseShape.LeftRightArrow,
                        _ => MathEncloseShape.None,
                    };
                    break;
            }

            if (shape != MathEncloseShape.None && !shapes.Contains(shape))
            {
                shapes.Add(shape);
            }
        }

        spaces |= rules;
        var left = spaces.HasFlag(EncloseSides.Left) ? gap + thickness : 0;
        var right = spaces.HasFlag(EncloseSides.Right) ? gap + thickness : 0;
        var top = spaces.HasFlag(EncloseSides.Top) ? gap + thickness : 0;
        var bottom = spaces.HasFlag(EncloseSides.Bottom) ? gap + thickness : 0;
        if (hasCircle)
        {
            // The ellipse around the content: its axes are the sizes of the content multiplied by the square root of 2
            var horizontal = (inner.InlineSize * (Math.Sqrt(2) - 1) / 2) + thickness;
            var vertical = ((inner.Ascent + inner.Descent) * (Math.Sqrt(2) - 1) / 2) + thickness;
            left = Math.Max(left, horizontal);
            right = Math.Max(right, horizontal);
            top = Math.Max(top, vertical);
            bottom = Math.Max(bottom, vertical);
            shapes.Add(MathEncloseShape.Ellipse);
        }

        var width = left + inner.InlineSize + right;
        var height = top + inner.Ascent + inner.Descent + bottom;
        var content = new MathContent { Children = children, InlineSize = width, Ascent = top + inner.Ascent, Descent = inner.Descent + bottom };
        content.SetInkFromLine();
        if (children.Length > 0)
        {
            content.Placements.Add(new MathPlacement(0, rightToLeft ? right : left, 0));
        }

        if (mode != MathMode.Layout)
            return content;

        if (rules.HasFlag(EncloseSides.Top))
        {
            AddRule(0, 0, width, thickness);
        }

        if (rules.HasFlag(EncloseSides.Bottom))
        {
            AddRule(0, height - thickness, width, thickness);
        }

        if (rules.HasFlag(EncloseSides.Left))
        {
            AddRule(0, 0, thickness, height);
        }

        if (rules.HasFlag(EncloseSides.Right))
        {
            AddRule(width - thickness, 0, thickness, height);
        }

        if (hasVerticalStrike)
        {
            AddRule((width - thickness) / 2, 0, thickness, height);
        }

        if (hasHorizontalStrike)
        {
            AddRule(0, (height - thickness) / 2, width, thickness);
        }

        foreach (var shape in shapes)
        {
            // The symbols at the inline-start side of the content, and the notations around or over it
            if (shape is MathEncloseShape.LongDivision or MathEncloseShape.PhasorAngle)
            {
                AddItem(rightToLeft ? width - right : 0, 0, rightToLeft ? right : left, height, shape);
            }
            else
            {
                AddItem(0, 0, width, height, shape);
            }
        }

        return content;

        void AddRule(double x, double y, double ruleWidth, double ruleHeight) => AddItem(x, y, ruleWidth, ruleHeight, MathEncloseShape.None);

        void AddItem(double x, double y, double itemWidth, double itemHeight, MathEncloseShape shape)
            => content.AddItem(new MathItem(rightToLeft ? width - x - itemWidth : x, y - content.Ascent, itemWidth, itemHeight, Glyph: null) { Shape = shape, IsMirrored = rightToLeft && (shape is MathEncloseShape.LongDivision or MathEncloseShape.PhasorAngle), Thickness = thickness });
    }
}
