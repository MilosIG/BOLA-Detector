using System.Security.Cryptography;
using System.Text;
using BolaDetector.Application;
using BolaDetector.Infrastructure;
using NUnit.Framework;

namespace BolaDetector.UnitTests;

[TestFixture]
public sealed class AuthorizationModelTests
{
    private const string Owner = "opaque-owner";
    private static readonly Guid Id = Guid.NewGuid();
    private const string Json = """
        {"identities":[{"name":"owner","identity":{"id":"00000000-0000-0000-0000-000000000001","organizationId":"00000000-0000-0000-0000-000000000002","role":"member","credentialReference":"env:FIXTURE"}}],"resources":[{"id":"fixture","ownerId":"00000000-0000-0000-0000-000000000001","organizationId":"00000000-0000-0000-0000-000000000002","resourceType":"document"}],"operations":[{"operation":{"operationId":"read","method":"GET","path":"/documents/{id}"},"resourceType":"document","action":"read"}],"rules":[{"resourceType":"document","action":"read","requireOwner":true,"requireSameOrganization":true}]}
        """;

    [TestCase(ModelWriteStatus.Created)]
    [TestCase(ModelWriteStatus.Existing)]
    [TestCase(ModelWriteStatus.Archived)]
    [TestCase(ModelWriteStatus.Missing)]
    public async Task ValidModelPreservesRulesAndLegacyUtf8Digest(ModelWriteStatus status)
    {
        var store = new Store(status);
        var parser = new JsonAuthorizationModelParser();
        var snapshot = parser.Parse(Json, default);
        Assert.That(snapshot.Rules.Single().Allows(snapshot.Identities.Single().Identity, snapshot.Resources.Single()), Is.True);
        using var cancellation = new CancellationTokenSource();
        var result = await new ManageAuthorizationModels(parser, store).CreateAsync(Owner, Id, 1, Json, cancellation.Token);
        Assert.That(result.Status, Is.EqualTo(status));
        Assert.That(store.Scope, Is.EqualTo((Owner, Id, cancellation.Token)));
        Assert.That(store.Model!.Json, Is.EqualTo(Json));
        Assert.That(store.Model.Digest, Is.EqualTo(SHA256.HashData(Encoding.UTF8.GetBytes(Json))));
    }

    [TestCase(2, "AM_SCHEMA_VERSION")]
    [TestCase(1, "AM_DUPLICATE_PROPERTY")]
    [TestCase(1, "CFG_INVALID_TYPE")]
    [TestCase(1, "CFG_INVALID_REFERENCE")]
    [TestCase(1, "CFG_OWNER_BASELINE_DENIED")]
    [TestCase(1, "CFG_UNSUPPORTED_OPERATION")]
    [TestCase(1, "AM_SENSITIVE_CONTENT")]
    public async Task InvalidInputsAreRejectedBeforeTheWritePort(int schema, string code)
    {
        var input = code switch
        {
            "AM_DUPLICATE_PROPERTY" => "{\"IDENTITIES\":[]," + Json[1..],
            "CFG_INVALID_TYPE" => "{\"password\":\"synthetic\"," + Json[1..],
            "CFG_INVALID_REFERENCE" => Json.Replace("\"ownerId\":\"00000000-0000-0000-0000-000000000001\"",
                "\"ownerId\":\"00000000-0000-0000-0000-000000000099\"", StringComparison.Ordinal),
            "CFG_OWNER_BASELINE_DENIED" => Json.Replace("\"organizationId\":\"00000000-0000-0000-0000-000000000002\",\"resourceType\"",
                    "\"organizationId\":\"00000000-0000-0000-0000-000000000099\",\"resourceType\"", StringComparison.Ordinal),
            "CFG_UNSUPPORTED_OPERATION" => Json.Replace("\"method\":\"GET\"", "\"method\":\"POST\"", StringComparison.Ordinal),
            "AM_SENSITIVE_CONTENT" => Json.Replace("\"role\":\"member\"", "\"role\":\"Bearer synthetic\"", StringComparison.Ordinal),
            _ => Json
        };
        var store = new Store(ModelWriteStatus.Created);
        var result = await new ManageAuthorizationModels(new JsonAuthorizationModelParser(), store)
            .CreateAsync(Owner, Id, checked((ushort)schema), input, default);
        Assert.That(result.Status, Is.EqualTo(ModelWriteStatus.Invalid));
        Assert.That(result.Errors!.Select(item => item.Code), Does.Contain(code));
        Assert.That(store.Scope, Is.Null);
    }

    [Test]
    public void CancelledAdmissionNeverReachesPersistence()
    {
        var store = new Store(ModelWriteStatus.Created);
        var service = new ManageAuthorizationModels(new JsonAuthorizationModelParser(), store);
        Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await service.CreateAsync(Owner, Id, 1, Json, new CancellationToken(true)));
        Assert.That(store.Scope, Is.Null);
    }

    private sealed class Store(ModelWriteStatus status) : IAuthorizationModelStore
    {
        internal (string Owner, Guid Id, CancellationToken Token)? Scope { get; private set; }
        internal PreparedAuthorizationModel? Model { get; private set; }

        public Task<ModelWriteResult> AppendAsync(string owner, Guid id, PreparedAuthorizationModel model, CancellationToken token)
        {
            Scope = (owner, id, token);
            Model = model;
            return Task.FromResult(new ModelWriteResult(status));
        }

        public Task<IReadOnlyList<ModelVersion>> ReadVersionsAsync(string owner, Guid id, uint? before, int take, CancellationToken token) =>
            throw new NotSupportedException();
        public Task<StoredAuthorizationModel?> ReadAsync(string owner, Guid id, uint version, CancellationToken token) =>
            throw new NotSupportedException();
    }
}
