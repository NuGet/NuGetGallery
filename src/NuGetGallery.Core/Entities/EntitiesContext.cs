// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System;
using System.ComponentModel.DataAnnotations.Schema;
using System.Data.Common;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Data.Entity.Infrastructure.Annotations;
using System.Threading;
using System.Threading.Tasks;
using NuGet.Services.Entities;

namespace NuGetGallery
{
    /// <summary>
    /// This GalleryDbContextFactory is provided for running migrations in a flexible way as follows:
    /// 1. Run migration using DbConnection; (For DatabaseMigrationTools with Microsoft Entra ID token)
    /// 2. Run migration using connection string;
    /// 3. Run migration using default connection string ("Gallery.SqlServer") in a web.config; (For command-line migration with integrated Microsoft Entra ID/username+password)
    /// </summary>
    public class GalleryDbContextFactory : IDbContextFactory<EntitiesContext>
    {
        public static Func<EntitiesContext> GalleryEntitiesContextFactory;
        public EntitiesContext Create()
        {
            var factory = GalleryEntitiesContextFactory;
            return factory == null ? new EntitiesContext("Gallery.SqlServer", readOnly: false) : factory();
        }
    }

    [DbConfigurationType(typeof(EntitiesConfiguration))]
    public class EntitiesContext
        : ObjectMaterializedInterceptingDbContext, IEntitiesContext
    {
        private const string CertificatesThumbprintIndex = "IX_Certificates_Thumbprint";
        private const string DurableIdentityValuesValueIndex = "IX_DurableIdentityValues_Value";
        private const string UserSecurityPolicyUserKeyNameSubscriptionIndex = "IX_UserSecurityPolicy_UserKeyNameSubscription";

        static EntitiesContext()
        {
            // Don't run migrations, ever!
            Database.SetInitializer<EntitiesContext>(null);
        }

        /// <summary>
        /// The NuGet Gallery code should usually use this constructor, in order to respect read only mode.
        /// </summary>
        public EntitiesContext(string connectionString, bool readOnly)
            : base(connectionString)
        {
            ReadOnly = readOnly;
        }

        public EntitiesContext(DbConnection connection, bool readOnly)
            : base(connection, contextOwnsConnection: true)
        {
           ReadOnly = readOnly;
        }

        public IDisposable WithQueryHint(string queryHint)
        {
            if (QueryHint != null)
            {
                throw new InvalidOperationException("A query hint is already applied.");
            }

            return new QueryHintScope(this, queryHint);
        }

        public bool ReadOnly { get; private set; }
        public string QueryHint { get; private set; }
        public DbSet<Package> Packages { get; set; }
        public DbSet<PackageDeprecation> Deprecations { get; set; }
        public DbSet<PackageRegistration> PackageRegistrations { get; set; }
        public DbSet<PackageDependency> PackageDependencies { get; set; }
        public DbSet<PackageFramework> PackageFrameworks { get; set; }
        public DbSet<Credential> Credentials { get; set; }
        public DbSet<Scope> Scopes { get; set; }
        public DbSet<UserSecurityPolicy> UserSecurityPolicies { get; set; }
        public DbSet<ReservedNamespace> ReservedNamespaces { get; set; }
        public DbSet<Certificate> Certificates { get; set; }
        public DbSet<UserCertificate> UserCertificates { get; set; }
        public DbSet<DurableIdentityValue> DurableIdentityValues { get; set; }
        public DbSet<UserDurableIdentityValue> UserDurableIdentityValues { get; set; }
        public DbSet<SymbolPackage> SymbolPackages { get; set; }
        public DbSet<StagedPackage> StagedPackages { get; set; }
        public DbSet<StagedSymbolPackage> StagedSymbolPackages { get; set; }
        public DbSet<StagedPackageIdentity> StagedPackageIdentities { get; set; }
        public DbSet<StagingGroup> StagingGroups { get; set; }
        public DbSet<StagingBlobCleanup> StagingBlobCleanups { get; set; }
        public DbSet<PackageVulnerability> Vulnerabilities { get; set; }
        public DbSet<VulnerablePackageVersionRange> VulnerableRanges { get; set; }
        public DbSet<PackageRename> PackageRenames { get; set; }
        public DbSet<FederatedCredentialPolicy> FederatedCredentialPolicies { get; set; }
        public DbSet<FederatedCredential> FederatedCredentials { get; set; }

        /// <summary>
        /// User or organization accounts.
        /// </summary>
        public DbSet<User> Users { get; set; }

        public bool HasChanges => ChangeTracker.HasChanges();

        DbSet<T> IReadOnlyEntitiesContext.Set<T>()
        {
            return base.Set<T>();
        }

        public override int SaveChanges()
        {
            ThrowIfReadOnly();
            return base.SaveChanges();
        }

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            ThrowIfReadOnly();
            return base.SaveChangesAsync(cancellationToken);
        }

        public override async Task<int> SaveChangesAsync()
        {
            ThrowIfReadOnly();
            return await base.SaveChangesAsync();
        }

        private void ThrowIfReadOnly()
        {
            if (ReadOnly)
            {
                throw new ReadOnlyModeException("Save changes unavailable: the gallery is currently in read only mode, with limited service. Please try again later.");
            }
        }

        public void DeleteOnCommit<T>(T entity) where T : class
        {
            Set<T>().Remove(entity);
        }

        public void SetCommandTimeout(int? seconds)
        {
            ObjectContext.CommandTimeout = seconds;
        }

        public IDatabase GetDatabase()
        {
            return new DatabaseWrapper(Database);
        }

#pragma warning disable 618 // TODO: remove Package.Authors completely once production services definitely no longer need it
        protected override void OnModelCreating(DbModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Credential>()
                .HasKey(c => c.Key)
                .HasRequired(c => c.User)
                    .WithMany(u => u.Credentials)
                    .HasForeignKey(c => c.UserKey);

            modelBuilder.Entity<Scope>()
                .HasKey(c => c.Key);

            modelBuilder.Entity<Scope>()
                .HasOptional(sc => sc.Owner)
                .WithMany()
                .HasForeignKey(sc => sc.OwnerKey)
                .WillCascadeOnDelete(false);

            modelBuilder.Entity<Scope>()
                .HasOptional<Credential>(sc => sc.Credential)
                .WithMany(cr => cr.Scopes)
                .HasForeignKey(sc => sc.CredentialKey)
                .WillCascadeOnDelete(true);

            modelBuilder.Entity<PackageLicenseReport>()
                .HasKey(r => r.Key)
                .HasMany(r => r.Licenses)
                .WithMany(l => l.Reports)
                .Map(c => c.ToTable("PackageLicenseReportLicenses")
                           .MapLeftKey("ReportKey")
                           .MapRightKey("LicenseKey"));

            modelBuilder.Entity<PackageLicense>()
                .HasKey(l => l.Key);

            modelBuilder.Entity<User>()
                .HasKey(u => u.Key);

            modelBuilder.Entity<User>()
                .HasMany<EmailMessage>(u => u.Messages)
                .WithRequired(em => em.ToUser)
                .HasForeignKey(em => em.ToUserKey);

            modelBuilder.Entity<User>()
                .HasMany<Role>(u => u.Roles)
                .WithMany(r => r.Users)
                .Map(c => c.ToTable("UserRoles")
                           .MapLeftKey("UserKey")
                           .MapRightKey("RoleKey"));

            modelBuilder.Entity<Organization>()
                .ToTable("Organizations");

            modelBuilder.Entity<Membership>()
                .HasKey(m => new { m.OrganizationKey, m.MemberKey });

            modelBuilder.Entity<MembershipRequest>()
                .HasKey(m => new { m.OrganizationKey, m.NewMemberKey });

            modelBuilder.Entity<OrganizationMigrationRequest>()
                .HasKey(m => m.NewOrganizationKey);

            modelBuilder.Entity<User>()
                .HasMany(u => u.Organizations)
                .WithRequired(m => m.Member)
                .HasForeignKey(m => m.MemberKey)
                .WillCascadeOnDelete(true); // Membership will be deleted with the Member account.

            modelBuilder.Entity<User>()
                .HasMany(u => u.OrganizationRequests)
                .WithRequired(m => m.NewMember)
                .HasForeignKey(m => m.NewMemberKey)
                .WillCascadeOnDelete(false);

            modelBuilder.Entity<User>()
                .HasOptional(u => u.OrganizationMigrationRequest)
                .WithRequired(m => m.NewOrganization);

            modelBuilder.Entity<User>()
                .HasMany(u => u.OrganizationMigrationRequests)
                .WithRequired(m => m.AdminUser)
                .HasForeignKey(m => m.AdminUserKey)
                .WillCascadeOnDelete(true); // Migration request will be deleted with the Admin account.

            modelBuilder.Entity<Organization>()
                .HasMany(o => o.Members)
                .WithRequired(m => m.Organization)
                .HasForeignKey(m => m.OrganizationKey)
                .WillCascadeOnDelete(true); // Memberships will be deleted with the Organization account.

            modelBuilder.Entity<Organization>()
                .HasMany(o => o.MemberRequests)
                .WithRequired(m => m.Organization)
                .HasForeignKey(m => m.OrganizationKey)
                .WillCascadeOnDelete(false);

            modelBuilder.Entity<Role>()
                .HasKey(u => u.Key);

            modelBuilder.Entity<UserSecurityPolicy>()
                .HasRequired<User>(p => p.User)
                .WithMany(cr => cr.SecurityPolicies)
                .HasForeignKey(p => p.UserKey)
                .WillCascadeOnDelete(true);

            modelBuilder.Entity<ReservedNamespace>()
                .HasKey(p => p.Key);

            modelBuilder.Entity<ReservedNamespace>()
                .HasMany<PackageRegistration>(rn => rn.PackageRegistrations)
                .WithMany(pr => pr.ReservedNamespaces)
                .Map(prrn => prrn.ToTable("ReservedNamespaceRegistrations")
                                .MapLeftKey("ReservedNamespaceKey")
                                .MapRightKey("PackageRegistrationKey"));

            modelBuilder.Entity<ReservedNamespace>()
                .HasMany<User>(pr => pr.Owners)
                .WithMany(u => u.ReservedNamespaces)
                .Map(c => c.ToTable("ReservedNamespaceOwners")
                           .MapLeftKey("ReservedNamespaceKey")
                           .MapRightKey("UserKey"));

            modelBuilder.Entity<UserSecurityPolicy>()
                .HasKey(p => p.Key);

            modelBuilder.Entity<UserSecurityPolicy>()
                .Property(e => e.UserKey)
                .IsRequired()
                .HasColumnAnnotation(
                    IndexAnnotation.AnnotationName,
                    new IndexAnnotation(new[]
                    {
                        new IndexAttribute(UserSecurityPolicyUserKeyNameSubscriptionIndex, order: 0)
                        {
                            IsUnique = true
                        }
                    })
                );

            modelBuilder.Entity<UserSecurityPolicy>()
               .Property(e => e.Name)
               .HasMaxLength(256)
               .IsRequired()
               .HasColumnAnnotation(
                   IndexAnnotation.AnnotationName,
                   new IndexAnnotation(new[]
                   {
                        new IndexAttribute(UserSecurityPolicyUserKeyNameSubscriptionIndex, order: 1)
                        {
                            IsUnique = true
                        }
                   })
               );

            modelBuilder.Entity<UserSecurityPolicy>()
               .Property(e => e.Subscription)
               .HasMaxLength(256)
               .IsRequired()
               .HasColumnAnnotation(
                   IndexAnnotation.AnnotationName,
                   new IndexAnnotation(new[]
                   {
                        new IndexAttribute(UserSecurityPolicyUserKeyNameSubscriptionIndex, order: 2)
                        {
                            IsUnique = true
                        }
                   })
               );

            modelBuilder.Entity<EmailMessage>()
                .HasKey(em => em.Key);

            modelBuilder.Entity<EmailMessage>()
                .HasOptional<User>(em => em.FromUser)
                .WithMany()
                .HasForeignKey(em => em.FromUserKey);

            modelBuilder.Entity<PackageRegistration>()
                .HasKey(pr => pr.Key);

            modelBuilder.Entity<PackageRegistration>()
                .HasMany<Package>(pr => pr.Packages)
                .WithRequired(p => p.PackageRegistration)
                .HasForeignKey(p => p.PackageRegistrationKey);

            modelBuilder.Entity<PackageRegistration>()
                .HasMany<User>(pr => pr.Owners)
                .WithMany()
                .Map(c => c.ToTable("PackageRegistrationOwners")
                           .MapLeftKey("PackageRegistrationKey")
                           .MapRightKey("UserKey"));

            modelBuilder.Entity<PackageRegistration>()
                .HasMany(pr => pr.RequiredSigners)
                .WithMany()
                .Map(c => c.ToTable("PackageRegistrationRequiredSigners")
                           .MapLeftKey("PackageRegistrationKey")
                           .MapRightKey("UserKey"));

            modelBuilder.Entity<Package>()
                .HasKey(p => p.Key);

            modelBuilder.Entity<Package>()
                .HasMany<PackageAuthor>(p => p.Authors)
                .WithRequired(pa => pa.Package)
                .HasForeignKey(pa => pa.PackageKey);

            modelBuilder.Entity<Package>()
                .HasMany<PackageDependency>(p => p.Dependencies)
                .WithRequired(pd => pd.Package)
                .HasForeignKey(pd => pd.PackageKey);

            modelBuilder.Entity<Package>()
                .HasMany<PackageType>(p => p.PackageTypes)
                .WithRequired(pt => pt.Package)
                .HasForeignKey(pt => pt.PackageKey);

            modelBuilder.Entity<Package>()
                .HasOptional(p => p.Certificate);

            modelBuilder.Entity<PackageHistory>()
                .HasKey(pm => pm.Key);

            modelBuilder.Entity<PackageHistory>()
                .HasOptional(pm => pm.User)
                .WithMany()
                .HasForeignKey(pm => pm.UserKey)
                .WillCascadeOnDelete(false);

            modelBuilder.Entity<PackageHistory>()
                .HasRequired<Package>(pm => pm.Package)
                .WithMany(p => p.PackageHistories)
                .HasForeignKey(pm => pm.PackageKey)
                .WillCascadeOnDelete(true); // PackageHistories get deleted with their package.

            modelBuilder.Entity<PackageAuthor>()
                .HasKey(pa => pa.Key);

            modelBuilder.Entity<PackageDependency>()
                .HasKey(pd => pd.Key);

            modelBuilder.Entity<GallerySetting>()
                .HasKey(gs => gs.Key);

            modelBuilder.Entity<PackageOwnerRequest>()
                .HasKey(por => por.Key);

            modelBuilder.Entity<PackageFramework>()
                .HasKey(pf => pf.Key);

            modelBuilder.Entity<PackageDelete>()
                .HasKey(pd => pd.Key)
                .HasMany(pd => pd.Packages)
                    .WithOptional();

            modelBuilder.Entity<AccountDelete>()
                .HasKey(a => a.Key)
                .HasRequired(a => a.DeletedAccount);

            modelBuilder.Entity<AccountDelete>()
                .HasOptional(a => a.DeletedBy)
                .WithMany()
                .WillCascadeOnDelete(false);

            modelBuilder.Entity<Certificate>()
                .HasKey(c => c.Key);

            modelBuilder.Entity<Certificate>()
                .Property(c => c.Thumbprint)
                .HasMaxLength(256)
                .HasColumnType("varchar")
                .IsRequired()
                .HasColumnAnnotation(
                    IndexAnnotation.AnnotationName,
                    new IndexAnnotation(new[]
                    {
                        new IndexAttribute(CertificatesThumbprintIndex)
                        {
                            IsUnique = true,
                        }
                    }));

            modelBuilder.Entity<Certificate>()
                .Property(c => c.Sha1Thumbprint)
                .HasMaxLength(40)
                .HasColumnType("varchar")
                .IsRequired();

            modelBuilder.Entity<UserCertificate>()
                .HasKey(uc => uc.Key);

            modelBuilder.Entity<UserCertificate>()
                .Property(uc => uc.CertificateKey)
                .HasColumnAnnotation(
                    IndexAnnotation.AnnotationName,
                    new IndexAnnotation(new IndexAttribute("IX_UserCertificates_CertificateKeyUserKey", order: 0)
                    {
                        IsUnique = true,
                    }));

            modelBuilder.Entity<UserCertificate>()
                .Property(uc => uc.UserKey)
                .HasColumnAnnotation(
                    IndexAnnotation.AnnotationName,
                    new IndexAnnotation(new IndexAttribute("IX_UserCertificates_CertificateKeyUserKey", order: 1)
                    {
                        IsUnique = true,
                    }));

            modelBuilder.Entity<User>()
                .HasMany(u => u.UserCertificates)
                .WithRequired(uc => uc.User)
                .HasForeignKey(uc => uc.UserKey)
                .WillCascadeOnDelete(true); // Deleting a User entity will also delete related UserCertificate entities.

            modelBuilder.Entity<Certificate>()
                .HasMany(c => c.UserCertificates)
                .WithRequired(uc => uc.Certificate)
                .HasForeignKey(uc => uc.CertificateKey)
                .WillCascadeOnDelete(true); // Deleting a Certificate entity will also delete related UserCertificate entities.

            modelBuilder.Entity<DurableIdentityValue>()
                .HasKey(d => d.Key);

            modelBuilder.Entity<DurableIdentityValue>()
                .Property(d => d.Value)
                .HasMaxLength(256)
                .HasColumnType("varchar")
                .IsRequired()
                .HasColumnAnnotation(
                    IndexAnnotation.AnnotationName,
                    new IndexAnnotation(new[]
                    {
                        new IndexAttribute(DurableIdentityValuesValueIndex)
                        {
                            IsUnique = true,
                        }
                    }));

            modelBuilder.Entity<UserDurableIdentityValue>()
                .HasKey(ud => ud.Key);

            modelBuilder.Entity<UserDurableIdentityValue>()
                .Property(ud => ud.DurableIdentityValueKey)
                .HasColumnAnnotation(
                    IndexAnnotation.AnnotationName,
                    new IndexAnnotation(new IndexAttribute("IX_UserDurableIdentityValues_DurableIdentityValueKeyUserKey", order: 0)
                    {
                        IsUnique = true,
                    }));

            modelBuilder.Entity<UserDurableIdentityValue>()
                .Property(ud => ud.UserKey)
                .HasColumnAnnotation(
                    IndexAnnotation.AnnotationName,
                    new IndexAnnotation(new IndexAttribute("IX_UserDurableIdentityValues_DurableIdentityValueKeyUserKey", order: 1)
                    {
                        IsUnique = true,
                    }));

            modelBuilder.Entity<User>()
                .HasMany(u => u.UserDurableIdentityValues)
                .WithRequired(ud => ud.User)
                .HasForeignKey(ud => ud.UserKey)
                .WillCascadeOnDelete(true); // Deleting a User entity will also delete related UserDurableIdentityValue entities.

            modelBuilder.Entity<DurableIdentityValue>()
                .HasMany(d => d.UserDurableIdentityValues)
                .WithRequired(ud => ud.DurableIdentityValue)
                .HasForeignKey(ud => ud.DurableIdentityValueKey)
                .WillCascadeOnDelete(true); // Deleting a DurableIdentityValue entity will also delete related UserDurableIdentityValue entities.

            modelBuilder.Entity<DurableIdentityValue>()
                .HasMany(d => d.Certificates)
                .WithOptional(c => c.DurableIdentityValue)
                .HasForeignKey(c => c.DurableIdentityValueKey)
                .WillCascadeOnDelete(false);

            modelBuilder.Entity<Certificate>()
                .Property(pv => pv.Expiration)
                .IsOptional()
                .HasColumnType("datetime2");

            modelBuilder.Entity<SymbolPackage>()
                .HasKey(s => s.Key);

            modelBuilder.Entity<Package>()
                .HasMany(p => p.SymbolPackages)
                .WithRequired(s => s.Package)
                .HasForeignKey(p => p.PackageKey);

            modelBuilder.Entity<StagedPackage>()
                .HasKey(s => s.Key);

            modelBuilder.Entity<StagingBlobCleanup>()
                .HasKey(cleanup => cleanup.Key);

            modelBuilder.Entity<StagingBlobCleanup>()
                .Property(cleanup => cleanup.QueuedDate)
                .HasColumnType("datetime2");

            modelBuilder.Entity<StagedPackage>()
                .HasRequired(s => s.StagedPackageIdentity)
                .WithMany()
                .HasForeignKey(s => s.StagedPackageIdentityKey)
                .WillCascadeOnDelete(true);

            modelBuilder.Entity<StagedSymbolPackage>()
                .HasKey(s => s.Key);

            modelBuilder.Entity<StagedSymbolPackage>()
                .HasRequired(s => s.SymbolPackage)
                .WithMany()
                .HasForeignKey(s => s.SymbolPackageKey)
                .WillCascadeOnDelete(false);

            modelBuilder.Entity<StagedSymbolPackage>()
                .HasRequired(s => s.StagedPackageIdentity)
                .WithMany()
                .HasForeignKey(s => s.StagedPackageIdentityKey)
                .WillCascadeOnDelete(true);

            modelBuilder.Entity<StagedSymbolPackage>()
                .Property(s => s.RowVersion)
                .IsRowVersion();

            modelBuilder.Entity<StagedPackageIdentity>()
                .HasKey(i => i.Key);

            modelBuilder.Entity<StagedPackageIdentity>()
                .HasRequired(i => i.Package)
                .WithOptional()
                .WillCascadeOnDelete(true);

            modelBuilder.Entity<StagedPackageIdentity>()
                .HasRequired(i => i.Owner)
                .WithMany()
                .HasForeignKey(i => i.OwnerKey)
                .WillCascadeOnDelete(false);

            modelBuilder.Entity<StagedPackageIdentity>()
                .HasOptional(i => i.StagingGroup)
                .WithMany()
                .HasForeignKey(i => i.StagingGroupKey)
                .WillCascadeOnDelete(false);

            modelBuilder.Entity<StagedPackageIdentity>()
                .HasOptional(i => i.CurrentStagedPackage)
                .WithMany()
                .HasForeignKey(i => i.CurrentStagedPackageKey)
                .WillCascadeOnDelete(false);

            modelBuilder.Entity<StagedPackageIdentity>()
                .HasOptional(i => i.CurrentStagedSymbolPackage)
                .WithMany()
                .HasForeignKey(i => i.CurrentStagedSymbolPackageKey)
                .WillCascadeOnDelete(false);

            modelBuilder.Entity<StagingGroup>()
                .HasKey(g => g.Key);

            modelBuilder.Entity<StagingGroup>()
                .HasRequired(g => g.Owner)
                .WithMany()
                .HasForeignKey(g => g.OwnerKey)
                .WillCascadeOnDelete(false);

            modelBuilder.Entity<StagingGroup>()
                .Property(g => g.CreatedDate)
                .HasColumnType("datetime2");

            modelBuilder.Entity<StagingGroup>().Property(g => g.PromotionAcceptedAt).HasColumnType("datetime2");
            modelBuilder.Entity<StagedPackage>().Property(p => p.PromotionAcceptedAt).HasColumnType("datetime2");
            modelBuilder.Entity<StagedSymbolPackage>().Property(p => p.PromotionAcceptedAt).HasColumnType("datetime2");

            modelBuilder.Entity<StagingGroup>()
                .Property(g => g.ExpirationDate)
                .HasColumnType("datetime2");

            modelBuilder.Entity<StagedPackage>()
                .Property(p => p.ExpirationDate)
                .HasColumnType("datetime2");

            modelBuilder.Entity<StagedSymbolPackage>()
                .Property(p => p.ExpirationDate)
                .HasColumnType("datetime2");

            modelBuilder.Entity<StagingGroup>()
                .Property(g => g.WarnedExpirationDate)
                .HasColumnType("datetime2");

            modelBuilder.Entity<StagedPackage>()
                .Property(p => p.WarnedExpirationDate)
                .HasColumnType("datetime2");

            modelBuilder.Entity<StagedSymbolPackage>()
                .Property(p => p.WarnedExpirationDate)
                .HasColumnType("datetime2");

            modelBuilder.Entity<StagingGroup>()
                .Property(g => g.RowVersion)
                .IsRowVersion();

            modelBuilder.Entity<StagingGroup>()
                .Property(g => g.OwnerKey)
                .HasColumnAnnotation(
                    IndexAnnotation.AnnotationName,
                    new IndexAnnotation(new IndexAttribute("IX_StagingGroups_OwnerKey_Id", 0)
                    {
                        IsUnique = true
                    }));

            modelBuilder.Entity<StagingGroup>()
                .Property(g => g.Id)
                .HasColumnAnnotation(
                    IndexAnnotation.AnnotationName,
                    new IndexAnnotation(new IndexAttribute("IX_StagingGroups_OwnerKey_Id", 1)
                    {
                        IsUnique = true
                    }));

            modelBuilder.Entity<StagedPackage>()
                .Property(s => s.RowVersion)
                .IsRowVersion();

            modelBuilder.Entity<SymbolPackage>()
                .Property(s => s.RowVersion)
                .IsRowVersion();

            modelBuilder.Entity<PackageDeprecation>()
                .HasKey(d => d.Key);

            modelBuilder.Entity<Package>()
                .HasMany(p => p.Deprecations)
                .WithRequired(d => d.Package)
                .HasForeignKey(d => d.PackageKey)
                .WillCascadeOnDelete(true);

            modelBuilder.Entity<Package>()
                .HasMany(p => p.AlternativeOf)
                .WithOptional(d => d.AlternatePackage)
                .HasForeignKey(d => d.AlternatePackageKey)
                .WillCascadeOnDelete(false);

            modelBuilder.Entity<PackageRegistration>()
                .HasMany(p => p.AlternativeOf)
                .WithOptional(d => d.AlternatePackageRegistration)
                .HasForeignKey(d => d.AlternatePackageRegistrationKey)
                .WillCascadeOnDelete(false);

            modelBuilder.Entity<PackageDeprecation>()
                .HasOptional(d => d.DeprecatedByUser)
                .WithMany()
                .HasForeignKey(d => d.DeprecatedByUserKey)
                .WillCascadeOnDelete(false);

            modelBuilder.Entity<PackageDeprecation>()
                .Property(pd => pd.PackageKey)
                .HasColumnAnnotation(IndexAnnotation.AnnotationName, new IndexAnnotation(new IndexAttribute() { IsUnique = true }));

            modelBuilder.Entity<PackageDeprecation>()
                .Property(pd => pd.DeprecatedOn)
                .HasDatabaseGeneratedOption(DatabaseGeneratedOption.Computed);

            modelBuilder.Entity<PackageVulnerability>()
                .HasKey(v => v.Key)
                .HasMany(v => v.AffectedRanges)
                .WithRequired(pv => pv.Vulnerability)
                .HasForeignKey(pv => pv.VulnerabilityKey);

            modelBuilder.Entity<PackageVulnerability>()
                .HasIndex(v => v.GitHubDatabaseKey)
                .IsUnique();

            modelBuilder.Entity<PackageVulnerability>()
                .Property(pv => pv.AdvisoryUrl)
                .IsRequired();

            modelBuilder.Entity<VulnerablePackageVersionRange>()
                .HasKey(pv => pv.Key)
                .HasMany(pv => pv.Packages)
                .WithMany(p => p.VulnerablePackageRanges);

            modelBuilder.Entity<VulnerablePackageVersionRange>()
                .HasIndex(pv => pv.PackageId);

            modelBuilder.Entity<VulnerablePackageVersionRange>()
                .HasIndex(pv => new { pv.VulnerabilityKey, pv.PackageId, pv.PackageVersionRange })
                .IsUnique();

            modelBuilder.Entity<PackageRename>()
                .HasKey(r => r.Key)
                .HasIndex(r => r.TransferPopularity);

            modelBuilder.Entity<PackageRename>()
                .HasIndex(r => new { r.FromPackageRegistrationKey, r.ToPackageRegistrationKey})
                .IsUnique();

            modelBuilder.Entity<PackageRename>()
                .HasRequired(r => r.FromPackageRegistration)
                .WithMany(rg => rg.PackageRenames)
                .HasForeignKey(r => r.FromPackageRegistrationKey)
                .WillCascadeOnDelete(true);

            // Cascade deletion on the reference key "ToPackageRegistrationKey" will cause the multiple cascade path issue.
            // Package registration deletion will delete the related "PackageRename" entities whose "ToPackageRegistrationKey" refers it.
            modelBuilder.Entity<PackageRename>()
                .HasRequired(r => r.ToPackageRegistration)
                .WithMany()
                .HasForeignKey(r => r.ToPackageRegistrationKey)
                .WillCascadeOnDelete(false);

            modelBuilder.Entity<FederatedCredentialPolicy>()
                .HasKey(x => x.Key);

            modelBuilder.Entity<FederatedCredentialPolicy>()
                .Property(x => x.Created)
                .HasColumnType("datetime2");

            modelBuilder.Entity<FederatedCredentialPolicy>()
                .Property(x => x.LastMatched)
                .IsOptional()
                .HasColumnType("datetime2");

            modelBuilder.Entity<FederatedCredentialPolicy>()
                .HasRequired(x => x.CreatedBy)
                .WithMany()
                .HasForeignKey(x => x.CreatedByUserKey)
                .WillCascadeOnDelete(false); // users are only soft deleted today

            modelBuilder.Entity<FederatedCredentialPolicy>()
                .HasRequired(x => x.PackageOwner)
                .WithMany()
                .HasForeignKey(x => x.PackageOwnerUserKey)
                .WillCascadeOnDelete(false); // users are only soft deleted today

            modelBuilder.Entity<FederatedCredentialPolicy>()
                .HasMany(x => x.Credentials)
                .WithOptional(c => c.FederatedCredentialPolicy)
                .WillCascadeOnDelete(false); // deletion must be done explicitly to improve per-credential auditing

            modelBuilder.Entity<FederatedCredentialPolicy>()
                .HasMany(x => x.Scopes)
                .WithOptional()
                .HasForeignKey(s => s.FederatedCredentialPolicyKey)
                .WillCascadeOnDelete(true);

            modelBuilder.Entity<FederatedCredential>()
                .HasKey(x => x.Key);

            modelBuilder.Entity<FederatedCredential>()
                .Property(x => x.Created)
                .HasColumnType("datetime2");

            modelBuilder.Entity<FederatedCredential>()
                .Property(x => x.Expires)
                .IsOptional()
                .HasColumnType("datetime2");

            modelBuilder.Entity<FederatedCredential>()
                .HasIndex(x => x.Identity)
                .IsUnique();

            modelBuilder.Entity<FederatedCredential>()
                .HasIndex(x => x.FederatedCredentialPolicyKey);
        }

#pragma warning restore 618

        private class QueryHintScope : IDisposable
        {
            private readonly EntitiesContext _entitiesContext;

            public QueryHintScope(EntitiesContext entitiesContext, string queryHint)
            {
                _entitiesContext = entitiesContext ?? throw new ArgumentNullException(nameof(entitiesContext));
                _entitiesContext.QueryHint = queryHint;
            }

            public void Dispose()
            {
                _entitiesContext.QueryHint = null;
            }
        }
    }
}
