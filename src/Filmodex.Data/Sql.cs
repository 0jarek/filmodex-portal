using System.Data.Common;
using Npgsql;

namespace Filmodex.Data;

/// <summary>Skróty dla zapytań z parametrami $1, $2...</summary>
public static class Sql
{
    public static async Task<int> ExecuteAsync(
        this NpgsqlDataSource source, string sql, CancellationToken cancellationToken, params object?[] parameters)
    {
        await using var command = source.CreateCommand(sql).With(parameters);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public static async Task<int> ExecuteAsync(
        this NpgsqlTransaction transaction, string sql, CancellationToken cancellationToken, params object?[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, transaction.Connection, transaction).With(parameters);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public static async Task<List<T>> QueryAsync<T>(
        this NpgsqlDataSource source, string sql, Func<DbDataReader, T> map, CancellationToken cancellationToken,
        params object?[] parameters)
    {
        await using var command = source.CreateCommand(sql).With(parameters);
        return await ReadAsync(command, map, cancellationToken);
    }

    public static async Task<List<T>> QueryAsync<T>(
        this NpgsqlTransaction transaction, string sql, Func<DbDataReader, T> map, CancellationToken cancellationToken,
        params object?[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, transaction.Connection, transaction).With(parameters);
        return await ReadAsync(command, map, cancellationToken);
    }

    public static T? Nullable<T>(this DbDataReader reader, int column) =>
        reader.IsDBNull(column) ? default : reader.GetFieldValue<T>(column);

    private static NpgsqlCommand With(this NpgsqlCommand command, object?[] parameters)
    {
        foreach (var value in parameters)
            command.Parameters.Add(new NpgsqlParameter { Value = value ?? DBNull.Value });
        return command;
    }

    private static async Task<List<T>> ReadAsync<T>(
        NpgsqlCommand command, Func<DbDataReader, T> map, CancellationToken cancellationToken)
    {
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<T>();
        while (await reader.ReadAsync(cancellationToken)) rows.Add(map(reader));
        return rows;
    }
}
