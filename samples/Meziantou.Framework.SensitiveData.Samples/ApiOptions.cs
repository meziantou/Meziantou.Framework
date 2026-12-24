using Meziantou.Framework;
using Microsoft.Extensions.Configuration;

namespace SensitiveDataSamples;

#region SensitiveData_ConfigurationSourceGeneratorStringProperty
public sealed class ApiOptions
{
    [ConfigurationIgnore]
    public SensitiveData<char>? ApiKey { get; set; }

    // The binder sets this property. It never returns the secret.
    [ConfigurationKeyName("ApiKey")]
    public string? ApiKeyValue
    {
        get => null;
        set => ApiKey = value is null ? null : SensitiveData.Create(value);
    }
}
#endregion
