using System.Text.Json;

namespace Filmodex.Worker.Vod;

/// <summary>Problem z całą usługą, a nie z jednym tytułem.</summary>
/// <param name="RetryAfter">Ile usługa każe czekać po 429.</param>
public sealed class SourceException(string code, TimeSpan retryAfter = default) : Exception(code)
{
    public const string InvalidKey = "invalid_key", AccountBlocked = "account_blocked", RateLimited = "rate_limited", Unavailable = "unavailable";
    public TimeSpan RetryAfter => retryAfter;
}

/// <summary>Wykonuje jedno zapytanie w ramach limitu. Dostaje je z zewnątrz, bo tytuł bez ID TMDB wymaga dwóch.</summary>
public delegate Task<JsonElement?> SourceTurn(Func<Task<JsonElement?>> request);
