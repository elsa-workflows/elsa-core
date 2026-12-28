namespace Elsa.Secrets.Options;

public class SecretsOptions
{
    public static string DefaultRepositoryFilePath { get; } = Path.Join(AppContext.BaseDirectory, "App_Data", "elsa-secrets.json");

    public string ConfigurationSectionName { get; set; } = "Elsa:Secrets";
    public string? RepositoryFilePath { get; set; }

    /// <summary>
    /// The AES key that encrypts Elsa-managed secrets. Must be 16, 24, or 32 random bytes.
    /// Secrets can't be created or rotated without it.
    /// </summary>
    public byte[]? EncryptionKey { get; set; }

    /// <summary>Older keys available for decryption during an operator-controlled migration. Never used to encrypt.</summary>
    public ICollection<byte[]> PreviousEncryptionKeys { get; set; } = [];

    internal const string EncryptionKeyGuidance =
        "Set SecretsOptions.EncryptionKey to 16, 24, or 32 random bytes in code, or set EncryptionKey on the shell's Secrets feature to the base64-encoded key. " +
        "See https://github.com/elsa-workflows/elsa-core/blob/main/core/docs/specs/007-secrets-module/quickstart.md#configure-the-encryption-key.";
}
