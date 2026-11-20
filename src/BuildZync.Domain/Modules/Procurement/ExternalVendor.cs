namespace BuildZync.Domain.Modules.Procurement;

/// <summary>
/// Contractor private supplier directory row (DB v3.2 T30).
/// External record only — no BuildZync login / no supplier portal user id.
/// </summary>
public sealed record ExternalVendor(
    Guid Id,
    Guid OrganisationId,
    string VendorName,
    string ContactPerson,
    string Phone,
    string Category,
    bool IsActive,
    string? Email = null);
