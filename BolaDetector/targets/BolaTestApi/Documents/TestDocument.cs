namespace BolaTestApi.Documents;

public sealed record TestDocument(string Id, string Owner, string Organization, string Title)
{
    public bool CanBeReadBy(string actor, string organization) =>
        Owner == actor && Organization == organization;
}
