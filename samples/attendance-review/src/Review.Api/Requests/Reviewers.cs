namespace Review.Api.Requests;

/// <summary>Direct role checks for a fixed local roster. Header values are synthetic identities.</summary>
internal static class Reviewers
{
    /// <summary>Demo identities with fixed roles and offices.</summary>
    internal static readonly Dictionary<string, (string Role, string Office)> People = new()
    {
        ["manager"] = ("Manager", "north"),
        ["backup"] = ("Manager", "north"),
        ["admin"] = ("Admin", "north"),
        ["admin2"] = ("Admin", "north"),
        ["viewer"] = ("Viewer", "north"),
        ["south"] = ("Admin", "south")
    };

    /// <summary>Restricts rows before paging or loading details.</summary>
    /// <param name="query">Requests in the local database.</param>
    /// <param name="actor">Header identity.</param>
    /// <returns>Only requests visible to this actor.</returns>
    internal static IQueryable<ReviewRequest> Visible(IQueryable<ReviewRequest> query, string actor)
    {
        // TODO-SDK-07 Filter visible requests here and check assignment again when acting.
        var (role, office) = People[actor];
        return query.Where(r => r.Organization == office && r.Subject != actor &&
            (role != "Manager" || (r.Manager == actor && !r.Late)));
    }

    /// <summary>Checks current assignment independently of list visibility.</summary>
    /// <param name="r">Current request.</param>
    /// <param name="actor">Selected reviewer.</param>
    /// <returns>Whether the actor may decide on this visit.</returns>
    internal static bool Assigned(ReviewRequest r, string actor) =>
        People.TryGetValue(actor, out var person) && person.Office == r.Organization && actor != r.Subject &&
        (r.Status == "PendingManagerApproval" && person.Role == "Manager" && r.Manager == actor ||
         r.Status == "PendingAdminApproval" && person.Role == "Admin");
}
