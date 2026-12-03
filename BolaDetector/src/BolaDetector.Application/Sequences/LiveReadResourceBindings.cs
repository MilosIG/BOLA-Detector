namespace BolaDetector.Application;

internal static class LiveReadResourceBindings
{
    public static bool TryBind(RelatedResourceResult live, RelatedResourceSequence sequence, Func<string, string> ownerFor,
        out Dictionary<string, (LifecycleResourceBinding Binding, ResourceState Baseline)> bindings)
    {
        bindings = new(StringComparer.Ordinal);
        if (live.ExecutionId == Guid.Empty || live.Cancelled || live.Failure is not null || live.Relationships.IsDefault ||
            !live.Relationships.SequenceEqual(sequence.Relationships) || live.Resources.IsDefault || live.History.IsDefault ||
            live.Resources.Length != sequence.Resources.Length || live.History.Length != sequence.Steps.Length ||
            live.Resources.Select(item => item.Identity?.Id).Distinct().Count() != live.Resources.Length ||
            live.Resources.Select(item => item.CreationKey).Distinct().Count() != live.Resources.Length)
            return false;

        for (var index = 0; index < sequence.Resources.Length; index++)
        {
            var definition = sequence.Resources[index];
            var matches = live.Resources.Where(item => item.Definition == definition).ToArray();
            if (matches is not [
                {
                    Identity: { } identity, LastConfirmedState: { } snapshot,
                    Cleanup: ResourceCleanupStatus.Required, Recovered: false
                } tracked])
                return false;

            var relationship = sequence.Relationships.SingleOrDefault(edge => edge.Source == definition.Id &&
                edge.Kind == ResourceRelationshipKind.ParentChild);
            var parent = relationship is null ? null : bindings[relationship.Target].Binding.Identity;
            var order = sequence.Resources.Length + index + 1;
            if (identity.Id == Guid.Empty || identity.Type != definition.Type || tracked.CreationKey == Guid.Empty ||
                snapshot.ExpectedIdentity != identity || snapshot.ExpectedParent != parent || snapshot.Order != order ||
                snapshot.ExpectedValue != sequence.Steps[index].Value || snapshot.Comparison != ResourceComparison.Initial ||
                tracked.Observations.IsDefault || !tracked.Observations.SequenceEqual([snapshot]) ||
                snapshot.Observation is not { Availability: ResourceAvailability.Present, State: { } state } ||
                state.Identity != identity || state.Parent != parent || state.Value != snapshot.ExpectedValue ||
                state.Owner != ownerFor(definition.Id) || state.Organization != LocalCrudOwnerProfile.Organization ||
                live.History[index] != new RelatedResourceEvent(index + 1, definition.Id, "Create", "Succeeded") ||
                live.History[order - 1] != new RelatedResourceEvent(order, definition.Id, "Observe", "Succeeded"))
                return false;

            bindings.Add(definition.Id, (new(live.ExecutionId, definition.Id, identity, state.Owner, state.Organization,
                parent, tracked.CreationKey, order), state));
        }

        return true;
    }
}
