using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Application.Servers;
using WindowsScriptRunner.Domain;
using WindowsScriptRunner.Domain.Exceptions;
using WindowsScriptRunner.Domain.Identifiers;
using WindowsScriptRunner.Domain.Servers;
using WindowsScriptRunner.Web.Security;

namespace WindowsScriptRunner.Web.Pages.Administration;

[Authorize(Policy = AuthorizationPolicies.Administrator)]
public sealed class ServiceWatchModel(
    IServiceWatchRepository watchRepository,
    IManagedServerRepository serverRepository,
    IWorkerCoordinationClock clock,
    SaveServiceWatchHandler saveHandler) : PageModel
{
    [BindProperty]
    [Required]
    public Guid? WatchedServerId { get; set; }

    [BindProperty]
    [Required]
    public Guid? SecondServerId { get; set; }

    /// <summary>The rule that the form showed, or null when there was none.</summary>
    [BindProperty]
    public DateTimeOffset? ExpectedUpdatedUtc { get; set; }

    public ServiceWatch? Watch { get; private set; }
    public bool IsOverdue { get; private set; }
    public IReadOnlyList<SelectListItem> Servers { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        await LoadAsync(cancellationToken);
        WatchedServerId = Watch?.WatchedServerId.Value;
        SecondServerId = Watch?.SecondServerId.Value;
        ExpectedUpdatedUtc = Watch?.UpdatedUtc;
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return BadRequest();
        }

        // Before saving, because a refused change would otherwise be shown as the current rule.
        await LoadAsync(cancellationToken);
        try
        {
            await saveHandler.HandleAsync(
                new SaveServiceWatchCommand(
                    new ManagedServerId(WatchedServerId!.Value),
                    new ManagedServerId(SecondServerId!.Value),
                    ExpectedUpdatedUtc),
                cancellationToken);
            return RedirectToPage();
        }
        catch (EntityNotFoundException)
        {
            return NotFound();
        }
        catch (DomainValidationException exception)
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
            ModelState.AddModelError(string.Empty, exception.Message);
        }
        catch (ApplicationConflictException)
        {
            Response.StatusCode = StatusCodes.Status409Conflict;
            ModelState.AddModelError(
                string.Empty,
                "The rule was changed after you opened this page, or the Worker checked it at the same moment, so nothing was saved. Open this page again to see the current rule.");
        }

        return Page();
    }

    public static string Describe(ServiceWatchResult? result) => result switch
    {
        ServiceWatchResult.Running => "Running",
        ServiceWatchResult.Stopped => "Stopped",
        ServiceWatchResult.Unknown => "Not certain: the service is not installed, or it was just starting or stopping",
        ServiceWatchResult.Unreachable => "Not reachable",
        ServiceWatchResult.AccessDenied => "Access denied or endpoint not registered",
        ServiceWatchResult.InvalidAnswer => "Invalid answer",
        ServiceWatchResult.EndpointMissing => "Service watch endpoint not registered",
        ServiceWatchResult.Blocked => "Not asked: the server is disabled or outside the domains the Worker may connect to",
        ServiceWatchResult.Failed => "Failed or took longer than 30 seconds",
        _ => "Not checked yet",
    };

    public static string Describe(ServiceStartDecision? decision) => decision switch
    {
        ServiceStartDecision.OnlyWatched => "Recorded only",
        ServiceStartDecision.TooLate => "Recorded as too late: the last certain answer before it was more than 10 minutes old, or SQL Server's clock was set back",
        _ => string.Empty,
    };

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        Watch = await watchRepository.GetAsync(cancellationToken);
        var servers = (await serverRepository.ListEnabledAsync(null, cancellationToken))
            .Select(enabled => enabled.Server)
            .ToList();
        if (Watch is not null)
        {
            var now = await clock.GetUtcNowAsync(cancellationToken);
            IsOverdue = now - (Watch.LastCheckUtc ?? Watch.UpdatedUtc) > TimeSpan.FromMinutes(5);
            // A server of the rule may have been disabled since. Without it the form would show another rule.
            foreach (var id in new[] { Watch.WatchedServerId, Watch.SecondServerId })
            {
                if (servers.All(server => server.Id != id) &&
                    await serverRepository.GetByIdAsync(id, cancellationToken) is { } disabled)
                {
                    servers.Add(disabled);
                }
            }
        }

        Servers = servers
            .OrderBy(server => server.Name.Value, StringComparer.OrdinalIgnoreCase)
            .Select(server => new SelectListItem(
                server.IsEnabled ? server.Name.Value : $"{server.Name.Value} (disabled)",
                server.Id.Value.ToString("D")))
            .ToArray();
    }
}
