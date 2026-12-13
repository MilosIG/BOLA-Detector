namespace BolaDetector.Domain;

//Korisnicki identitet koji se koristi u testovima
public sealed record TestIdentity(Guid Id, Guid OrganizationId, string Role, string CredentialReference);
