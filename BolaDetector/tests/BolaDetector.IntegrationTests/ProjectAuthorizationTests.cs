using System.Security.Claims;
using BolaDetector.Api.Authorization;
using BolaDetector.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

[TestFixture]
public sealed class ProjectAuthorizationTests
{
    private const string NoDatabase = "Server=127.0.0.1;Port=1;Database=bola;User ID=unavailable;Connection Timeout=1";
    private const string Owner = "fixture-owner";
    private const string Other = "fixture-other";

    [TestCase(ProjectAccessOperation.Read, false, true)]
    [TestCase(ProjectAccessOperation.Append, false, true)]
    [TestCase(ProjectAccessOperation.Read, true, true)]
    [TestCase(ProjectAccessOperation.Append, true, false)]
    public async Task OwnerDecisionUsesPersistedArchiveState(ProjectAccessOperation operation, bool archived, bool allowed)
    {
        var project = Guid.NewGuid();
        await using var factory = RegistrationTests.CreatePlatformFactory(NoDatabase,
            configure: services => ReplaceReader(services, project, archived));
        await using var scope = factory.Services.CreateAsyncScope();
        using var cancellation = new CancellationTokenSource();

        Assert.That(await IsAllowedAsync(scope.ServiceProvider, Owner, project, operation, cancellation.Token), Is.EqualTo(allowed));
        var reader = (FixtureProjectReader)scope.ServiceProvider.GetRequiredService<IProjectAccessReader>();
        Assert.That(reader.LastToken, Is.EqualTo(cancellation.Token));
    }

    [Test]
    public async Task OtherOwnerAndMissingProjectBothFailDespiteAnOwnerClaimOutsideTheConfiguredClaim()
    {
        var project = Guid.NewGuid();
        await using var factory = RegistrationTests.CreatePlatformFactory(NoDatabase,
            configure: services => ReplaceReader(services, project, archived: false));
        await using var first = factory.Services.CreateAsyncScope();
        await using var second = factory.Services.CreateAsyncScope();
        foreach (var operation in new[] { ProjectAccessOperation.Read, ProjectAccessOperation.Append })
        {
            var decisions = await Task.WhenAll(
                IsAllowedAsync(first.ServiceProvider, Owner, project, operation),
                IsAllowedAsync(second.ServiceProvider, Other, project, operation));

            Assert.That(decisions, Is.EqualTo(new[] { true, false }));
            Assert.That(await IsAllowedAsync(first.ServiceProvider, Owner, Guid.NewGuid(), operation), Is.False);
        }
    }

    [TestCase(null, Owner)]
    [TestCase("target-fixture", Owner)]
    [TestCase("Identity.Application", null)]
    [TestCase("Identity.Application", " ")]
    public async Task InvalidPlatformPrincipalNeverLooksUpResource(string? authenticationType, string? id)
    {
        var project = Guid.NewGuid();
        await using var factory = RegistrationTests.CreatePlatformFactory(NoDatabase,
            configure: services => ReplaceReader(services, project, archived: false));
        await using var scope = factory.Services.CreateAsyncScope();
        var claims = new List<Claim> { new("X-Test-User", Owner), new("ownerId", Owner) };
        if (id is not null)
        {
            claims.Add(new(ClaimTypes.NameIdentifier, id));
        }

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType));
        Assert.That(await IsAllowedAsync(scope.ServiceProvider, principal, new ProjectAccess(project, ProjectAccessOperation.Read)), Is.False);
        Assert.That(await IsAllowedAsync(scope.ServiceProvider, principal, new ProjectAccess(project, ProjectAccessOperation.Append)), Is.False);
        Assert.That(((FixtureProjectReader)scope.ServiceProvider.GetRequiredService<IProjectAccessReader>()).LastToken, Is.Null);
    }

    [Test]
    public async Task EmptyResourceWrongResourceTypeAndUnsupportedOperationNeverLookUpResource()
    {
        var project = Guid.NewGuid();
        await using var factory = RegistrationTests.CreatePlatformFactory(NoDatabase,
            configure: services => ReplaceReader(services, project, archived: false));
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        Assert.That(await IsAllowedAsync(services, Owner, Guid.Empty), Is.False);
        Assert.That(await IsAllowedAsync(services, Owner, project, (ProjectAccessOperation)0), Is.False);
        Assert.That(await IsAllowedAsync(services, Principal(Owner), new { ProjectId = project, OwnerId = Owner }), Is.False);
        Assert.That(((FixtureProjectReader)services.GetRequiredService<IProjectAccessReader>()).LastToken, Is.Null);
    }

    internal static Task<bool> IsAllowedAsync(IServiceProvider services, string id, Guid project,
        ProjectAccessOperation operation = ProjectAccessOperation.Read, CancellationToken token = default) =>
        IsAllowedAsync(services, Principal(id), new ProjectAccess(project, operation, token));

    private static ClaimsPrincipal Principal(string id) => new(new ClaimsIdentity(
        [new Claim(ClaimTypes.NameIdentifier, id), new Claim("ownerId", Owner)], IdentityConstants.ApplicationScheme));

    internal static async Task<bool> IsAllowedAsync(IServiceProvider services, ClaimsPrincipal principal, object resource) =>
        (await services.GetRequiredService<IAuthorizationService>()
            .AuthorizeAsync(principal, resource, new ProjectOwnerRequirement())).Succeeded;

    private static void ReplaceReader(IServiceCollection services, Guid project, bool archived)
    {
        services.RemoveAll<IProjectAccessReader>();
        services.AddScoped<IProjectAccessReader>(_ => new FixtureProjectReader(project, archived));
    }

    private sealed class FixtureProjectReader(Guid project, bool archived) : IProjectAccessReader
    {
        internal CancellationToken? LastToken { get; private set; }

        public Task<ProjectAccessMetadata?> FindOwnedAsync(string trustedOwnerId, Guid projectId, CancellationToken cancellationToken)
        {
            LastToken = cancellationToken;
            return Task.FromResult<ProjectAccessMetadata?>(trustedOwnerId == Owner && projectId == project
                ? new(project, archived)
                : null);
        }
    }
}
