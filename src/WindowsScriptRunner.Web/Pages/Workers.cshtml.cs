using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Contracts.Workers;
using WindowsScriptRunner.Web.Security;

namespace WindowsScriptRunner.Web.Pages;

[Authorize(Policy = AuthorizationPolicies.WorkerReader)]
public sealed class WorkersModel(
    IPortalOverviewReader overviewReader,
    IWorkerCoordinationClock clock,
    IConfiguration configuration) : PageModel
{
    public IReadOnlyList<(WorkerSummaryResponse Worker, string Status)> Workers { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        // shortcut: shows the first 100 workers by name, add paging when a deployment nears that many.
        var workers = await overviewReader.ListWorkersAsync(100, cancellationToken);
        var now = await clock.GetUtcNowAsync(cancellationToken);
        var staleAfter = configuration.GetWorkerStaleAfter();
        Workers = workers
            .Select(worker => (worker, PortalOverview.GetWorkerStatus(worker, now, staleAfter)))
            .ToArray();
    }
}
