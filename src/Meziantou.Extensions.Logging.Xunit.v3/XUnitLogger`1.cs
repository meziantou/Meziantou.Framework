using Microsoft.Extensions.Logging;
using Xunit;

namespace Meziantou.Extensions.Logging.Xunit.v3;

internal sealed class XUnitLogger<T> : XUnitLogger, ILogger<T>
{
    public XUnitLogger(ITestOutputHelper? testOutputHelper, IExternalScopeProvider scopeProvider)
        : this(testOutputHelper, scopeProvider, options: null)
    {
    }

    public XUnitLogger(ITestOutputHelper? testOutputHelper, IExternalScopeProvider scopeProvider, XUnitLoggerOptions? options)
        : base(testOutputHelper, scopeProvider, GetCategoryName(), options)
    {
    }

    private static string GetCategoryName() => TypeNameHelper.GetTypeDisplayName(typeof(T), includeGenericParameters: false, nestedTypeDelimiter: '.');
}
