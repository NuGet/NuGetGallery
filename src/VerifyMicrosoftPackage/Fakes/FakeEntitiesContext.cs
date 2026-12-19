// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System;
using NuGet.Services.Entities;
using NuGetGallery;
using System.Data.Entity;
using System.Threading.Tasks;

namespace NuGet.VerifyMicrosoftPackage.Fakes
{
    class FakeEntitiesContext : IEntitiesContext
    {
        public DbSet<Certificate> Certificates { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
        public DbSet<PackageDeprecation> Deprecations { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
        public DbSet<PackageRegistration> PackageRegistrations { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
        public DbSet<PackageDependency> PackageDependencies { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
        public DbSet<PackageFramework> PackageFrameworks { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
        public DbSet<Credential> Credentials { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
        public DbSet<Scope> Scopes { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
        public DbSet<User> Users { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
        public DbSet<UserSecurityPolicy> UserSecurityPolicies { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
        public DbSet<ReservedNamespace> ReservedNamespaces { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
        public DbSet<UserCertificate> UserCertificates { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
        public DbSet<DurableIdentityValue> DurableIdentityValues { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
        public DbSet<UserDurableIdentityValue> UserDurableIdentityValues { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
        public DbSet<SymbolPackage> SymbolPackages { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
        public DbSet<PackageVulnerability> Vulnerabilities { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
        public DbSet<VulnerablePackageVersionRange> VulnerableRanges { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
        public DbSet<Package> Packages { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
        public DbSet<StagedPackage> StagedPackages { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
        public DbSet<StagedSymbolPackage> StagedSymbolPackages { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
        public DbSet<StagedPackageIdentity> StagedPackageIdentities { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
        public DbSet<StagingGroup> StagingGroups { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
        public DbSet<PackageRename> PackageRenames { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }

        public string QueryHint => throw new NotImplementedException();

        public bool HasChanges => throw new NotImplementedException();

        public void DeleteOnCommit<T>(T entity) where T : class
        {
            throw new NotImplementedException();
        }

        public void Dispose()
        {
            throw new NotImplementedException();
        }

        public IDatabase GetDatabase()
        {
            throw new NotImplementedException();
        }

        public Task<int> SaveChangesAsync()
        {
            throw new NotImplementedException();
        }

        public DbSet<T> Set<T>() where T : class
        {
            throw new NotImplementedException();
        }

        public void SetCommandTimeout(int? seconds)
        {
            throw new NotImplementedException();
        }

        public IDisposable WithQueryHint(string queryHint)
        {
            throw new NotImplementedException();
        }
    }
}
