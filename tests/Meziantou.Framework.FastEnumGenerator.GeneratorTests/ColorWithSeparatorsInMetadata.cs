using System.ComponentModel.DataAnnotations;
using System.Runtime.Serialization;

namespace Meziantou.Framework.FastEnumGenerator.GeneratorTests;

public enum ColorWithSeparatorsInMetadata
{
    [Display(Name = "Blue, dark")]
    DarkBlue,

    [EnumMember(Value = " Red ")]
    Red,

    [EnumMember(Value = "Red")]
    OtherRed,

    [Display(Name = "\tGreen, light\u00A0")]
    LightGreen,

    [Display(Name = " ")]
    Transparent,

    [Display(Name = ",")]
    Separator,

    [Display(Name = "1, 2")]
    Numbers,

    [Display(Name = "Yellow metadata")]
    Yellow,

    White = 8,
}
