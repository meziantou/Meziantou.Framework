using Meziantou.Framework.Yaml.FSharp.Tests;
using Meziantou.Framework.Yaml.Serialization;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;

namespace Meziantou.Framework.Yaml.Tests.Serialization;

[YamlSerializable(typeof(CollectionsModel))]
[YamlSerializable(typeof(OptionsModel))]
[YamlSerializable(typeof(FSharpList<int>))]
[YamlSerializable(typeof(FSharpOption<int>))]
internal sealed partial class YamlFSharpContext : YamlSerializerContext
{
    public YamlFSharpContext(YamlSerializerOptions options)
        : base(options)
    {
    }
}
