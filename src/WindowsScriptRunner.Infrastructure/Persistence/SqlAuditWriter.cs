using Microsoft.Extensions.Logging;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Domain.Auditing;
using WindowsScriptRunner.Infrastructure.Persistence.Mapping;

namespace WindowsScriptRunner.Infrastructure.Persistence;

public sealed class SqlAuditWriter(
    WindowsScriptRunnerDbContext dbContext,
    ILogger<SqlAuditWriter> logger) : IAuditWriter
{
    public Task WriteAsync(AuditEvent auditEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            // EF checks the key itself; scanning every tracked entity per event makes large imports quadratic.
            dbContext.AuditEvents.Add(PersistenceMapper.ToEntity(auditEvent));
        }
        catch (InvalidOperationException exception)
        {
            throw new ApplicationConflictException(
                "An audit event with the same identifier is already tracked in this persistence scope.",
                exception);
        }

        logger.LogDebug(
            "Audit writer staged event {AuditEventId} for entity type {EntityType}",
            auditEvent.Id,
            auditEvent.EntityType);
        return Task.CompletedTask;
    }
}
