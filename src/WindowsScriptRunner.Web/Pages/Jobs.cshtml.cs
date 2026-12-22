using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Contracts.Jobs;
using WindowsScriptRunner.Domain;
using WindowsScriptRunner.Web.Security;

namespace WindowsScriptRunner.Web.Pages;

[Authorize]
public sealed class JobsModel(
    IPortalOverviewReader overviewReader,
    IAuthorizationService authorizationService,
    ICurrentUser currentUser) : PageModel
{
    private const int PageSize = 50;

    [BindProperty(SupportsGet = true)]
    public JobStatus? Status { get; set; }

    [BindProperty(SupportsGet = true)]
    [Range(1, 100_000)]
    public int PageNumber { get; set; } = 1;

    public bool CanRequest { get; private set; }
    public bool HasNextPage { get; private set; }
    public IReadOnlyList<JobSummaryResponse> Jobs { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return BadRequest();
        }

        try
        {
            CanRequest = (await authorizationService.AuthorizeAsync(User, AuthorizationPolicies.JobOperator)).Succeeded;
            var jobs = await overviewReader.ListJobsAsync(
                await authorizationService.GetVisibleRequesterAsync(User, currentUser),
                Status,
                (PageNumber - 1) * PageSize,
                PageSize + 1,
                cancellationToken);
            HasNextPage = jobs.Count > PageSize;
            Jobs = jobs.Take(PageSize).ToArray();
            return Page();
        }
        catch (AuthenticationMappingException)
        {
            return Forbid();
        }
    }
}
