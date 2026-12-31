namespace Filmodex.Api.Http;

/// <summary>Błąd w formacie z API pluginu. Tego samego formatu używa WWW.</summary>
public sealed class ApiError(int status, string code, string message, params string[] details) : IResult
{
    public Task ExecuteAsync(HttpContext context)
    {
        context.Response.StatusCode = status;
        return context.Response.WriteAsJsonAsync(new { error = new { code, message, details } });
    }

    public static ApiError TooManyRequests(HttpContext context, TimeSpan retryAfter)
    {
        context.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString();
        return new ApiError(429, "too_many_requests", "Za dużo prób. Spróbuj później.");
    }
}
