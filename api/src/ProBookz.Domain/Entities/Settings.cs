namespace ProBookz.Domain.Entities;

/// <summary>One row per tenant. Defaults match the current ProBookz.</summary>
public class TenantSettings
{
    public Guid TenantId { get; set; }

    /// <summary>Goes up with every change; each version is a row in <see cref="SettingsRevision"/>. 0 = as at sign-up or before P02.</summary>
    public int Version { get; set; }
    /// <summary>The one opening date for all opening balances. Set by the opening workbench only.</summary>
    public DateOnly? OpeningDate { get; set; }
    /// <summary>The approved service rules set the service charge, discount, commission and agent fee. Only `SettingsService.SwitchRulesAsync` turns this on, with a recorded confirmation (PB-Q21, PB-Q22).</summary>
    public bool AutoRules { get; set; }

    public string BusinessName { get; set; } = "My Business Services";
    public string TradeName { get; set; } = "";
    public string Address { get; set; } = "";
    public string Trn { get; set; } = "";
    public string Mobile { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Whatsapp { get; set; } = "";
    public string Email { get; set; } = "";
    public string BankName { get; set; } = "";
    public string BankAccount { get; set; } = "";
    public string Iban { get; set; } = "";
    public string Currency { get; set; } = "AED";
    public string? LogoFileId { get; set; }

    public decimal VatRate { get; set; } = 5;
    public bool VatInclusive { get; set; }
    public int VatQuarterEndMonth { get; set; } = 3;
    public bool ClaimInputVat { get; set; } = true;

    public string InvoiceHeader { get; set; } = "";
    public string InvoiceFooter { get; set; } = "Thank you for your business.";
    public string InvoiceTerms { get; set; } = "";
    public string QuotationTerms { get; set; } = "This quotation is valid for 15 days.";
    public string StatementFooter { get; set; } = "";
    public Dictionary<string, string> Prefixes { get; set; } = new()
    {
        ["INV"] = "INV-", ["QUO"] = "QUO-", ["PAY"] = "PAY-", ["BILL"] = "BILL-", ["ADJ"] = "ADJ-", ["ENQ"] = "ENQ-",
    };

    public int ExpiryWarningDays { get; set; } = 30;
    public bool HideUnapproved { get; set; }
    public bool Approvals { get; set; }
    /// <summary>The final approval must come from another person than the first one. Off until the business decides PB-Q17.</summary>
    public bool TwoPeople { get; set; }
    /// <summary>Warn when a customer reaches this part of the credit limit. 100 = only above the limit, as before P04.</summary>
    public int CreditWarnPercent { get; set; } = 100;
    public decimal DefaultServiceCharge { get; set; }
    public decimal DefaultAgentCommission { get; set; }
    public decimal DefaultAgentFee { get; set; }
    public string DefaultCommissionSettlement { get; set; } = "deducted";

    public List<string> ServiceTypes { get; set; } = ["Visa renewal", "New visa", "Visa cancellation", "Emirates ID", "Medical", "Labour card", "Trade licence", "Tawjeeh", "Attestation", "Typing"];
    public List<string> ExpenseCategories { get; set; } = ["Rent", "Salaries", "Utilities", "Internet & phone", "Stationery", "Transport", "Food", "Maintenance", "Marketing", "Licence & fees", "Bank charges", "Loan interest", "Staff commission", "Other"];
    public List<string> CompanyDocTypes { get; set; } = ["Trade License", "Immigration Card", "Eejari", "Mohre", "Other"];
    public List<string> EmployeeDocTypes { get; set; } = ["Visa", "EID", "Labour Card", "ILOE", "Insurance", "Passport", "Other"];
    public List<string> TrackerDocTypes { get; set; } = ["Passport", "Emirates ID", "Trade licence", "Cheque book", "Other"];
    public List<string> TrackerHolderTypes { get; set; } = ["Office", "Staff", "Customer", "Agent", "Government", "Other"];

    // HR & payroll
    public string HrEmployerMolId { get; set; } = "";
    public string HrEmployerBankRouting { get; set; } = "";
    public int HrLeaveNoticeDays { get; set; } = 60;
    public int HrMaxOnLeave { get; set; } = 1;
    public decimal HrRounding { get; set; }
    public decimal HrOvertimeRate { get; set; } = 1.25m;
    public decimal HrWorkHoursPerDay { get; set; } = 8;
}
