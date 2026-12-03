namespace SnapFix.Api.Infrastructure.Storage;

public static class StorageRegistration
{
    public static IServiceCollection AddBlobStorage(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<StorageOptions>()
            .Bind(configuration.GetSection(StorageOptions.SectionName))
            .Validate(
                o => o.IsValid,
                "Storage: ServiceEndpoint, PublicEndpoint, AccountName, AccountKey and Container are required, and PublicEndpoint must be https unless AllowHttpLinks is set.")
            .ValidateOnStart();
        services.AddSingleton<BlobStore>();
        return services;
    }
}
