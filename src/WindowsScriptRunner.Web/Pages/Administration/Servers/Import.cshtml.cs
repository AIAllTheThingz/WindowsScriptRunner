using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Application.Servers;
using WindowsScriptRunner.Domain.Exceptions;
using WindowsScriptRunner.Web.Security;

namespace WindowsScriptRunner.Web.Pages.Administration.Servers;

[Authorize(Policy = AuthorizationPolicies.Administrator)]
public sealed class ImportModel(ImportServersHandler importHandler) : PageModel
{
    private const int MaximumBytes = 1_048_576;

    public ImportServersResult? Result { get; private set; }

    public async Task<IActionResult> OnPostAsync(IFormFile? file, CancellationToken cancellationToken)
    {
        if (file is null || file.Length is 0 or > MaximumBytes)
        {
            return Fail(StatusCodes.Status400BadRequest, "Choose a CSV file of at most 1 MB.");
        }

        try
        {
            using var reader = new StreamReader(
                file.OpenReadStream(),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true));
            Result = await importHandler.HandleAsync(new ImportServersCommand(reader), cancellationToken);
            if (Result.Errors.Count > 0)
            {
                Response.StatusCode = StatusCodes.Status400BadRequest;
            }

            return Page();
        }
        catch (DecoderFallbackException)
        {
            return Fail(StatusCodes.Status400BadRequest, "The file is not UTF-8. In Excel, save it as \"CSV UTF-8\".");
        }
        // A server saved after this import read the clock is refused by the domain, so it is the same conflict.
        catch (Exception exception) when (exception is ApplicationConflictException or DomainValidationException)
        {
            return Fail(
                StatusCodes.Status409Conflict,
                "Someone else changed the server list during the import. Nothing was saved. Import the file again.");
        }
    }

    private PageResult Fail(int statusCode, string message)
    {
        Response.StatusCode = statusCode;
        ModelState.AddModelError(string.Empty, message);
        return Page();
    }
}
