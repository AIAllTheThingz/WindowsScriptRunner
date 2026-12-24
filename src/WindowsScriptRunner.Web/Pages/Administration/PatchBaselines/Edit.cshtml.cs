using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Application.Servers;
using WindowsScriptRunner.Domain.Exceptions;
using WindowsScriptRunner.Web.Security;

namespace WindowsScriptRunner.Web.Pages.Administration.PatchBaselines;

[Authorize(Policy = AuthorizationPolicies.Administrator)]
public sealed class EditModel(
    IPatchBaselineRepository baselineRepository,
    AddPatchBaselineHandler addHandler,
    UpdatePatchBaselineHandler updateHandler) : PageModel
{
    [BindProperty]
    public int? Build { get; set; }

    [BindProperty]
    public int? Revision { get; set; }

    [BindProperty]
    public DateOnly? ReleaseDate { get; set; }

    [BindProperty]
    public DateTimeOffset ExpectedUpdatedUtc { get; set; }

    [FromRoute]
    public int? ExistingBuild { get; set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (ExistingBuild is null)
        {
            return Page();
        }

        if (await baselineRepository.GetByBuildAsync(ExistingBuild.Value, cancellationToken) is not { } baseline)
        {
            return NotFound();
        }

        Build = baseline.Build;
        Revision = baseline.Revision;
        ReleaseDate = baseline.ReleaseDate;
        ExpectedUpdatedUtc = baseline.UpdatedUtc;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return BadRequest();
        }

        // The domain refuses these stand-ins for an empty field with a message that says what is allowed.
        var revision = Revision ?? -1;
        var releaseDate = ReleaseDate ?? DateOnly.MinValue;
        try
        {
            if (ExistingBuild is { } existingBuild)
            {
                await updateHandler.HandleAsync(
                    new UpdatePatchBaselineCommand(existingBuild, ExpectedUpdatedUtc, revision, releaseDate),
                    cancellationToken);
            }
            else
            {
                await addHandler.HandleAsync(
                    new AddPatchBaselineCommand(Build ?? 0, revision, releaseDate),
                    cancellationToken);
            }

            return RedirectToPage("/Administration/PatchBaselines/Index");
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
                ExistingBuild is null
                    ? "This build already has a baseline."
                    : "Someone else changed this baseline. Open it again to see the current values.");
        }

        return Page();
    }
}
