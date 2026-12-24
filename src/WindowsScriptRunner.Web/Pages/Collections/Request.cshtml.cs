using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Application.Servers;
using WindowsScriptRunner.Web.Security;

namespace WindowsScriptRunner.Web.Pages.Collections;

[Authorize(Policy = AuthorizationPolicies.JobOperator)]
public sealed class RequestModel(
    RequestServerCollectionHandler requestHandler,
    IPortalOverviewReader overviewReader) : PageModel
{
    [BindProperty]
    public string? Environment { get; set; }

    public IReadOnlyList<string> Environments { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken cancellationToken) =>
        Environments = await overviewReader.ListEnabledServerEnvironmentsAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        try
        {
            var result = await requestHandler.HandleAsync(
                new RequestServerCollectionCommand(Environment),
                cancellationToken);
            return RedirectToPage(
                "/Collections/Details",
                new { runId = result.RunId, skipped = result.Skipped == 0 ? null : (int?)result.Skipped });
        }
        catch (ApplicationValidationException exception)
        {
            ModelState.AddModelError(string.Empty, exception.Message);
        }
        catch (ApplicationConflictException)
        {
            Response.StatusCode = StatusCodes.Status409Conflict;
            ModelState.AddModelError(
                string.Empty,
                "The collection was not started. Another one may have started at the same moment, or server collection " +
                "is unavailable. Check the latest collections before trying again.");
        }

        await OnGetAsync(cancellationToken);
        return Page();
    }
}
