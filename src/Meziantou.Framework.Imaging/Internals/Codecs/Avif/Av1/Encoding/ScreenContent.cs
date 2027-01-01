namespace Meziantou.Framework.Imaging.Internals;

/// <summary>How much of a frame looks like the content of a screen: text and graphics of few colors.</summary>
internal enum ScreenContent
{
    /// <summary>The frame is a photograph, or has nearly no area of few colors.</summary>
    None,

    /// <summary>A tenth of the detailed blocks of the frame have few colors, or more.</summary>
    Part,

    /// <summary>Half of the detailed blocks of the frame have few colors, or more.</summary>
    Most,
}
