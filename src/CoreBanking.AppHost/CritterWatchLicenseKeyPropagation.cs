using Microsoft.Extensions.Configuration;

namespace CoreBanking.AppHost;

public static class CritterWatchLicenseKeyPropagation
{
    public static KeyValuePair<string, string>? GetEnvironmentOverride(IConfiguration configuration)
    {
        var licenseKey = configuration["JasperFx:LicenseKey"];
        return string.IsNullOrWhiteSpace(licenseKey)
            ? null
            : new KeyValuePair<string, string>("JASPERFX__LICENSEKEY", licenseKey);
    }
}
