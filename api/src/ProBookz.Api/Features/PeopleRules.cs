using Microsoft.EntityFrameworkCore;
using ProBookz.Api.Common;
using ProBookz.Infrastructure;

namespace ProBookz.Api.Features;

/// <summary>Who the work is for: an employee of a company of this customer, on every route.</summary>
public static class PeopleRules
{
    public static async Task<string?> EmployeeProblemAsync(AppDbContext db, Guid employee, Guid? customer)
    {
        var company = await (from e in db.CompanyEmployees join c in db.Companies on e.CompanyId equals c.Id where e.Id == employee select c).FirstOrDefaultAsync();
        return company == null ? "The selected employee was not found."
            : company.CustomerId == null || company.CustomerId == customer ? null : $"This employee works for {company.Name}, which belongs to another customer.";
    }

    public static async Task RequireEmployeeAsync(AppDbContext db, Guid? employee, Guid? customer)
    {
        if (employee is { } id && await EmployeeProblemAsync(db, id, customer) is { } no) Db.Require(false, no);
    }
}
