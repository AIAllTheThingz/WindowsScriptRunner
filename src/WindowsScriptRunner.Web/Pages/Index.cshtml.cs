using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Contracts.Jobs;
using WindowsScriptRunner.Domain;
using WindowsScriptRunner.Web.Security;

namespace WindowsScriptRunner.Web.Pages;

[Authorize]
public class IndexModel(
    IPortalOverviewReader overviewReader,
    IWorkerCoordinationClock clock,
    IConfiguration configuration,
    IAuthorizationService authorizationService,
    ICurrentUser currentUser) : PageModel
{
    public bool ShowsAllJobs { get; private set; }
    public IReadOnlyList<(string Label, int Count)> JobCounts { get; private set; } = [];
    public IReadOnlyList<JobSummaryResponse> RecentJobs { get; private set; } = [];
    public (int Online, int Enabled)? Workers { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        try
        {
            var requester = await authorizationService.GetVisibleRequesterAsync(User, currentUser);
            ShowsAllJobs = requester is null;
            var now = await clock.GetUtcNowAsync(cancellationToken);
            var counts = await overviewReader.CountJobsAsync(requester, now.AddDays(-7), cancellationToken);
            int Sum(params JobStatus[] statuses) => statuses.Sum(status => counts.GetValueOrDefault(status));
            JobCounts =
            [
                ("Waiting", Sum(
                    JobStatus.Submitted,
                    JobStatus.Validated,
                    JobStatus.DryRunQueued,
                    JobStatus.DryRunCompleted,
                    JobStatus.Approved,
                    JobStatus.ExecutionQueued)),
                ("Running", Sum(
                    JobStatus.DryRunRunning,
                    JobStatus.Claimed,
                    JobStatus.Executing,
                    JobStatus.PostValidation)),
                ("Awaiting approval", Sum(JobStatus.AwaitingApproval)),
                ("Completed, last 7 days", Sum(JobStatus.Completed, JobStatus.CompletedWithWarnings)),
                ("Failed, last 7 days", Sum(JobStatus.Failed, JobStatus.TimedOut, JobStatus.Blocked)),
            ];
            RecentJobs = await overviewReader.ListJobsAsync(requester, null, 0, 10, cancellationToken);

            if ((await authorizationService.AuthorizeAsync(User, AuthorizationPolicies.WorkerReader)).Succeeded)
            {
                var staleAfter = configuration.GetWorkerStaleAfter();
                var enabled = (await overviewReader.ListWorkersAsync(100, cancellationToken))
                    .Where(worker => worker.IsEnabled)
                    .ToArray();
                Workers = (
                    enabled.Count(worker => PortalOverview.GetWorkerStatus(worker, now, staleAfter) == "Online"),
                    enabled.Length);
            }

            return Page();
        }
        catch (AuthenticationMappingException)
        {
            return Forbid();
        }
    }
}
