using System.ComponentModel.DataAnnotations;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using WindowsScriptRunner.Application.Servers;
using WindowsScriptRunner.Domain;
using WindowsScriptRunner.Web.Security;

namespace WindowsScriptRunner.Web.Pages.Reports;

[Authorize(Policy = AuthorizationPolicies.ReportReader)]
public sealed class PatchesModel(GetPatchReportHandler reportHandler, TimeZoneInfo timeZone) : PageModel
{
    private const int PageSize = 50;

    [BindProperty(SupportsGet = true)]
    public PatchResult? Result { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Environment { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Owner { get; set; }

    [BindProperty(SupportsGet = true)]
    [Range(1, 100_000)]
    public int PageNumber { get; set; } = 1;

    public bool HasNextPage { get; private set; }
    public IReadOnlyList<string> Environments { get; private set; } = [];
    public IReadOnlyList<string> Owners { get; private set; } = [];
    public IReadOnlyDictionary<PatchResult, int> Totals { get; private set; } = new Dictionary<PatchResult, int>();
    public IReadOnlyList<PatchReportItem> Items { get; private set; } = [];

    public static string DescribeResult(PatchReportItem item) => item.DaysBehind switch
    {
        null => PatchReport.Describe(item.Result),
        1 => "Behind (1 day)",
        _ => $"Behind ({item.DaysBehind} days)",
    };

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return BadRequest();
        }

        var matches = await FindAsync(cancellationToken);
        HasNextPage = matches.Length > PageNumber * PageSize;
        Items = matches.Skip((PageNumber - 1) * PageSize).Take(PageSize).ToArray();
        return Page();
    }

    public async Task<IActionResult> OnGetCsvAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return BadRequest();
        }

        // Excel reads a CSV file as UTF-8 only when it starts with the byte order mark.
        var csv = PatchReport.ToCsv(await FindAsync(cancellationToken), timeZone);
        return File([.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(csv)], "text/csv", "patch-report.csv");
    }

    private async Task<PatchReportItem[]> FindAsync(CancellationToken cancellationToken)
    {
        var report = await reportHandler.HandleAsync(timeZone, cancellationToken);
        Environments = Distinct(report.Select(item => item.Server.Environment));
        Owners = Distinct(report.Select(item => item.Server.Owner));
        var selected = report
            .Where(item => Matches(Environment, item.Server.Environment) && Matches(Owner, item.Server.Owner))
            .ToArray();
        Totals = Enum.GetValues<PatchResult>()
            .ToDictionary(result => result, result => selected.Count(item => item.Result == result));
        return Result is null ? selected : [.. selected.Where(item => item.Result == Result)];
    }

    // The database compares these names without regard to case as well.
    private static string[] Distinct(IEnumerable<string> values) =>
        [.. values.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];

    private static bool Matches(string? filter, string value) =>
        string.IsNullOrEmpty(filter) || string.Equals(filter, value, StringComparison.OrdinalIgnoreCase);
}
