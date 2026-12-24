using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Time;
using WindowsScriptRunner.Contracts.Workers;
using WindowsScriptRunner.Domain.ValueObjects;
using WindowsScriptRunner.Web.Security;

namespace WindowsScriptRunner.Web.Pages;

internal static class PortalOverview
{
    /// <summary>
    /// Returns whose jobs the user may list, following the View job rule: everyone's (null) for
    /// report readers, approvers and administrators, otherwise only their own.
    /// </summary>
    public static async Task<UserIdentity?> GetVisibleRequesterAsync(
        this IAuthorizationService authorizationService,
        ClaimsPrincipal user,
        ICurrentUser currentUser) =>
        (await authorizationService.AuthorizeAsync(user, AuthorizationPolicies.ReportReader)).Succeeded
            ? null
            : currentUser.User;

    /// <summary>Reads the same setting and default the Worker uses to judge its own heartbeat.</summary>
    public static TimeSpan GetWorkerStaleAfter(this IConfiguration configuration) =>
        TimeSpan.FromSeconds(configuration.GetValue("Worker:WorkerStaleAfterSeconds", 90));

    public static string GetWorkerStatus(WorkerSummaryResponse worker, DateTimeOffset now, TimeSpan staleAfter) =>
        !worker.IsEnabled ? "Disabled"
        : worker.LastHeartbeatUtc >= now - staleAfter ? "Online"
        : "Offline";

    public static string FormatDate(DateOnly value) =>
        value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string FormatOrNever(this TimeZoneInfo timeZone, DateTimeOffset? value) =>
        value is { } time ? timeZone.Format(time) : "Never";
}
