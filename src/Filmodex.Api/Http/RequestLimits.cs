using System.Threading.RateLimiting;
using Filmodex.Api.Accounts;
using Filmodex.Api.Plugin;

namespace Filmodex.Api.Http;

/// <summary>Rodzaj obciążenia. Żądanie bez oznaczenia trafia do Page.</summary>
public enum Load { Page, Search, Suggest, Cover, Plugin }

/// <summary>
/// Limity chroniące portal przed przeciążeniem. Liczy je pamięć każdej repliki osobno, bo zapis do bazy przy każdej
/// okładce kosztowałby więcej niż sama okładka. Próby haseł i kodów liczy dokładnie RateLimiter w bazie.
/// </summary>
public static class RequestLimits
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    /// <summary>Ile żądań na minutę wolno jednej osobie, serwerowi albo niezalogowanemu adresowi. Jedno szukanie to dwa żądania: lista i liczniki.</summary>
    private static readonly Dictionary<Load, int> PerMinute = new()
    {
        [Load.Page] = 600, [Load.Search] = 240, [Load.Suggest] = 300, [Load.Cover] = 3000, [Load.Plugin] = 3000,
    };

    /// <summary>Naraz w jednej replice. Reszta czeka w kolejce, więc wyszukiwarka nie zajmie całej bazy.</summary>
    private const int SearchesAtOnce = 4;

    public static IServiceCollection AddRequestLimits(this IServiceCollection services) => services.AddRateLimiter(options =>
    {
        options.GlobalLimiter = PartitionedRateLimiter.CreateChained(
            // Kolejka jest pierwsza. Odwrotnie czekające wyszukiwanie zużywałoby limit osoby dwa razy.
            PartitionedRateLimiter.Create<HttpContext, bool>(context => LoadOf(context) is Load.Search or Load.Suggest
                ? RateLimitPartition.GetConcurrencyLimiter(true, _ => new ConcurrencyLimiterOptions { PermitLimit = SearchesAtOnce, QueueLimit = 100 })
                : RateLimitPartition.GetNoLimiter(false)),
            PartitionedRateLimiter.Create<HttpContext, (Load, string)>(context =>
            {
                var load = LoadOf(context);
                return RateLimitPartition.GetSlidingWindowLimiter((load, Who(context)), _ => new SlidingWindowRateLimiterOptions
                {
                    PermitLimit = PerMinute[load], Window = Minute, SegmentsPerWindow = 6, QueueLimit = 0,
                });
            }));
        options.OnRejected = async (context, _) => await ApiError.TooManyRequests(context.HttpContext,
            context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? wait : TimeSpan.FromSeconds(10)).ExecuteAsync(context.HttpContext);
    });

    private static Load LoadOf(HttpContext context) =>
        context.Features.Get<SignedInstance>() is not null ? Load.Plugin
        // Katalog bez hasła jest tani. Drogie jest dopiero szukanie, zwłaszcza literówek.
        : context.GetEndpoint()?.Metadata.GetMetadata<LoadAttribute>() is not { } marked ? Load.Page
        : marked.Load == Load.Search && string.IsNullOrWhiteSpace(context.Request.Query["q"]) ? Load.Page : marked.Load;

    private static string Who(HttpContext context) =>
        context.Features.Get<SignedInstance>()?.InstanceId.ToString()
        ?? (context.User.Identity is { IsAuthenticated: true } ? context.User.Id().ToString() : RateLimiter.ClientKey(context));
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class LoadAttribute(Load load) : Attribute
{
    public Load Load => load;
}
