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
        var rows = 0;
        // One line at a time: a value cannot hold a line break, and an unclosed quote then costs one line, not the file.
        for (var row = 1; csv.ReadLine() is { } line; row++)
        {
            try
            {
                if (row == 1)
                {
                    if (!Split(line).SequenceEqual(Header, StringComparer.OrdinalIgnoreCase))
                    {
                        break;
                    }

                    continue;
                }

                if (line.Trim(',', ' ', '\t').Length == 0)
                {
                    continue;
                }

                if (++rows > MaximumServers)
                {
                    errors.Add($"One file can hold at most {MaximumServers} servers.");
                    return [];
                }

                var server = ReadServer(Split(line), now);
                if (!servers.TryAdd(server.Name, server))
                {
                    throw new DomainValidationException($"{server.Name} is listed twice.");
                }
            }
            catch (DomainValidationException exception)
            {
                errors.Add(string.Create(CultureInfo.InvariantCulture, $"Row {row}: {exception.Message}"));
            }
        }

        if (rows == 0 && errors.Count == 0)
        {
            errors.Add($"The first row must be {string.Join(',', Header)}, followed by one row for each server.");
        }

        return [.. servers.Values];
    }

    private static string[] Split(string line)
    {
        using var parser = new TextFieldParser(new StringReader(line)) { Delimiters = [","] };
        try
        {
            return parser.ReadFields() ?? [];
        }
        catch (MalformedLineException)
        {
            throw new DomainValidationException("The quotation marks are not valid CSV.");
        }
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
