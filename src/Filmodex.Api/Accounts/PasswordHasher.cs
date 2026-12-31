using Sodium;

namespace Filmodex.Api.Accounts;

/// <summary>Argon2id z libsodium: 64 MiB pamięci, 3 przebiegi.</summary>
public sealed class PasswordHasher : IDisposable
{
    public const int MinLength = 12;
    public const int MaxLength = 128;

    // Każde liczenie zajmuje 64 MiB, więc liczba równoczesnych jest ograniczona.
    private readonly SemaphoreSlim _slots = new(4);
    private readonly Lazy<string> _dummy = new(() => Compute("nieistniejace konto"));

    public Task<string> HashAsync(string password, CancellationToken cancellationToken) =>
        RunAsync(() => Compute(password), cancellationToken);

    /// <summary>Dla nieistniejącego konta (null) też liczy skrót, żeby czas odpowiedzi go nie zdradzał.</summary>
    public Task<bool> VerifyAsync(string password, string? hash, CancellationToken cancellationToken) =>
        RunAsync(() => PasswordHash.ArgonHashStringVerify(hash ?? _dummy.Value, password) && hash is not null, cancellationToken);

    public void Dispose() => _slots.Dispose();

    private static string Compute(string password) =>
        PasswordHash.ArgonHashString(password, 3L, 64 * 1024 * 1024).TrimEnd('\0');

    private async Task<T> RunAsync<T>(Func<T> action, CancellationToken cancellationToken)
    {
        await _slots.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(action, CancellationToken.None);
        }
        finally
        {
            _slots.Release();
        }
    }
}
