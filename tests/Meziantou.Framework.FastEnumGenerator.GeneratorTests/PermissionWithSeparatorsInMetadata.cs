using System.ComponentModel.DataAnnotations;

namespace Meziantou.Framework.FastEnumGenerator.GeneratorTests;

[Flags]
public enum PermissionWithSeparatorsInMetadata
{
    None = 0,

    Read = 1,

    [Display(Name = "Write metadata")]
    Write = 2,

    [Display(Name = "Create, update")]
    Edit = 4,

    [Display(Name = " Execute ")]
    Execute = 8,

    [Display(Name = "Read, Write metadata")]
    Owner = 16,
}
