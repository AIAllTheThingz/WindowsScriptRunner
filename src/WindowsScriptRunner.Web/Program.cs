using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using WindowsScriptRunner.Application;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Jobs;
using WindowsScriptRunner.Domain.Identifiers;
using WindowsScriptRunner.Infrastructure;
using WindowsScriptRunner.Web.Security;

var builder = WebApplication.CreateBuilder(args);

var configurationPath = Environment.GetEnvironmentVariable("WindowsScriptRunnerConfig");
if (!string.IsNullOrWhiteSpace(configurationPath))
{
    if (!Path.IsPathFullyQualified(configurationPath) ||
        !string.Equals(Path.GetExtension(configurationPath), ".json", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException(
            "WindowsScriptRunnerConfig must be an absolute path to a JSON file.");
    }

    builder.Configuration.AddJsonFile(configurationPath, optional: false, reloadOnChange: false);
    builder.Configuration.AddEnvironmentVariables();
    builder.Configuration.AddCommandLine(args);
}

builder.Services.AddRazorPages();
builder.Services.AddHttpContextAccessor();
builder.Services.AddApplication();
builder.Services.AddWebPortalApplication();
builder.Services.AddSingleton(_ =>
{
    var configured = builder.Configuration[
        "Automation:LocalHostInventory:ApprovedWorkerNodeId"];
    return Guid.TryParse(configured, out var workerNodeId) && workerNodeId != Guid.Empty
        ? new LocalHostInventoryRequestTarget(new WorkerNodeId(workerNodeId))
        : new LocalHostInventoryRequestTarget(null);
});
builder.Services.AddSingleton(
    TimeZoneInfo.FindSystemTimeZoneById(builder.Configuration["TimeZone"] ?? string.Empty));
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddScoped<ICurrentUser, HttpContextCurrentUser>();
builder.Services.AddSingleton<IAuthenticatedPrincipalMapper, WindowsPrincipalMapper>();
builder.Services.AddSingleton<IValidateOptions<WindowsAuthorizationOptions>, WindowsAuthorizationOptionsValidator>();
builder.Services.AddOptions<WindowsAuthorizationOptions>()
    .Bind(builder.Configuration.GetSection(WindowsAuthorizationOptions.SectionName))
    .ValidateOnStart();
builder.Services
    .AddAuthentication(NegotiateDefaults.AuthenticationScheme)
    .AddNegotiate();
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder(NegotiateDefaults.AuthenticationScheme)
        .RequireAuthenticatedUser()
        .Build();
    options.AddPolicy(
        AuthorizationPolicies.Authenticated,
        policy => policy.RequireAuthenticatedUser());
    options.AddPolicy(
        AuthorizationPolicies.JobOperator,
        policy => policy.AddRequirements(new WindowsGroupMembershipRequirement(
            new HashSet<WindowsAuthorizationCapability>
            {
                WindowsAuthorizationCapability.Operator,
                WindowsAuthorizationCapability.Administrator,
            })));
    options.AddPolicy(
        AuthorizationPolicies.WorkerReader,
        policy => policy.AddRequirements(new WindowsGroupMembershipRequirement(
            Enum.GetValues<WindowsAuthorizationCapability>().ToHashSet())));
    options.AddPolicy(
        AuthorizationPolicies.ReportReader,
        policy => policy.AddRequirements(new WindowsGroupMembershipRequirement(
            new HashSet<WindowsAuthorizationCapability>
            {
                WindowsAuthorizationCapability.ReportReader,
                WindowsAuthorizationCapability.Approver,
                WindowsAuthorizationCapability.Administrator,
            })));
    options.AddPolicy(
        AuthorizationPolicies.Approver,
        policy => policy.AddRequirements(new WindowsGroupMembershipRequirement(
            new HashSet<WindowsAuthorizationCapability>
            {
                WindowsAuthorizationCapability.Approver,
                WindowsAuthorizationCapability.Administrator,
            })));
    options.AddPolicy(
        AuthorizationPolicies.Administrator,
        policy => policy.AddRequirements(new WindowsGroupMembershipRequirement(
            new HashSet<WindowsAuthorizationCapability>
            {
                WindowsAuthorizationCapability.Administrator,
            })));
});
builder.Services.AddSingleton<IAuthorizationHandler, WindowsGroupMembershipHandler>();
builder.Services.AddSingleton<IAuthorizationHandler, JobResourceAuthorizationHandler>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStatusCodePages(async statusCodeContext =>
{
    var response = statusCodeContext.HttpContext.Response;
    if (response.StatusCode != StatusCodes.Status403Forbidden)
    {
        return;
    }

    response.ContentType = "text/html; charset=utf-8";
    await response.WriteAsync(
        "<!doctype html><html><body><h1>Access denied</h1><p>You do not have permission to access this resource.</p></body></html>");
});
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.MapStaticAssets().AllowAnonymous();
app.MapRazorPages().WithStaticAssets();
app.MapHealthChecks(
    "/health",
    new HealthCheckOptions
    {
        Predicate = registration => registration.Tags.Contains("live"),
    })
    .AllowAnonymous();
app.MapHealthChecks(
    "/health/live",
    new HealthCheckOptions
    {
        Predicate = registration => registration.Tags.Contains("live"),
    })
    .AllowAnonymous();
app.MapHealthChecks(
    "/health/ready",
    new HealthCheckOptions
    {
        Predicate = registration => registration.Tags.Contains("ready"),
    })
    .AllowAnonymous();

app.Run();
