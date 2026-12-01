using Grsms.Domain.Employees;
using Grsms.Domain.Leave;
using Grsms.Domain.Organization;
using Grsms.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Grsms.Infrastructure.Persistence.Configurations;

// Phase 30 (1 December 2026, docs/45): leave management.

/// <summary>Table "LeaveTypes", with the eight types GREL starts from (HR adjusts the days on Leave setup).</summary>
internal class LeaveTypeConfiguration : IEntityTypeConfiguration<LeaveType>
{
    public void Configure(EntityTypeBuilder<LeaveType> b)
    {
        b.ToTable("LeaveTypes");
        b.ConfigureBase();
        b.Property(t => t.Code).HasMaxLength(20).IsRequired();
        b.HasIndex(t => t.Code).IsUnique();
        b.Property(t => t.Name).HasMaxLength(100).IsRequired();
        b.Property(t => t.DaysPerYear).HasPrecision(6, 1);
        b.Property(t => t.MaxCarryForwardDays).HasPrecision(6, 1);
        b.Property(t => t.Version).IsConcurrencyToken();

        // Seed rows must never change between builds: fixed dates and versions.
        b.HasData(LeaveWorkflow.DefaultTypes.Select(t => new LeaveType
        {
            Id = t.Id, Code = t.Code, Name = t.Name, DaysPerYear = t.Days, HasBalance = t.HasBalance, DaysByGrade = t.ByGrade, Paid = t.Paid,
            MaxCarryForwardDays = t.Carry, DocumentAfterDays = t.DocAfter, SortOrder = t.Id, IsActive = true,
            CreatedAt = BaseEntityConfiguration.SeedDate, CreatedBy = "system", Version = new Guid($"00000000-0000-0000-0030-{t.Id:000000000000}")
        }));
    }
}

/// <summary>Table "LeaveGradeEntitlements": annual leave days per grade.</summary>
internal class LeaveGradeEntitlementConfiguration : IEntityTypeConfiguration<LeaveGradeEntitlement>
{
    public void Configure(EntityTypeBuilder<LeaveGradeEntitlement> b)
    {
        b.ToTable("LeaveGradeEntitlements");
        b.ConfigureBase();
        b.Property(g => g.Days).HasPrecision(6, 1);
        b.HasOne<LeaveType>().WithMany().HasForeignKey(g => g.LeaveTypeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Grade>().WithMany().HasForeignKey(g => g.GradeId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(g => new { g.LeaveTypeId, g.GradeId });
    }
}

/// <summary>Table "PublicHolidays" (not unique by date: a removed holiday stays as a soft-deleted row).</summary>
internal class PublicHolidayConfiguration : IEntityTypeConfiguration<PublicHoliday>
{
    public void Configure(EntityTypeBuilder<PublicHoliday> b)
    {
        b.ToTable("PublicHolidays");
        b.ConfigureBase();
        b.Property(h => h.Name).HasMaxLength(100).IsRequired();
        b.HasIndex(h => h.Date);
    }
}

/// <summary>Table "LeaveBalances": one row per employee, type and year.</summary>
internal class LeaveBalanceConfiguration : IEntityTypeConfiguration<LeaveBalance>
{
    public void Configure(EntityTypeBuilder<LeaveBalance> b)
    {
        b.ToTable("LeaveBalances");
        b.ConfigureBase();
        b.Property(x => x.Entitled).HasPrecision(6, 1);
        b.Property(x => x.CarriedForward).HasPrecision(6, 1);
        b.Property(x => x.Adjusted).HasPrecision(6, 1);
        b.Property(x => x.AdjustmentNote).HasMaxLength(1000);
        b.Property(x => x.Version).IsConcurrencyToken();
        b.HasOne<Employee>().WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<LeaveType>().WithMany().HasForeignKey(x => x.LeaveTypeId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.EmployeeId, x.LeaveTypeId, x.Year }).IsUnique();
    }
}

/// <summary>Table "LeaveRequests".</summary>
internal class LeaveRequestConfiguration : IEntityTypeConfiguration<LeaveRequest>
{
    public void Configure(EntityTypeBuilder<LeaveRequest> b)
    {
        b.ToTable("LeaveRequests");
        b.ConfigureBase();
        b.Property(r => r.Number).HasMaxLength(40).IsRequired();
        b.HasIndex(r => r.Number).IsUnique();
        b.Property(r => r.EmployeeUserId).HasMaxLength(255).IsRequired();
        b.Property(r => r.EmployeeName).HasMaxLength(200).IsRequired();
        b.Property(r => r.EmployeeNumber).HasMaxLength(30).IsRequired();
        b.Property(r => r.Days).HasPrecision(6, 1);
        b.Property(r => r.DaysBeforeRecall).HasPrecision(6, 1);
        b.Property(r => r.Reason).HasMaxLength(1000);
        b.Property(r => r.ReliefUserId).HasMaxLength(255);
        b.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(r => r.RaisedByUserId).HasMaxLength(255).IsRequired();
        b.Property(r => r.ManagerUserId).HasMaxLength(255);
        b.Property(r => r.Version).IsConcurrencyToken();

        b.HasOne<Employee>().WithMany().HasForeignKey(r => r.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(r => r.EmployeeUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(r => r.ReliefUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(r => r.RaisedByUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(r => r.ManagerUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Department>().WithMany().HasForeignKey(r => r.DepartmentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<LeaveType>().WithMany().HasForeignKey(r => r.LeaveTypeId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(r => new { r.EmployeeId, r.StartDate });
        b.HasIndex(r => new { r.Status, r.StartDate });
        b.HasIndex(r => new { r.DepartmentId, r.StartDate });

        b.HasMany(r => r.Actions).WithOne().HasForeignKey(a => a.LeaveRequestId).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>Table "LeaveRequestActions": each request's history (never edited).</summary>
internal class LeaveRequestActionConfiguration : IEntityTypeConfiguration<LeaveRequestAction>
{
    public void Configure(EntityTypeBuilder<LeaveRequestAction> b)
    {
        b.ToTable("LeaveRequestActions");
        b.ConfigureBase();
        b.Property(a => a.Action).HasConversion<string>().HasMaxLength(20);
        b.Property(a => a.FromStatus).HasConversion<string>().HasMaxLength(20);
        b.Property(a => a.ToStatus).HasConversion<string>().HasMaxLength(20);
        b.Property(a => a.ActorUserId).HasMaxLength(255);
        b.Property(a => a.ActorName).HasMaxLength(200).IsRequired();
        b.Property(a => a.Comments).HasColumnType("text");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(a => a.ActorUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(a => new { a.LeaveRequestId, a.ActionAt });
    }
}
