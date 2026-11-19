using BuildZync.Api.Endpoints.ActiveProject;
using BuildZync.Api.Endpoints.AdminGovernance;
using BuildZync.Api.HealthChecks;
using BuildZync.Application.DependencyInjection;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDev2ActiveAndAdminSkeletons();

// Synthetic fixtures are opt-in and blocked in Production (M0-10 safety).
var enableSyntheticFixtures = builder.Configuration.GetValue(
    "BuildZync:EnableSyntheticFixtures",
    false);
builder.Services.AddDev2SyntheticActiveFixtures(builder.Environment, enableSyntheticFixtures);

var app = builder.Build();

app.UseHttpsRedirection();

app.MapBuildZyncHealthEndpoints();
app.MapActiveProjectSkeletonEndpoints();
app.MapAdminGovernanceSkeletonEndpoints();

app.Run();

public partial class Program;
