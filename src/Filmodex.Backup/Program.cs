using System.Runtime.InteropServices;
using Filmodex.Backup;
using Filmodex.Data;

// Pliki kopii są tylko dla właściciela. Tu, a nie przez chmod, bo udział sieciowy może nie znać uprawnień.
_ = Native.SetMask(0b000_111_111);

var builder = Host.CreateApplicationBuilder(args);
builder.Configuration.AddSecretFiles();
builder.Services.AddFilmodexDatabases(DbRole.Backup);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(services => new BackupFolder(services.GetRequiredService<IConfiguration>()["Backup:Folder"] ?? "/backup"));
builder.Services.AddSingleton<DumpTools>();
builder.Services.AddSingleton<BackupRunner>();
builder.Services.AddHostedService<BackupService>();
builder.Build().Run();

internal static class Native
{
    [DllImport("libc", EntryPoint = "umask")]
    public static extern uint SetMask(uint mask);
}
