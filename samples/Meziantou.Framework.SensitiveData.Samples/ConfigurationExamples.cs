using Meziantou.Framework;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace SensitiveDataSamples;

// Examples of docs/SensitiveData/04-Configuration.md. This project compiles them with the source generator of the
// configuration binder, and tests/Meziantou.Framework.SensitiveData.Tests runs them.
public static class ConfigurationExamples
{
    public static ApiOptions? GetApiOptions(IConfiguration configuration)
    {
        #region SensitiveData_ConfigurationSourceGeneratorGet
        var options = configuration.GetSection("Api").Get<ApiOptions>();
        #endregion

        return options;
    }

    public static void ConfigurePaymentOptions(IServiceCollection services, IConfiguration configuration)
    {
        #region SensitiveData_ConfigurationSourceGenerator
        var section = configuration.GetSection("Payment");

        // Bind the other properties
        services.Configure<PaymentOptions>(section);

        // Set the secret by hand
        services.Configure<PaymentOptions>(options =>
        {
            if (section["ApiKey"] is { } apiKey)
            {
                options.ApiKey = SensitiveData.Create(apiKey);
            }
        });
        #endregion
    }
}
