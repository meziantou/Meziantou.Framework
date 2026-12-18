namespace Meziantou.Framework.Temporal;

/// <summary>Specifies how a value is rounded to a multiple of an increment.</summary>
public enum TemporalRoundingMode
{
    /// <summary>Rounds toward positive infinity.</summary>
    Ceil,

    /// <summary>Rounds toward negative infinity.</summary>
    Floor,

    /// <summary>Rounds away from zero.</summary>
    Expand,

    /// <summary>Rounds toward zero.</summary>
    Trunc,

    /// <summary>Rounds to the nearest value; a value halfway between rounds toward positive infinity.</summary>
    HalfCeil,

    /// <summary>Rounds to the nearest value; a value halfway between rounds toward negative infinity.</summary>
    HalfFloor,

    /// <summary>Rounds to the nearest value; a value halfway between rounds away from zero.</summary>
    HalfExpand,

    /// <summary>Rounds to the nearest value; a value halfway between rounds toward zero.</summary>
    HalfTrunc,

    /// <summary>Rounds to the nearest value; a value halfway between rounds to the even multiple of the increment.</summary>
    HalfEven,
}
