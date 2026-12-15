namespace Meziantou.Framework.Globalization;

/// <summary>The way a locale counts the hours of a day.</summary>
public enum HourCycle
{
    /// <summary>A 12-hour clock from 0 to 11 (<c>h11</c>): midnight is 0:00 AM.</summary>
    H11,

    /// <summary>A 12-hour clock from 1 to 12 (<c>h12</c>): midnight is 12:00 AM.</summary>
    H12,

    /// <summary>A 24-hour clock from 0 to 23 (<c>h23</c>): midnight is 0:00.</summary>
    H23,

    /// <summary>A 24-hour clock from 1 to 24 (<c>h24</c>): midnight is 24:00.</summary>
    H24,
}
