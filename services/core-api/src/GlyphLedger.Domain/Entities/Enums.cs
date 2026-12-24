namespace GlyphLedger.Domain.Entities;

public enum DocumentCategory
{
    Unknown = 0,
    IdCard = 1,
    Document = 2,
    Form = 3,
    Invoice = 4
}

public enum DocumentStatus
{
    Pending = 0,
    Processing = 1,
    Ready = 2,
    Failed = 3
}
