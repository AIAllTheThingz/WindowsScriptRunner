using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Application.Servers;
using WindowsScriptRunner.Domain.Exceptions;
using WindowsScriptRunner.Domain.Identifiers;
using WindowsScriptRunner.Web.Security;

namespace WindowsScriptRunner.Web.Pages.Administration.Servers;

[Authorize(Policy = AuthorizationPolicies.Administrator)]
public sealed class EditModel(
    IManagedServerRepository serverRepository,
    AddServerHandler addHandler,
    UpdateServerHandler updateHandler) : PageModel
{
    [BindProperty]
    public string? Name { get; set; }

    [BindProperty]
    public string? Environment { get; set; }

    [BindProperty]
    public string? Owner { get; set; }

    [BindProperty]
    public bool IsEnabled { get; set; } = true;

    [BindProperty]
    public DateTimeOffset ExpectedUpdatedUtc { get; set; }

    [FromRoute]
    public Guid? ServerId { get; set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (ServerId is null)
        {
            return Page();
        }

        if (ServerId == Guid.Empty ||
            await serverRepository.GetByIdAsync(new ManagedServerId(ServerId.Value), cancellationToken) is not { } server)
        {
            return NotFound();
        }

        Name = server.Name.Value;
        Environment = server.Environment;
        Owner = server.Owner;
        IsEnabled = server.IsEnabled;
        ExpectedUpdatedUtc = server.UpdatedUtc;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return BadRequest();
        }

        try
        {
            if (ServerId is { } serverId)
            {
                await updateHandler.HandleAsync(
                    new UpdateServerCommand(
                        new ManagedServerId(serverId),
                        ExpectedUpdatedUtc,
                        Environment ?? string.Empty,
                        Owner ?? string.Empty,
                        IsEnabled),
                    cancellationToken);
            }
            else
            {
                await addHandler.HandleAsync(
                    new AddServerCommand(
                        Name ?? string.Empty,
                        Environment ?? string.Empty,
                        Owner ?? string.Empty,
                        IsEnabled),
                    cancellationToken);
            }

            return RedirectToPage("/Administration/Servers/Index");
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
                ServerId is null
                    ? "This server is already in the list."
                    : "Someone else changed this server. Open it again to see the current values.");
        }

        return Page();
    }
}
