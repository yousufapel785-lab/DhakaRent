
using DhakaRent.DataAccess.Identity;
using DhakaRent.Entities.Models;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace DhakaRent.DataAccess.Context
{
    public class ApplicationDbContext
        : IdentityDbContext<ApplicationUser>
    {
        public ApplicationDbContext(
            DbContextOptions<ApplicationDbContext> options)
            : base(options)
        {
        }

        // Participant screens may include test invoices. Financial reports use the default live-only filter.
        public IQueryable<LeaseAgreement> OccupancyLeases => Leases.IgnoreQueryFilters(["LiveLedger"]);
        public IQueryable<RentInvoice> OccupancyInvoices => Invoices.IgnoreQueryFilters(["LiveLedger"]);
        public IQueryable<RentalBooking> UnresolvedDemoHomes => Set<RentalBooking>().Where(b =>
            b.Sandbox == true && b.LeaseId == null && b.SandboxMoveOut == null && b.PaidUtc != null &&
            b.TenantConfirmed && b.OwnerConfirmed && (b.Stage == BookingStage.Completed || b.Stage == BookingStage.PayoutDue));

        public async Task<bool> TenantHasHomeAsync(string tenantId, DateOnly start, int? bookingId = null, int? leaseId = null) =>
            await UnresolvedDemoHomes.AnyAsync(b => b.TenantId == tenantId && b.Id != bookingId) ||
            await Set<RentalBooking>().AnyAsync(b => b.TenantId == tenantId && b.HoldsUnit && b.Id != bookingId) ||
            await Leases.IgnoreQueryFilters().AnyAsync(l => l.TenantId == tenantId && l.Id != leaseId &&
                (l.EndDate == null && (l.ConfirmedMoveOut == null || l.ConfirmedMoveOut >= start) ||
                 !l.AwaitingHandover && (l.EndDate > start || l.EndDate >= start && l.ConfirmedMoveOut != null)));

        public IQueryable<OwnerSubscription> ActiveRentAccounting(DateOnly today) =>
            Set<OwnerSubscription>().Where(p => p.AccessFrom <= today && p.AccessThrough >= today ||
                p.PreviousFrom <= today && p.PreviousThrough >= today);

        public async Task<OwnerSubscription> AccountingPlanForAsync(string ownerId)
        {
            var plan = await Set<OwnerSubscription>().FindAsync(ownerId);
            if (plan != null) return plan;
            plan = new OwnerSubscription { OwnerId = ownerId, Plan = "Rent accounting" };
            Add(plan);
            return plan;
        }

        // Business Entity DbSets

        public DbSet<Property> Properties { get; set; }

        public DbSet<PropertyImage> PropertyImages { get; set; }

        public DbSet<SavedProperty> SavedProperties { get; set; }

        public DbSet<PropertyInquiry> PropertyInquiries { get; set; }

        public DbSet<Conversation> Conversations { get; set; }

        public DbSet<Message> Messages { get; set; }

        public DbSet<ViewingRequest> ViewingRequests { get; set; }

        public DbSet<PropertyReport> PropertyReports { get; set; }

        public DbSet<RentPredictionHistory>
            RentPredictionHistories
        { get; set; }

        // Property Management SaaS Entities

        public DbSet<Building> Buildings { get; set; }

        public DbSet<Floor> Floors { get; set; }

        public DbSet<RentalUnit> RentalUnits { get; set; }


        public DbSet<OperatingExpense> OperatingExpenses => Set<OperatingExpense>();
        public DbSet<BuildingStaffAssignment> BuildingStaff => Set<BuildingStaffAssignment>();
        public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

        public DbSet<LeaseAgreement> Leases => Set<LeaseAgreement>();
        public DbSet<RentInvoice> Invoices => Set<RentInvoice>();
        public DbSet<ManualPayment> Payments => Set<ManualPayment>();
        public DbSet<DepositPayment> DepositPayments => Set<DepositPayment>();

        protected override void OnModelCreating(
            ModelBuilder builder)
        {
            base.OnModelCreating(builder);


            builder.Entity<OwnerGatewayStore>().HasIndex(s => new { s.OwnerId, s.StoreId }).IsUnique();
            builder.Entity<OwnerGatewayStore>().HasOne<ApplicationUser>().WithMany().HasForeignKey(s => s.OwnerId).OnDelete(DeleteBehavior.Restrict);
            var collections = builder.Entity<TenancyPayment>();
            collections.HasOne(p => p.Invoice).WithMany().HasForeignKey(p => p.RentInvoiceId).OnDelete(DeleteBehavior.Restrict);
            collections.HasIndex(p => p.Reference).IsUnique();
            collections.HasIndex(p => p.RentalBookingId).IsUnique().HasFilter("[RentInvoiceId] IS NULL AND [Status] = 0");
            collections.HasIndex(p => p.RentInvoiceId).IsUnique().HasFilter("[RentInvoiceId] IS NOT NULL AND [Status] = 0");
            var bookings = builder.Entity<RentalBooking>();
            bookings.HasOne(b => b.Unit).WithMany().OnDelete(DeleteBehavior.Restrict);
            bookings.HasOne(b => b.Property).WithMany().OnDelete(DeleteBehavior.Restrict);
            bookings.HasOne<ApplicationUser>().WithMany().HasForeignKey(b => b.OwnerId).OnDelete(DeleteBehavior.Restrict);
            bookings.HasOne<ApplicationUser>().WithMany().HasForeignKey(b => b.TenantId).OnDelete(DeleteBehavior.Restrict);
            bookings.HasOne<LeaseAgreement>().WithMany().HasForeignKey(b => b.LeaseId).OnDelete(DeleteBehavior.Restrict);
            bookings.HasIndex(b => b.UnitId).IsUnique().HasFilter("[HoldsUnit] = 1");
            bookings.HasIndex(b => new { b.UnitId, b.TenantId }).IsUnique().HasFilter("[Stage] IN (0,1,2,3,4)");
            bookings.HasIndex(b => b.Reference).IsUnique();
            bookings.HasIndex(b => b.SettlementReference).IsUnique().HasFilter("[SettlementReference] IS NOT NULL");
            builder.Entity<AccountModeration>().HasIndex(m => new { m.UserId, m.OccurredUtc });

            builder.Entity<OwnerSubscription>().HasOne<ApplicationUser>().WithOne().HasForeignKey<OwnerSubscription>(s => s.OwnerId).OnDelete(DeleteBehavior.Restrict);
            builder.Entity<AccountingPayment>().HasOne<ApplicationUser>().WithMany().HasForeignKey(p => p.OwnerId).OnDelete(DeleteBehavior.Restrict);
            builder.Entity<AccountingPayment>().HasIndex(p => new { p.OwnerId, p.RenewalMonth }).IsUnique()
                .HasFilter("[RenewalMonth] IS NOT NULL AND [Status] IN (0,1,3,4,6)");
            builder.Entity<AccountingPayment>().HasIndex(p => p.TransactionId).IsUnique().HasFilter("[Status] <> 2");
            builder.Entity<AccountingPayment>().HasIndex(p => p.OwnerId).IsUnique().HasFilter("[Status] = 0");
            builder.Entity<AccountingPayment>().HasOne(p => p.Recipient).WithMany().HasForeignKey(p => p.RecipientId).OnDelete(DeleteBehavior.Restrict);
            builder.Entity<SubscriptionMonth>().HasOne<OwnerSubscription>().WithMany(s => s.Months).HasForeignKey(m => m.OwnerId);
            builder.Entity<SubscriptionMonth>().HasIndex(m => new { m.OwnerId, m.Month }).IsUnique();
            builder.Entity<SubscriptionMonth>().Property(m => m.ConfirmedUtc).IsConcurrencyToken();
            builder.Entity<SharedCharge>().HasIndex(s => new { s.OperatingExpenseId, s.LeaseAgreementId }).IsUnique();
            builder.Entity<SharedCharge>().HasOne<LeaseAgreement>().WithMany().HasForeignKey(s => s.LeaseAgreementId).OnDelete(DeleteBehavior.Restrict);
            builder.Entity<SharedCharge>().HasOne<OperatingExpense>().WithMany().HasForeignKey(s => s.OperatingExpenseId).OnDelete(DeleteBehavior.Restrict);
            builder.Entity<RentalNotice>().HasIndex(n => n.EventKey).IsUnique();
            builder.Entity<RentalNotice>().HasIndex(n => new { n.UserId, n.CreatedUtc });
            builder.Entity<PrivateDocument>().HasOne(d=>d.Content).WithOne().HasForeignKey<PrivateDocumentContent>(d=>d.PrivateDocumentId);
            builder.Entity<PrivateDocument>().HasOne<ApplicationUser>().WithMany().HasForeignKey(d=>d.TenantId).OnDelete(DeleteBehavior.Restrict);
            builder.Entity<PrivateDocument>().HasIndex(d=>d.ExpiresUtc);
            builder.Entity<BuildingStaffAssignment>().HasIndex(a => new { a.BuildingId, a.StaffUserId }).IsUnique();
            builder.Entity<BuildingStaffAssignment>().HasOne<ApplicationUser>().WithMany().HasForeignKey(a => a.StaffUserId).OnDelete(DeleteBehavior.Restrict);
            builder.Entity<ViewingRequest>().Property(v => v.Status).IsConcurrencyToken();
            builder.Entity<PropertyReport>().Property(r => r.Status).IsConcurrencyToken();
            builder.Entity<Property>().Property(p => p.ListingStatus).IsConcurrencyToken();
            builder.Entity<Property>().Property(p => p.UpdatedAt).IsConcurrencyToken();
            builder.Entity<LeaseAgreement>().HasOne<ApplicationUser>().WithMany().HasForeignKey(l => l.TenantId).OnDelete(DeleteBehavior.Restrict);
            builder.Entity<LeaseAgreement>().HasOne(l => l.Unit).WithMany().HasForeignKey(l => l.UnitId).OnDelete(DeleteBehavior.Restrict);
            // Operational billing and occupancy queries begin at physical handover.
            builder.Entity<LeaseAgreement>().HasQueryFilter("Handover", l => !l.AwaitingHandover)
                .HasQueryFilter("LiveLedger", l => !l.IsSandbox);
            builder.Entity<RentInvoice>().HasQueryFilter("Handover", i => !i.Lease.AwaitingHandover)
                .HasQueryFilter("LiveLedger", i => !i.Lease.IsSandbox);
            builder.Entity<ManualPayment>().HasQueryFilter("Handover", p => !p.Invoice.Lease.AwaitingHandover)
                .HasQueryFilter("LiveLedger", p => !p.Invoice.Lease.IsSandbox);
            builder.Entity<LeaseAgreement>().ToTable("Leases", t => t.UseSqlOutputClause(false));
            builder.Entity<LeaseAgreement>().HasIndex(l => l.UnitId).IsUnique().HasFilter("[EndDate] IS NULL");
            builder.Entity<LeaseAgreement>().HasIndex(l => new { l.TenantId, l.EndDate });
            builder.Entity<RentInvoice>().HasIndex(i => new { i.LeaseAgreementId, i.Month }).IsUnique();
            builder.Entity<RentInvoice>().HasOne(i => i.Lease).WithMany(l => l.Invoices).HasForeignKey(i => i.LeaseAgreementId).OnDelete(DeleteBehavior.Restrict);
            builder.Entity<ManualPayment>().HasIndex(p => new { p.RentInvoiceId, p.Reference }).IsUnique();
            builder.Entity<DepositPayment>().HasOne(p => p.Lease).WithMany(l => l.DepositPayments)
                .HasForeignKey(p => p.LeaseAgreementId).OnDelete(DeleteBehavior.Restrict);
            builder.Entity<DepositPayment>().HasQueryFilter("Handover", p => !p.Lease.AwaitingHandover)
                .HasQueryFilter("LiveLedger", p => !p.Lease.IsSandbox);
            builder.Entity<DepositPayment>().HasIndex(p => new { p.LeaseAgreementId, p.Reference }).IsUnique();
            builder.Entity<MaintenanceTicket>().Property(t => t.CompletedAtUtc).IsConcurrencyToken();
            builder.Entity<RentalUnit>().Property(u => u.OccupancyStatus).IsConcurrencyToken();
            builder.Entity<Property>().Property(p => p.Latitude).HasPrecision(9, 6);
            builder.Entity<Property>().Property(p => p.Longitude).HasPrecision(9, 6);
            // Inactive and rented listings retain their history and release their inventory unit.
            builder.Entity<Property>().HasIndex(p => p.UnitId).IsUnique()
                .HasFilter("[UnitId] IS NOT NULL AND [ListingStatus] <> 5 AND [ListingStatus] <> 6");
            builder.Entity<Property>().HasOne(p => p.Unit).WithMany().HasForeignKey(p => p.UnitId).OnDelete(DeleteBehavior.Restrict);
            builder.Entity<ListingMedia>().HasOne(m => m.Content).WithOne()
                .HasForeignKey<ListingMediaContent>(c => c.ListingMediaId);

            // 1. Property Configuration

            builder.Entity<Property>()
                .HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(p => p.OwnerId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<Property>()
                .Property(p => p.MonthlyRent)
                .HasPrecision(18, 2);

            builder.Entity<Property>()
                .Property(p => p.SizeInSqFt)
                .HasPrecision(10, 2);


            // 2. PropertyImage Configuration

            builder.Entity<PropertyImage>()
                .HasOne<Property>()
                .WithMany()
                .HasForeignKey(pi => pi.PropertyId)
                .OnDelete(DeleteBehavior.Restrict);


            // 3. SavedProperty Configuration

            builder.Entity<SavedProperty>()
                .HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(sp => sp.TenantId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<SavedProperty>()
                .HasOne<Property>()
                .WithMany()
                .HasForeignKey(sp => sp.PropertyId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<SavedProperty>()
                .HasIndex(sp => new
                {
                    sp.TenantId,
                    sp.PropertyId
                })
                .IsUnique();


            // 4. PropertyInquiry Configuration

            builder.Entity<PropertyInquiry>()
                .HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(pi => pi.TenantId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<PropertyInquiry>()
                .HasOne<Property>()
                .WithMany()
                .HasForeignKey(pi => pi.PropertyId)
                .OnDelete(DeleteBehavior.Restrict);


            // 5. Conversation Configuration

            builder.Entity<Conversation>()
                .HasOne<PropertyInquiry>()
                .WithOne()
                .HasForeignKey<Conversation>(
                    c => c.PropertyInquiryId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<Conversation>()
                .HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(c => c.TenantId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<Conversation>()
                .HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(c => c.OwnerId)
                .OnDelete(DeleteBehavior.Restrict);


            // 6. Message Configuration

            builder.Entity<Message>()
                .HasOne<Conversation>()
                .WithMany()
                .HasForeignKey(m => m.ConversationId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<Message>()
                .HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(m => m.SenderId)
                .OnDelete(DeleteBehavior.Restrict);


            // 7. ViewingRequest Configuration

            builder.Entity<ViewingRequest>()
                .HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(vr => vr.TenantId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<ViewingRequest>()
                .HasOne<Property>()
                .WithMany()
                .HasForeignKey(vr => vr.PropertyId)
                .OnDelete(DeleteBehavior.Restrict);


            // 8. PropertyReport Configuration

            builder.Entity<PropertyReport>()
                .HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(pr => pr.ReporterId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<PropertyReport>()
                .HasOne<Property>()
                .WithMany()
                .HasForeignKey(pr => pr.PropertyId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<PropertyReport>()
                .HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(pr => pr.ReviewedByAdminId)
                .OnDelete(DeleteBehavior.Restrict);


            // 9. RentPredictionHistory Configuration

            builder.Entity<RentPredictionHistory>()
                .HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(rp => rp.TenantId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<RentPredictionHistory>()
                .Property(rp => rp.PredictedRent)
                .HasPrecision(18, 2);


            // 10. Building Configuration

            builder.Entity<Building>()
                .HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(b => b.OwnerId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<Building>()
                .HasIndex(b => b.OwnerId);

            builder.Entity<Building>()
                .Property(b => b.Latitude)
                .HasPrecision(9, 6);

            builder.Entity<Building>()
                .Property(b => b.Longitude)
                .HasPrecision(9, 6);


            // 11. Floor Configuration

            builder.Entity<Floor>()
                .HasOne(f => f.Building)
                .WithMany(b => b.Floors)
                .HasForeignKey(f => f.BuildingId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<Floor>()
                .HasIndex(f => new
                {
                    f.BuildingId,
                    f.FloorNumber
                })
                .IsUnique();


            // 12. RentalUnit Configuration

            builder.Entity<RentalUnit>()
                .HasOne(u => u.Floor)
                .WithMany(f => f.Units)
                .HasForeignKey(u => u.FloorId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<RentalUnit>()
                .HasIndex(u => new
                {
                    u.FloorId,
                    u.UnitNumber
                })
                .IsUnique();

            builder.Entity<RentalUnit>()
                .Property(u => u.SizeInSqFt)
                .HasPrecision(10, 2);

            builder.Entity<RentalUnit>()
                .Property(u => u.StandardMonthlyRent)
                .HasPrecision(18, 2);


            // Useful Indexes

            builder.Entity<Property>()
                .HasIndex(p => p.OwnerId);

            builder.Entity<Property>()
                .HasIndex(p => new
                {
                    p.ListingStatus,
                    p.Area
                });

            builder.Entity<PropertyInquiry>()
                .HasIndex(pi => pi.TenantId);

            builder.Entity<Message>()
                .HasIndex(m => new
                {
                    m.ConversationId,
                    m.SentAt
                });

            builder.Entity<ViewingRequest>()
                .HasIndex(vr => new
                {
                    vr.PropertyId,
                    vr.RequestedDateTime
                });

            builder.Entity<PropertyReport>()
                .HasIndex(pr => pr.Status);

            builder.Entity<RentPredictionHistory>()
                .HasIndex(rp => new
                {
                    rp.TenantId,
                    rp.PredictedAt
                });
        }
    }
}
