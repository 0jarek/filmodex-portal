using Filmodex.Data;
using Filmodex.Pictures;
using Filmodex.Worker;
using Filmodex.Worker.Adaptations;
using Filmodex.Worker.Avatars;
using Filmodex.Worker.Import;
using Filmodex.Worker.Mail;
using Filmodex.Worker.Ratings;
using Filmodex.Worker.Vod;

var builder = Host.CreateApplicationBuilder(args);
builder.Configuration.AddSecretFiles();
if (PictureSettings.Mistake(builder.Configuration) is { } mistake)
{
    Console.Error.WriteLine("BŁĄD: " + mistake);
    Environment.ExitCode = 1;
    return;
}

// Worker nie dostaje dostępu do kont ani list użytkowników.
builder.Services.AddFilmodexDatabases(DbRole.Catalog, DbRole.Availability, DbRole.SecretsWorker);
builder.Services.AddPictures(builder.Configuration);
builder.Services.AddSingleton<CatalogMatcher>();
builder.Services.AddSingleton<SyncProcessor>();
builder.Services.AddHostedService<HeartbeatService>();
builder.Services.AddHostedService<SyncWorker>();
builder.Services.AddSingleton<WorkerKey>();
builder.Services.AddSingleton<MailProcessor>();
builder.Services.AddHostedService<MailWorker>();
builder.Services.AddSingleton<TmdbLimiter>();
builder.Services.AddSingleton<Sources>();
builder.Services.AddSingleton(services => services.GetRequiredService<Sources>().KeyTester());
builder.Services.AddHostedService<KeyTestWorker>();
// Przez IHostedService, bo AddHostedService przyjmuje tylko jedną pętlę danego typu.
builder.Services.AddSingleton<IHostedService>(services => new TitleWorker(services.GetRequiredService<Sources>().Tmdb(), services.GetRequiredService<ILogger<TitleWorker>>()));
builder.Services.AddSingleton<IHostedService>(services => new TitleWorker(services.GetRequiredService<Sources>().Tvdb(), services.GetRequiredService<ILogger<TitleWorker>>()));
builder.Services.AddSingleton<AvatarProcessor>();
builder.Services.AddHostedService<AvatarWorker>();
builder.Services.AddSingleton<LogoProcessor>();
builder.Services.AddHostedService<LogoWorker>();
builder.Services.AddSingleton(services => services.GetRequiredService<Sources>().Details());
builder.Services.AddSingleton(services => services.GetRequiredService<Sources>().Premieres());
builder.Services.AddHostedService<DetailWorker>();
foreach (var table in new[] { PhotoTable.People, PhotoTable.Faces, PhotoTable.AskedPosters, PhotoTable.MissingPosters })
    builder.Services.AddSingleton<IHostedService>(services => new PhotoWorker(services.GetRequiredService<Sources>().Photos(table), services.GetRequiredService<ILogger<PhotoWorker>>()));
builder.Services.AddSingleton(services => services.GetRequiredService<Sources>().Mdblist());
builder.Services.AddHostedService<MdblistWorker>();
builder.Services.AddSingleton<ImdbFile>();
builder.Services.AddHostedService<ImdbWorker>();
builder.Services.AddSingleton(services => services.GetRequiredService<Sources>().Wikidata());
builder.Services.AddHostedService<WikidataWorker>();
var host = builder.Build();
// Brak klucza ma zatrzymać start, a nie wyjść przy pierwszej wiadomości.
host.Services.GetRequiredService<WorkerKey>();
host.Run();
