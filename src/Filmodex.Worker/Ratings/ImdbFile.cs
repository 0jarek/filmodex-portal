using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Worker.Ratings;

/// <summary>
/// Oceny IMDb z jednego publicznego pliku, pobieranego najwyżej raz na dobę. Portal czyta go strumieniem i zapisuje tylko tytuły z katalogu.
/// Dotychczasowe oceny zmieniają się dopiero po przeczytaniu całego dobrego pliku.
/// </summary>
public sealed class ImdbFile([FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog, IConfiguration configuration, ILogger<ImdbFile> logger) : IDisposable
{
    private const string Header = "tconst\taverageRating\tnumVotes";
    private const int MaxLine = 200;
    private readonly long _maxBytes = configuration.GetValue("Imdb:MaxBytes", 64L * 1024 * 1024);
    private readonly long _maxText = configuration.GetValue("Imdb:MaxTextBytes", 512L * 1024 * 1024);

    /// <summary>Prawdziwy plik ma ponad półtora miliona wierszy.</summary>
    private readonly int _minRows = configuration.GetValue("Imdb:MinRows", 1_000_000);
    private readonly TimeSpan _timeout = TimeSpan.FromSeconds(configuration.GetValue("Imdb:TimeoutSeconds", 600));
    private readonly Uri _address = new(configuration["Imdb:FileUrl"] ?? "https://datasets.imdbws.com/title.ratings.tsv.gz");
    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Plik jest zły. Oceny zostają takie, jakie były.</summary>
    private sealed class DamagedException : Exception;

    private sealed record Rating(string Id, decimal Value, int Votes);

    /// <returns>False, gdy nie pora na pobieranie.</returns>
    public async Task<bool> ProcessAsync(CancellationToken cancellationToken)
    {
        // Zajęcie jest zarazem przerwą po nieudanym połączeniu, więc drugi worker ani restart nie zapytają od razu ponownie.
        var turn = (await catalog.QueryAsync(
            "UPDATE catalog.imdb_file SET next_at = now() + interval '1 hour', tried_at = now() WHERE enabled AND next_at <= now() RETURNING etag, modified, file_rows",
            row => (ETag: row.Nullable<string>(0), Modified: row.Nullable<DateTime?>(1), Rows: row.Nullable<int?>(2)), cancellationToken)).Select(row => ((string? ETag, DateTime? Modified, int? Rows)?)row).FirstOrDefault();
        if (turn is not { } last) return false;

        var result = "unavailable";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_timeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _address);
            request.Headers.UserAgent.ParseAdd("Filmodex");
            if (last.ETag is not null) request.Headers.TryAddWithoutValidation("If-None-Match", last.ETag);
            request.Headers.IfModifiedSince = last.Modified;
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotModified)
                // Usługa odpowiedziała, więc następne pobranie jest za dobę, nawet gdy plik okaże się zły.
                await catalog.ExecuteAsync("UPDATE catalog.imdb_file SET next_at = now() + interval '24 hours'", cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotModified) result = "unchanged";
            else if (response.StatusCode == HttpStatusCode.OK)
            {
                if (response.Content.Headers.ContentLength > _maxBytes) throw new DamagedException();
                var wanted = await catalog.QueryAsync("SELECT value, media_id FROM catalog.external_ids WHERE provider = 'imdb'", row => (Id: row.GetString(0), Media: row.GetGuid(1)), cancellationToken);
                await using var body = await response.Content.ReadAsStreamAsync(limit.Token);
                var (rows, found) = await ReadAsync(body, wanted.Select(title => title.Id).ToHashSet(), limit.Token);
                if (rows < _minRows || rows < last.Rows * 0.9) throw new DamagedException();
                await SaveAsync(wanted.ToLookup(title => title.Id, title => title.Media), found, rows, response, cancellationToken);
                return true;
            }
        }
        catch (Exception exception) when (exception is DamagedException or InvalidDataException)
        {
            result = "damaged";
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException || exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // Zostaje "unavailable".
        }

        if (result != "unchanged") logger.LogWarning("Nie udało się pobrać pliku ocen IMDb: {Error}", result);
        await catalog.ExecuteAsync("UPDATE catalog.imdb_file SET result = $1, checked_at = CASE WHEN $1 = 'unchanged' THEN now() ELSE checked_at END", cancellationToken, result);
        return true;
    }

    /// <summary>Czyta plik kawałkami. W pamięci zostają tylko oceny szukanych tytułów.</summary>
    private async Task<(int Rows, List<Rating> Found)> ReadAsync(Stream body, HashSet<string> wanted, CancellationToken cancellationToken)
    {
        await using var limited = new LimitedStream(body, _maxBytes);
        await using var text = new GZipStream(limited, CompressionMode.Decompress);
        var buffer = new byte[64 * 1024];
        var (filled, rows, total, isFirst) = (0, 0, 0L, true);
        List<Rating> found = [];

        void Take(ReadOnlySpan<byte> line)
        {
            if (line.Length > 0 && line[^1] == '\r') line = line[..^1];
            if (isFirst)
            {
                if (!line.SequenceEqual(Encoding.ASCII.GetBytes(Header))) throw new DamagedException();
                isFirst = false;
                return;
            }

            if (line.Length == 0) return;
            var one = line.IndexOf((byte)'\t');
            var two = one < 0 ? -1 : line[(one + 1)..].IndexOf((byte)'\t') + one + 1;
            if (two <= one || !line.StartsWith("tt"u8)) throw new DamagedException();
            rows++;
            var id = Encoding.ASCII.GetString(line[..one]);
            if (!wanted.Contains(id)) return;
            // „\N” znaczy brak danych.
            if (decimal.TryParse(line[(one + 1)..two], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) && value is > 0 and <= 10
                && int.TryParse(line[(two + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var votes) && votes > 0) found.Add(new Rating(id, value, votes));
        }

        while (true)
        {
            var read = await text.ReadAsync(buffer.AsMemory(filled), cancellationToken);
            if (read == 0) break;
            if ((total += read) > _maxText) throw new DamagedException();
            filled += read;
            var start = 0;
            while (buffer.AsSpan(start, filled - start).IndexOf((byte)'\n') is >= 0 and var length)
            {
                Take(buffer.AsSpan(start, length));
                start += length + 1;
            }

            buffer.AsSpan(start, filled - start).CopyTo(buffer);
            filled -= start;
            if (filled > MaxLine) throw new DamagedException();
        }

        // Każdy wiersz kończy się nową linią, więc reszta bez niej to ucięty plik. Cały plik gzip kończy się długością tekstu:
        // biblioteka .NET nie zgłasza, że jej brakuje.
        return filled > 0 || isFirst || limited.Tail != unchecked((uint)total) ? throw new DamagedException() : (rows, found);
    }

    private async Task SaveAsync(ILookup<string, Guid> titles, List<Rating> found, int rows, HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var all = found.SelectMany(rating => titles[rating.Id].Select(media => (Media: media, Rating: rating))).DistinctBy(row => row.Media).ToArray();
        await using var connection = await catalog.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await transaction.ExecuteAsync(
            """
            INSERT INTO catalog.outside_ratings AS r (media_id, source, origin, lookup, value, votes)
            SELECT n.media_id, 'imdb', 'imdb', 'imdb:' || n.id, n.value, n.votes FROM unnest($1::uuid[], $2::text[], $3::numeric[], $4::int[]) AS n (media_id, id, value, votes) JOIN catalog.media m USING (media_id)
            ON CONFLICT (media_id, source, origin) DO UPDATE SET lookup = excluded.lookup, value = excluded.value, votes = excluded.votes, updated_at = now()
            WHERE (r.lookup, r.value, r.votes) IS DISTINCT FROM (excluded.lookup, excluded.value, excluded.votes)
            """, cancellationToken, all.Select(row => row.Media).ToArray(), all.Select(row => row.Rating.Id).ToArray(), all.Select(row => row.Rating.Value).ToArray(), all.Select(row => row.Rating.Votes).ToArray());
        await transaction.ExecuteAsync("DELETE FROM catalog.outside_ratings WHERE origin = 'imdb' AND NOT (media_id = ANY ($1))", cancellationToken, all.Select(row => row.Media).ToArray());
        await transaction.ExecuteAsync(
            "UPDATE catalog.imdb_file SET result = 'updated', checked_at = now(), etag = $1::text, modified = $2::timestamptz, file_rows = $3, titles = $4",
            cancellationToken, response.Headers.ETag?.ToString(), response.Content.Headers.LastModified?.UtcDateTime, rows, all.Length);
        await transaction.CommitAsync(cancellationToken);
    }

    public void Dispose() => _http.Dispose();

    /// <summary>Przerywa czytanie, gdy plik jest większy, niż wolno.</summary>
    private sealed class LimitedStream(Stream inner, long limit) : Stream
    {
        private long _read;

        /// <summary>Ostatnie cztery bajty jako liczba.</summary>
        public uint Tail { get; private set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadAsync(buffer, cancellationToken);
            foreach (var value in buffer.Span[Math.Max(0, read - 4)..read]) Tail = Tail >> 8 | (uint)value << 24;
            return (_read += read) > limit ? throw new DamagedException() : read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
