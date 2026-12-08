namespace SnapFix.Api.Infrastructure.Storage;

public static class StorageRegistration
{
    public static IServiceCollection AddPhotoStore(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<PhotoStoreOptions>()
            .Bind(configuration.GetSection(PhotoStoreOptions.SectionName))
            .Validate(o => o.IsValid, "Photos:Root must be an absolute folder.")
            .ValidateOnStart();
        services.AddSingleton<PhotoStore>();
        return services;
    }
}
