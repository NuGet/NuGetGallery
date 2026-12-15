// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NuGet.Services.Entities;
using NuGetGallery.Auditing;

namespace NuGetGallery
{
    public class PackageUpdateService : PackageBatchUpdateService, IPackageUpdateService
    {
        private readonly ICorePackageService _packageService;
        private readonly ITelemetryService _telemetryService;
        private readonly IAuditingService _auditingService;

        public PackageUpdateService(
            ICorePackageService packageService,
            IEntitiesContext entitiesContext,
            ITelemetryService telemetryService,
            IAuditingService auditingService,
            IIndexingService indexingService)
            : base(entitiesContext, indexingService)
        {
            _packageService = packageService ?? throw new ArgumentNullException(nameof(packageService));
            _telemetryService = telemetryService ?? throw new ArgumentNullException(nameof(telemetryService));
            _auditingService = auditingService ?? throw new ArgumentNullException(nameof(auditingService));
        }

        public async Task UpdateListedInBulkAsync(IReadOnlyList<Package> packages, bool listed, string reason = null, string callerIdentity = null)
        {
            if (packages == null || !packages.Any())
            {
                throw new ArgumentException("At least one package must be provided.");
            }

            foreach (var package in packages)
            {
                if (package.PackageStatusKey == PackageStatus.Deleted)
                {
                    throw new ArgumentException("A deleted package cannot have its listed status changed.");
                }

                if (package.PackageStatusKey == PackageStatus.FailedValidation)
                {
                    throw new ArgumentException("A package that failed validation cannot have its listed status changed.");
                }
            }

            var registration = packages.First().PackageRegistration;
            if (packages.Select(p => p.PackageRegistrationKey).Distinct().Count() > 1)
            {
                throw new ArgumentException("All packages to change the listing status of must have the same ID.", nameof(packages));
            }

            using (new SuspendDbExecutionStrategy())
            using (var transaction = _entitiesContext.GetDatabase().BeginTransaction())
            {
                foreach (var package in packages)
                {
                    package.Listed = listed;
                }

                await _packageService.UpdateIsLatestAsync(registration, commitChanges: false);

                await _entitiesContext.SaveChangesAsync();

                await UpdatePackagesAsync(packages, updateIndex: true);

                transaction.Commit();

                _telemetryService.TrackPackagesUpdateListed(packages, listed);

                foreach (var package in packages)
                {
                    await _auditingService.SaveAuditRecordAsync(new PackageAuditRecord(
                        package,
                        listed ? AuditedPackageAction.List : AuditedPackageAction.Unlist,
                        reason,
                        callerIdentity));
                }
            }
        }

        public async Task MarkPackageListedAsync(Package package, bool commitChanges = true, bool updateIndex = true)
        {
            if (package == null)
            {
                throw new ArgumentNullException(nameof(package));
            }

            if (package.Listed)
            {
                return;
            }

            if (package.PackageStatusKey == PackageStatus.Deleted)
            {
                throw new InvalidOperationException("A deleted package should never be listed.");
            }

            if (package.PackageStatusKey == PackageStatus.FailedValidation)
            {
                throw new InvalidOperationException("A package that failed validation should never be listed.");
            }

            package.Listed = true;
            package.LastUpdated = DateTime.UtcNow;
            // NOTE: LastEdited will be overwritten by a trigger defined in the migration named "AddTriggerForPackagesLastEdited".
            package.LastEdited = DateTime.UtcNow;

            await _packageService.UpdateIsLatestAsync(package.PackageRegistration, commitChanges: false);

            await _auditingService.SaveAuditRecordAsync(new PackageAuditRecord(package, AuditedPackageAction.List));

            _telemetryService.TrackPackageListed(package);

            if (commitChanges)
            {
                await _entitiesContext.SaveChangesAsync();
            }

            if (updateIndex)
            {
                _indexingService.UpdatePackage(package);
            }
        }

        public async Task MarkPackageUnlistedAsync(Package package, bool commitChanges = true, bool updateIndex = true)
        {
            if (package == null)
            {
                throw new ArgumentNullException(nameof(package));
            }

            if (!package.Listed)
            {
                return;
            }

            package.Listed = false;
            package.LastUpdated = DateTime.UtcNow;
            // NOTE: LastEdited will be overwritten by a trigger defined in the migration named "AddTriggerForPackagesLastEdited".
            package.LastEdited = DateTime.UtcNow;

            if (package.IsLatest || package.IsLatestStable || package.IsLatestSemVer2 || package.IsLatestStableSemVer2)
            {
                await _packageService.UpdateIsLatestAsync(package.PackageRegistration, commitChanges: false);
            }

            await _auditingService.SaveAuditRecordAsync(new PackageAuditRecord(package, AuditedPackageAction.Unlist));

            _telemetryService.TrackPackageUnlisted(package);

            if (commitChanges)
            {
                await _entitiesContext.SaveChangesAsync();
            }

            if (updateIndex)
            {
                _indexingService.UpdatePackage(package);
            }
        }

    }
}