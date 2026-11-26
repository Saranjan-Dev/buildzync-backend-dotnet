
using BuildZync.Api;
using BuildZync.Api.Endpoints.ActiveProject;
using BuildZync.Api.Endpoints.AdminGovernance;
using BuildZync.Api.Endpoints.Identity;
using BuildZync.Application.DependencyInjection;
using BuildZync.Infrastructure.DependencyInjection;
using BuildZync.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

// OpenAPI document generation
builder.Services.AddOpenApi();

// BuildZync application and database
builder.Services.AddBuildZyncApplication();

builder.Services.AddGoogleOidcAuthentication(
    builder.Configuration,
    builder.Environment);

builder.Services.AddBuildZyncPersistence(
    BuildZyncConnection.Require(
        builder.Configuration.GetConnectionString(
            BuildZyncConnection.Name)));

// Existing Dev2 features
builder.Services.AddDev2ActiveAndAdminSkeletons();

// Synthetic fixtures: disabled in Production
var enableSyntheticFixtures =
    builder.Configuration.GetValue(
        "BuildZync:EnableSyntheticFixtures",
        false);

builder.Services.AddDev2SyntheticActiveFixtures(
    builder.Environment,
    enableSyntheticFixtures);

var app = builder.Build();

// OpenAPI + Swagger UI: Development only
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();

    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint(
            "/openapi/v1.json",
            "BuildZync API v1");

        options.RoutePrefix = "swagger";
    });
}

// Existing endpoints
app.MapBuildZyncHealth();
app.MapGoogleAuthEndpoints();
app.MapActiveProjectSkeletonEndpoints();
app.MapActiveProjectReadEndpoints();
app.MapActiveProjectTaskEndpoints();
app.MapActiveProjectQualityLifecycleEndpoints();
app.MapActiveProjectDailyReportEndpoints();
app.MapActiveProjectDocumentEndpoints();
app.MapActiveProjectAttendanceEndpoints();
app.MapActiveProjectProcurementEndpoints();
app.MapActiveProjectVariationEndpoints();
app.MapActiveProjectClaimEndpoints();
app.MapActiveProjectChatEndpoints();
app.MapActiveProjectHandoverEndpoints();
app.MapActiveProjectPaymentProofEndpoints();
app.MapActiveProjectEvidenceEndpoints();
app.MapActiveProjectWorkforceEndpoints();
app.MapActiveProjectTaskExecutionEndpoints();
app.MapActiveProjectStaffingEndpoints();
app.MapActiveProjectCompletionEndpoints();
app.MapActiveProjectNotificationEndpoints();
app.MapActiveProjectForecastEndpoints();
app.MapAdminGovernanceSkeletonEndpoints();
app.MapAdminGovernanceOperationalEndpoints();

app.UseHttpsRedirection();

app.Run();

public partial class Program;
