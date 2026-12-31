using Filmodex.Api.Adaptations;
using System.Net;
using Filmodex.Api;
using Filmodex.Api.Accounts;
using Filmodex.Api.Backups;
using Filmodex.Api.Calendar;
using Filmodex.Api.Covers;
using Filmodex.Api.Http;
using Filmodex.Api.Integrations;
using Filmodex.Api.Legal;
using Filmodex.Api.Mail;
using Filmodex.Api.Moderation;
using Filmodex.Api.Movies;
using Filmodex.Api.Newsletters;
using Filmodex.Api.Notices;
using Filmodex.Api.Personal;
using Filmodex.Api.Plugin;
using Filmodex.Api.Ratings;
using Filmodex.Api.Requests;
using Filmodex.Api.Search;
using Filmodex.Api.Suggestions;
using Filmodex.Api.Stats;
using Filmodex.Api.Tidy;
using Filmodex.Api.Lists;
using Filmodex.Api.Together;
using Filmodex.Data;
using Filmodex.Pictures;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.HttpOverrides;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddSecretFiles();
if (PictureSettings.Mistake(builder.Configuration) is { } mistake)
{
    Console.Error.WriteLine("BŁĄD: " + mistake);
    Environment.ExitCode = 1;
    return;
}

builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Limits.MaxRequestBodySize = 6 * 1024 * 1024;
});

builder.Services.AddFilmodexDatabases(
    DbRole.Identity, DbRole.Catalog, DbRole.Availability, DbRole.UserData, DbRole.Search, DbRole.SecretsApi);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<SecretCipher>();
builder.Services.AddSingleton<InstanceStore>();
builder.Services.AddSingleton<SyncIntake>();
builder.Services.AddSingleton<ImportSettings>();
builder.Services.AddSingleton<VodSettings>();
builder.Services.AddSingleton<DataAge>();
builder.Services.AddSingleton<PremiereSettings>();
builder.Services.AddSingleton<SourceControls>();
builder.Services.AddSingleton<TvdbSettings>();
builder.Services.AddSingleton<RatingSettings>();
builder.Services.AddSingleton<TitleRatings>();
builder.Services.AddSingleton<RefreshService>();
builder.Services.AddSingleton<LibraryOverview>();
builder.Services.AddSingleton<FirstImport>();
builder.Services.AddSingleton<SyncCompare>();
builder.Services.AddSingleton<FullSyncRequests>();
builder.Services.AddPictures(builder.Configuration);
builder.Services.AddSingleton<PictureKeeper>();
builder.Services.AddHostedService(services => services.GetRequiredService<PictureKeeper>());
builder.Services.AddSingleton<SmallPictures>();
builder.Services.AddSingleton<CoverStore>();
builder.Services.AddSingleton<CatalogEditor>();
builder.Services.AddSingleton<ModerationService>();
builder.Services.AddSingleton<RateLimiter>();
builder.Services.AddSingleton<PasswordHasher>();
builder.Services.AddSingleton<SessionStore>();
builder.Services.AddSingleton<TestAdmin>();
builder.Services.AddSingleton<PublicUrl>();
builder.Services.AddSingleton<MovieSearch>();
builder.Services.AddSingleton<Watchlist>();
builder.Services.AddSingleton<AccountLinks>();
builder.Services.AddSingleton<WatchHistory>();
builder.Services.AddSingleton<Favorites>();
builder.Services.AddSingleton<FavoriteSignal>();
builder.Services.AddHostedService(services => services.GetRequiredService<FavoriteSignal>());
builder.Services.AddSingleton<CommunityRatings>();
builder.Services.AddSingleton<Subscriptions>();
builder.Services.AddSingleton<TileMarks>();
builder.Services.AddSingleton<People>();
builder.Services.AddSingleton<Collections>();
builder.Services.AddSingleton<Works>();
builder.Services.AddSingleton<AskedTitles>();
builder.Services.AddSingleton<TitleRequests>();
builder.Services.AddSingleton<NoticeList>();
builder.Services.AddSingleton<NoticeService>();
builder.Services.AddHostedService(services => services.GetRequiredService<NoticeService>());
builder.Services.AddSingleton<NewsletterStore>();
builder.Services.AddSingleton<NewsletterService>();
builder.Services.AddHostedService(services => services.GetRequiredService<NewsletterService>());
builder.Services.AddSingleton<TidyService>();
builder.Services.AddSingleton<FileList>();
builder.Services.AddSingleton<FileFilters>();
builder.Services.AddSingleton<PhraseReader>();
builder.Services.AddSingleton<SavedSearches>();
builder.Services.AddSingleton<PremiereDates>();
builder.Services.AddSingleton<Tracking>();
builder.Services.AddSingleton<UserLists>();
builder.Services.AddSingleton<PersonStats>();
builder.Services.AddSingleton<PortalStats>();
builder.Services.AddSingleton<LegalPages>();
builder.Services.AddHome();
builder.Services.AddSingleton<SuggestionChoices>();
builder.Services.AddSingleton<Suggestions>();
builder.Services.AddSingleton<TasteCatalogSource>();
builder.Services.AddSingleton<Friends>();
builder.Services.AddSingleton<Groups>();
builder.Services.AddSingleton<GroupChoice>();
builder.Services.AddSingleton<Votes>();
builder.Services.AddHostedService(services => services.GetRequiredService<TasteCatalogSource>());
builder.Services.AddSingleton<AccountStore>();
builder.Services.AddSingleton<Skins>();
builder.Services.AddSingleton<Avatars>();
builder.Services.AddSingleton<ServerIcons>();
builder.Services.AddSingleton<RatingSigns>();
builder.Services.AddSingleton<LoginFlows>();
builder.Services.AddSingleton<SignIn>();
builder.Services.AddSingleton<MfaStore>();
builder.Services.AddSingleton<Passkeys>();
builder.Services.AddSingleton<GoogleLogin>();
builder.Services.AddSingleton<AuditLog>();
builder.Services.AddSingleton<MailQueue>();
builder.Services.AddSingleton<LinkRequests>();
builder.Services.AddHostedService(services => services.GetRequiredService<LinkRequests>());
builder.Services.AddHostedService<CleanupService>();
builder.Services.AddSingleton<BackupStatus>();
builder.Services.AddSingleton<BackupWatch>();
builder.Services.AddHostedService(services => services.GetRequiredService<BackupWatch>());
builder.Services.AddRequestLimits();

builder.Services.AddAuthentication(SessionAuthentication.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, SessionAuthentication>(SessionAuthentication.SchemeName, null);
// Każdy endpoint wymaga logowania, chyba że wprost pozwala inaczej.
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
    .AddPolicy(SessionAuthentication.MainAdmin, policy => policy.RequireRole(SessionAuthentication.MainAdmin))
    .AddPolicy(SessionAuthentication.ManageInstances, policy => policy.RequireAssertion(context =>
        context.User.IsMainAdmin() || context.User.HasClaim(claim => claim.Type == SessionAuthentication.InstanceClaim)))
    .AddPolicy(SessionAuthentication.RefreshTitles, policy => policy.RequireAssertion(context =>
        context.User.CanModerate() || context.User.HasClaim(claim => claim.Type == SessionAuthentication.InstanceClaim)))
    .AddPolicy(SessionAuthentication.ModerateCatalog, policy => policy.RequireRole(SessionAuthentication.ModeratorRoles));

// Adres klienta z nagłówka przyjmujemy tylko od pośredników wymienionych w Proxy:TrustedAddresses.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.KnownProxies.Clear();
    options.KnownIPNetworks.Clear();
    var trusted = builder.Configuration["Proxy:TrustedAddresses"] ?? "";
    foreach (var address in trusted.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        options.KnownProxies.Add(IPAddress.Parse(address));
    // Przy pustych listach ASP.NET ufałby każdemu, więc bez pośredników nagłówek jest wyłączony.
    options.ForwardedHeaders = options.KnownProxies.Count > 0 ? ForwardedHeaders.XForwardedFor : ForwardedHeaders.None;
});

var app = builder.Build();

// Brak hasła lub klucza ma zatrzymać start, a nie wyjść dopiero przy pierwszym żądaniu.
app.Services.GetRequiredService<DatabaseProbe>();
app.Services.GetRequiredService<SecretCipher>();
if (string.IsNullOrWhiteSpace(app.Configuration["setup_code"]))
    throw new InvalidOperationException("Brak sekretu 'setup_code'.");

// Ratunek, gdy ostatni administrator stracił telefon i kody. Wymaga dostępu do serwera, nie do strony.
if (args is ["disable-mfa", var email])
{
    Environment.ExitCode = await ServerCommands.DisableMfaAsync(app.Services, email) ? 0 : 1;
    return;
}

// Przenoszenie i odtwarzanie obrazków. Używają tego scripts/pictures.sh i scripts/restore.sh.
if (args is ["pictures", .. var command])
{
    Environment.ExitCode = await PictureCommands.RunAsync(command, app.Configuration, app.Services.GetRequiredKeyedService<Npgsql.NpgsqlDataSource>(DbRole.Catalog), Console.OpenStandardInput(), Console.Out);
    return;
}

await app.Services.GetRequiredService<TestAdmin>().ApplyAsync(CancellationToken.None);

app.UseForwardedHeaders();
app.Use((context, next) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return next(context);
});
app.UseExceptionHandler(handler => handler.Run(context =>
    (context.Features.Get<IExceptionHandlerFeature>()?.Error is PictureStoreException
        ? new ApiError(503, "pictures_unavailable", "Magazyn obrazków nie działa. Spróbuj później.") : new ApiError(500, "internal_error", "Wystąpił błąd serwera.")).ExecuteAsync(context)));
app.UseRouting();
app.UseMiddleware<SignatureMiddleware>();
app.UseAuthentication();
app.UseRateLimiter();
app.Use(CsrfProtection.InvokeAsync);
app.UseAuthorization();

app.MapGet("/health/live", () => Results.Text("ok")).AllowAnonymous();
app.MapGet("/health/ready", async (DatabaseProbe probe, ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    try
    {
        await probe.CheckAsync(cancellationToken);
        return Results.Text("ok");
    }
    catch (Exception exception) when (exception is not OperationCanceledException)
    {
        logger.LogError(exception, "Baza danych jest niedostępna");
        return Results.Text("unavailable", statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}).AllowAnonymous();

// Jedyne miejsce z nazwą aplikacji widoczną dla użytkownika to ustawienie App:Name.
app.MapGet("/api/info", (IConfiguration configuration) => new { name = configuration["App:Name"] }).AllowAnonymous();
app.MapAccounts();
app.MapSignIn();
app.MapOwnAccount();
Skins.Map(app);
Avatars.Map(app);
ServerIcons.Map(app);
RatingSigns.Map(app);
Subscriptions.Map(app);
app.MapSecurity();
app.MapUserAdmin();
app.MapMail();
app.MapInstanceAdmin();
app.MapImportSettings();
app.MapAssignments();
app.MapTidy();
app.MapFiles();
app.MapMovies();
app.MapHome();
Watchlist.Map(app);
Suggestions.Map(app);
SavedSearches.Map(app);
app.MapPersonal();
app.MapIntegrations();
app.MapBackups();
VodSettings.Map(app);
DataAge.Map(app);
PremiereSettings.Map(app);
SourceControl.Map(app, app.Services.GetRequiredService<SourceControls>().Tmdb);
SourceControl.Map(app, app.Services.GetRequiredService<SourceControls>().Tvdb);
RatingSettings.Map(app);
TitleRatings.Map(app);
RefreshService.Map(app);
LibraryOverview.Map(app);
FullSyncRequests.Map(app);
app.MapCovers();
app.MapLogos();
app.MapPeople();
app.MapCollections();
app.MapAdaptations();
app.MapRequests();
app.MapNotices();
app.MapTogether();
app.MapCalendar();
app.MapLists();
PersonStats.Map(app);
PortalStats.Map(app);
LegalPages.Map(app);
app.MapNewsletters();
app.MapModeration();
app.MapPendingItems();
app.MapCatalogEditing();
app.MapPluginApi();

app.Run();
