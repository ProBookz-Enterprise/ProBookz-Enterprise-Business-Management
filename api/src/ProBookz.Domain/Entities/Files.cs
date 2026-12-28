namespace ProBookz.Domain.Entities;

/// <summary>
/// A scanned document (passport, visa, Emirates ID, licence, receipt…) attached to a record.
/// Stored in PostgreSQL for now; move <see cref="Data"/> to Azure Blob Storage when volumes grow.
/// </summary>
public class StoredFile : TenantEntity
{
    /// <summary>What it is attached to: entity-document | staff | tracked-document | office-document | expense | customer | company-employee</summary>
    public string OwnerType { get; set; } = "";
    public Guid OwnerId { get; set; }
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public long Size { get; set; }
    public byte[] Data { get; set; } = [];
    public Guid? UploadedBy { get; set; }
}

public static class FileOwners
{
    public static readonly string[] All = ["entity-document", "staff", "tracked-document", "office-document", "expense", "customer", "company-employee"];
}
