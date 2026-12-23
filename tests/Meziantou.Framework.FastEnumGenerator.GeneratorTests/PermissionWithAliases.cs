using System.ComponentModel.DataAnnotations;

namespace Meziantou.Framework.FastEnumGenerator.GeneratorTests;

[Flags]
public enum PermissionWithAliases
{
#pragma warning disable CA1069 // Enums values should not be duplicated -- the name of a value that has several names is tested
    None = 0,
    Read = 1,

    [Display(Name = "View metadata")]
    View = 1,

    Write = 2,
    Edit = 2,
#pragma warning restore CA1069
}
