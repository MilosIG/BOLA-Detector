namespace BolaDetector.Application;

public static class LocalCrudOwnerProfile
{
    public const string Organization = "org-a";
    private static readonly Guid OrganizationId = new("00000000-0000-0000-0000-000000000001");
    private static readonly Guid AliceId = new("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid BobId = new("00000000-0000-0000-0000-00000000000b");

    public static bool Supports(ConfiguredIdentity owner) => owner.Identity.OrganizationId == OrganizationId &&
        (owner.Name switch
        {
            "alice" => owner.Identity.Id == AliceId && owner.Identity.CredentialReference == "env:ALICE_TEST_USER",
            "bob" => owner.Identity.Id == BobId && owner.Identity.CredentialReference == "env:BOB_TEST_USER",
            _ => false
        });
}
