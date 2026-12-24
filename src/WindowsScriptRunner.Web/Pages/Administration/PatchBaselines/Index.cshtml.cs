using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Domain.Servers;
using WindowsScriptRunner.Web.Security;

namespace WindowsScriptRunner.Web.Pages.Administration.PatchBaselines;

[Authorize(Policy = AuthorizationPolicies.Administrator)]
public sealed class IndexModel(IPatchBaselineRepository baselineRepository) : PageModel
{
    public IReadOnlyList<PatchBaseline> Baselines { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken cancellationToken) =>
        Baselines = await baselineRepository.ListAsync(cancellationToken);
}
