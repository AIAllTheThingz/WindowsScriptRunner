using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Contracts.Servers;
using WindowsScriptRunner.Web.Security;

namespace WindowsScriptRunner.Web.Pages.Collections;

[Authorize]
public sealed class IndexModel(
    IPortalOverviewReader overviewReader,
    IAuthorizationService authorizationService,
    ICurrentUser currentUser) : PageModel
{
    public const int MaximumRuns = 50;

    public bool CanRequest { get; private set; }
    public IReadOnlyList<ServerCollectionRunResponse> Runs { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        try
        {
            CanRequest = (await authorizationService.AuthorizeAsync(User, AuthorizationPolicies.JobOperator)).Succeeded;
            Runs = await overviewReader.ListCollectionRunsAsync(
                await authorizationService.GetVisibleRequesterAsync(User, currentUser),
                null,
                MaximumRuns,
                cancellationToken);
            return Page();
        }
        catch (AuthenticationMappingException)
        {
            return Forbid();
        }
    }
}
