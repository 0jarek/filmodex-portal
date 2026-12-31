using System.Runtime.InteropServices;
using Filmodex.Backup;
using Filmodex.Data;
using Filmodex.Pictures;

// Pliki kopii są tylko dla właściciela. Tu, a nie przez chmod, bo udział sieciowy może nie znać uprawnień.
_ = Native.SetMask(0b000_111_111);

var builder = Host.CreateApplicationBuilder(args);
builder.Configuration.AddSecretFiles();
if (PictureSettings.Mistake(builder.Configuration) is { } mistake)
{
    Console.Error.WriteLine("BŁĄD: " + mistake);
    Environment.ExitCode = 1;
    return;
}

builder.Services.AddFilmodexDatabases(DbRole.Backup);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(services => new BackupFolder(services.GetRequiredService<IConfiguration>()["Backup:Folder"] ?? "/backup"));
builder.Services.AddSingleton<DumpTools>();
builder.Services.AddSingleton(PictureSettings.Open(builder.Configuration));
builder.Services.AddSingleton(new BackupPatience(TimeSpan.FromMinutes(builder.Configuration.GetValue("Backup:StallMinutes", 10.0)), TimeSpan.FromSeconds(30)));
builder.Services.AddSingleton<PictureBackup>();
builder.Services.AddSingleton<BackupRunner>();
builder.Services.AddHostedService<BackupService>();
var host = builder.Build();
// Tak backup.sh dokłada obrazki do swojej kopii. Reszta skryptu ich nie widzi, bo są w wolumenie albo w S3.
if (args is ["pictures", .. var command])
{
    Environment.Exit(await BackupCommands.RunAsync(command, host.Services));
    return;
}

host.Run();

internal static class Native
{
    [DllImport("libc", EntryPoint = "umask")]
    public static extern uint SetMask(uint mask);
}
