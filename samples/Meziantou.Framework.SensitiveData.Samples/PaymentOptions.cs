using Meziantou.Framework;
using Microsoft.Extensions.Configuration;

namespace SensitiveDataSamples;

#region SensitiveData_ConfigurationSourceGeneratorOptions
public sealed class PaymentOptions
{
    public string? MerchantId { get; set; }

    [ConfigurationIgnore]
    public SensitiveData<char>? ApiKey { get; set; }
}
#endregion
