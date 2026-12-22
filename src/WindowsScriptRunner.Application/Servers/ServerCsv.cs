using System.Globalization;
using Microsoft.VisualBasic.FileIO;
using WindowsScriptRunner.Domain.Exceptions;
using WindowsScriptRunner.Domain.Identifiers;
using WindowsScriptRunner.Domain.Servers;
using WindowsScriptRunner.Domain.ValueObjects;

namespace WindowsScriptRunner.Application.Servers;

internal static class ServerCsv
{
    // shortcut: one import holds at most 2,000 servers, split the file or raise this when an estate outgrows it.
    public const int MaximumServers = 2_000;

    private static readonly string[] Header = ["Name", "Environment", "Owner", "Enabled"];

    public static IReadOnlyList<ManagedServer> Read(
        TextReader csv,
        DateTimeOffset now,
        List<string> errors)
    {
        var servers = new Dictionary<ServerName, ManagedServer>();
        using var parser = new TextFieldParser(csv) { Delimiters = [","] };
        try
        {
            if (parser.ReadFields()?.SequenceEqual(Header, StringComparer.OrdinalIgnoreCase) != true)
            {
                errors.Add($"The first row must be: {string.Join(',', Header)}");
                return [];
            }

            for (var row = 2; parser.ReadFields() is { } fields; row++)
            {
                if (fields.All(string.IsNullOrWhiteSpace))
                {
                    continue;
                }

                if (servers.Count == MaximumServers)
                {
                    errors.Add($"One file can hold at most {MaximumServers} servers.");
                    return [];
                }

                try
                {
                    var server = ReadServer(fields, now);
                    if (!servers.TryAdd(server.Name, server))
                    {
                        errors.Add(string.Create(CultureInfo.InvariantCulture, $"Row {row}: {server.Name} is listed twice."));
                    }
                }
                catch (DomainValidationException exception)
                {
                    errors.Add(string.Create(CultureInfo.InvariantCulture, $"Row {row}: {exception.Message}"));
                }
            }
        }
        catch (MalformedLineException exception)
        {
            errors.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"Line {exception.LineNumber}: the quotation marks are not valid CSV."));
        }

        return [.. servers.Values];
    }

    private static ManagedServer ReadServer(string[] fields, DateTimeOffset now)
    {
        if (fields.Length != Header.Length)
        {
            throw new DomainValidationException($"Expected {Header.Length} columns but found {fields.Length}.");
        }

        return bool.TryParse(fields[3], out var isEnabled)
            ? new ManagedServer(
                ManagedServerId.New(),
                new ServerName(fields[0]),
                fields[1],
                fields[2],
                isEnabled,
                now)
            : throw new DomainValidationException("Enabled must be TRUE or FALSE.");
    }
}
