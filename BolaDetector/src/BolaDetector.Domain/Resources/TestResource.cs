namespace BolaDetector.Domain;

//Resurs nad kojim provjeravamo autorizaciju u testovima
public sealed record TestResource(string Id, Guid OwnerId, Guid OrganizationId, string ResourceType);
