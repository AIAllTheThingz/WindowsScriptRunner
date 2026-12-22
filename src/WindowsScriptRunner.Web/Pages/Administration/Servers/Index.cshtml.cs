using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Contracts.Servers;
using WindowsScriptRunner.Web.Security;

namespace WindowsScriptRunner.Web.Pages.Administration.Servers;

[Authorize(Policy = AuthorizationPolicies.Administrator)]
public sealed class IndexModel(IPortalOverviewReader overviewReader) : PageModel
{
    private const int PageSize = 50;

    [BindProperty(SupportsGet = true)]
    [StringLength(253)]
    public string? Search { get; set; }

    [BindProperty(SupportsGet = true)]
    [Range(1, 100_000)]
    public int PageNumber { get; set; } = 1;

    public bool HasNextPage { get; private set; }
    public IReadOnlyList<ServerSummaryResponse> Servers { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return BadRequest();
        }

        var servers = await overviewReader.ListServersAsync(
            Search?.Trim(),
            (PageNumber - 1) * PageSize,
            PageSize + 1,
            cancellationToken);
        HasNextPage = servers.Count > PageSize;
        Servers = servers.Take(PageSize).ToArray();
        return Page();
    }
}
