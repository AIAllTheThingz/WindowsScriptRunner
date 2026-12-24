using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Contracts.Servers;
using WindowsScriptRunner.Domain;
using WindowsScriptRunner.Web.Security;

namespace WindowsScriptRunner.Web.Pages.Collections;

[Authorize]
public sealed class DetailsModel(
    IPortalOverviewReader overviewReader,
    IAuthorizationService authorizationService,
    ICurrentUser currentUser) : PageModel
{
    private const int PageSize = 50;

    [BindProperty(SupportsGet = true)]
    [Range(1, 100_000)]
    public int PageNumber { get; set; } = 1;

    [BindProperty(SupportsGet = true)]
    [Range(0, 100_000)]
    public int Skipped { get; set; }

    public bool HasNextPage { get; private set; }
    public ServerCollectionRunResponse Run { get; private set; } = null!;
    public IReadOnlyList<ServerCollectionResponse> Items { get; private set; } = [];

    public static string DescribeResult(ServerCollectionResponse item) => item switch
    {
        { CollectedUtc: not null } => "Collected",
        { Failure: nameof(ServerCollectionFailure.Unreachable) } => "Not reachable",
        // Windows tells only administrators that an endpoint is missing, so the Worker cannot tell these apart.
        { Failure: nameof(ServerCollectionFailure.AccessDenied) } => "Access denied or endpoint not registered",
        { Failure: nameof(ServerCollectionFailure.InvalidAnswer) } => "Invalid answer",
        { Failure: nameof(ServerCollectionFailure.EndpointMissing) } => "Inventory endpoint not registered",
        _ => item.JobStatus,
    };

    public async Task<IActionResult> OnGetAsync(Guid runId, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return BadRequest();
        }

        try
        {
            var requester = await authorizationService.GetVisibleRequesterAsync(User, currentUser);
            var runs = await overviewReader.ListCollectionRunsAsync(requester, runId, 1, cancellationToken);
            if (runs.Count == 0)
            {
                return NotFound();
            }

            Run = runs[0];
            var items = await overviewReader.ListCollectionsAsync(
                requester,
                runId,
                (PageNumber - 1) * PageSize,
                PageSize + 1,
                cancellationToken);
            HasNextPage = items.Count > PageSize;
            Items = items.Take(PageSize).ToArray();
            return Page();
        }
        catch (AuthenticationMappingException)
        {
            return Forbid();
        }
    }
}
