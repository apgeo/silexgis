// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.RegularExpressions;
using Dapper;
using Npgsql;

namespace SilexGis.Infrastructure.Permissions;

/// <summary>
/// A statement built for Dapper, made ready to be composed into one the ORM builds.
/// </summary>
/// <remarks>
/// Every parameter is given a prefix of its own, because two fragments composed into one statement
/// would otherwise both define the same names, with different values. The access fragments pass id
/// sets as custom parameters that know their own array type; those write themselves into a command,
/// so a scratch command receives the parameter and hands it over.
/// </remarks>
internal static class ComposedStatement
{
    public static (string Sql, object[] Parameters) Prefixed(
        string sql, DynamicParameters parameters, string prefix)
    {
        var composed = new List<object>();
        foreach (var name in parameters.ParameterNames)
        {
            // Whole names only, so a short name is never found inside a longer one.
            sql = Regex.Replace(sql, "@" + Regex.Escape(name) + @"\b", "@" + prefix + name);
            composed.Add(ParameterOf(prefix + name, parameters.Get<object?>(name)));
        }

        return (sql, [.. composed]);
    }

    private static NpgsqlParameter ParameterOf(string name, object? value)
    {
        if (value is SqlMapper.ICustomQueryParameter custom)
        {
            using var scratch = new NpgsqlCommand();
            custom.AddParameter(scratch, name);
            var written = scratch.Parameters[0];
            scratch.Parameters.Clear();
            return written;
        }

        return new NpgsqlParameter(name, value ?? DBNull.Value);
    }
}
