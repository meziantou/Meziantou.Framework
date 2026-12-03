using Meziantou.Framework.WebPlatform.WebNN;

namespace Meziantou.Framework.WebPlatform.Dom;

// Web Neural Network API (https://webmachinelearning.github.io/webnn/#api-navigatorml)
public sealed partial class Navigator
{
    private ML? _ml;

    /// <summary>Gets the entry point of the Web Neural Network API (https://webmachinelearning.github.io/webnn/#dom-navigatorml-ml).</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-navigatorml-ml"/>
    [IdlMember("ml", "https://webmachinelearning.github.io/webnn/#dom-navigatorml-ml")]
    public ML ML => _ml ??= new ML(_window);
}

// Web Neural Network API (https://webmachinelearning.github.io/webnn/#api-navigatorml)
public sealed partial class WorkerNavigator
{
    private ML? _ml;

    /// <summary>Gets the entry point of the Web Neural Network API (https://webmachinelearning.github.io/webnn/#dom-navigatorml-ml).</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-navigatorml-ml"/>
    [IdlMember("ml", "https://webmachinelearning.github.io/webnn/#dom-navigatorml-ml")]
    public ML ML => _ml ??= new ML(_global);
}
