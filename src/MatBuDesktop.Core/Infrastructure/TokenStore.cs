namespace MatBuDesktop.Core.Infrastructure;

/// <summary>The token this computer has got from its MatBu.</summary>
public sealed class TokenStore(AppPaths paths)
{
    private const string TokenFile = "device.token";
    private readonly SecretStore _secrets = new(paths, "info.schmoldt.matbu.desktop", "MatBu.DeviceToken"u8.ToArray());

    public void Save(string token) => _secrets.Save(Environment.UserName, TokenFile, token);

    /// <returns>Null: this computer has to be connected, perhaps again.</returns>
    public string? Read() => _secrets.Read(Environment.UserName, TokenFile);

    /// <inheritdoc cref="SecretStore.IsLocked"/>
    public bool IsLocked => _secrets.IsLocked(Environment.UserName);

    public void Delete() => _secrets.Delete(Environment.UserName, TokenFile);
}
