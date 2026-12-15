// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Threading.Tasks;
using NuGet.Services.Entities;
using NuGetGallery.Auditing;
using NuGetGallery.Security;

namespace NuGetGallery
{
    public class PackageOwnershipService : CorePackageService, IPackageOwnershipService
    {
        protected readonly IAuditingService _auditingService;
        protected readonly ITelemetryService _telemetryService;
        protected readonly ISecurityPolicySubscriptionService _securityPolicyService;
        protected readonly IEntitiesContext _entitiesContext;

        public PackageOwnershipService(
            IEntityRepository<PackageRegistration> packageRegistrationRepository,
            IEntityRepository<Package> packageRepository,
            IEntityRepository<Certificate> certificateRepository,
            IAuditingService auditingService,
            ITelemetryService telemetryService,
            ISecurityPolicySubscriptionService securityPolicyService,
            IEntitiesContext entitiesContext)
            : base(packageRepository, packageRegistrationRepository, certificateRepository)
        {
            _auditingService = auditingService ?? throw new ArgumentNullException(nameof(auditingService));
            _telemetryService = telemetryService ?? throw new ArgumentNullException(nameof(telemetryService));
            _securityPolicyService = securityPolicyService ?? throw new ArgumentNullException(nameof(securityPolicyService));
            _entitiesContext = entitiesContext ?? throw new ArgumentNullException(nameof(entitiesContext));
        }

        public IEnumerable<Package> FindPackagesByOwner(User user, bool includeUnlisted, bool includeVersions = false)
        {
            return GetPackagesForOwners(new[] { user.Key }, includeUnlisted, includeVersions);
        }

        /// <summary>
        /// Find packages by owner, including organization owners that the user belongs to.
        /// </summary>
        public IEnumerable<Package> FindPackagesByAnyMatchingOwner(
            User user,
            bool includeUnlisted,
            bool includeVersions = false)
        {
            var ownerKeys = user.Organizations.Select(org => org.OrganizationKey).ToList();
            ownerKeys.Insert(0, user.Key);

            return GetPackagesForOwners(ownerKeys, includeUnlisted, includeVersions);
        }

        /// <summary>
        /// Finds ordinary packages for account deletion, excluding never-published staging.
        /// </summary>
        public IEnumerable<Package> FindPackagesForAccountDeletion(User user)
        {
            if (user == null)
            {
                throw new ArgumentNullException(nameof(user));
            }

            var ownerKeys = user.Organizations.Select(membership => membership.OrganizationKey).ToList();
            ownerKeys.Insert(0, user.Key);
            return GetPackagesForOwners(ownerKeys, includeUnlisted: true, includeVersions: false, excludeUnpublished: true);
        }

        private IEnumerable<Package> GetPackagesForOwners(IEnumerable<int> ownerKeys, bool includeUnlisted, bool includeVersions, bool excludeUnpublished = false)
        {
            IQueryable<Package> packages = _packageRepository.GetAll()
                .Where(p => p.PackageRegistration.Owners.Any(o => ownerKeys.Contains(o.Key)));

            if (excludeUnpublished)
            {
                var identities = _entitiesContext.StagedPackageIdentities
                    .Include(identity => identity.Package)
                    .Include(identity => identity.CurrentStagedPackage)
                    .Where(identity => identity.Package.PackageRegistration.Owners.Any(owner => ownerKeys.Contains(owner.Key)))
                    .ToList();
                var unpublishedPackageKeys = identities.Where(StagingDeletionService.IsUnpublishedPackage).Select(identity => identity.Key).ToList();
                packages = packages.Where(package => package.PackageStatusKey != PackageStatus.Staged);
                if (unpublishedPackageKeys.Count > 0)
                {
                    packages = packages.Where(package => !unpublishedPackageKeys.Contains(package.Key));
                }
            }

            if (!includeUnlisted)
            {
                packages = packages.Where(p => p.Listed);
            }

            if (!includeVersions)
            {
                packages = GetLatestVersion(packages);
            }

            return packages
                .Include(p => p.PackageRegistration)
                .Include(p => p.PackageRegistration.Owners)
                .Include(p => p.PackageRegistration.RequiredSigners)
                .ToList();
        }

        protected static IQueryable<Package> GetLatestVersion(IQueryable<Package> packages)
        {
            // Do a best effort of retrieving the latest versions. Note that UpdateIsLatest has had concurrency issues
            // where sometimes packages no rows with IsLatest set. In this case, we'll just select the last inserted
            // row (descending [Key]) as opposed to reading all rows into memory and sorting on NuGetVersion.
            packages = packages
                .GroupBy(p => p.PackageRegistrationKey)
                .Select(g => g
                    // order booleans desc so that true (1) comes first
                    .OrderByDescending(p => p.IsLatestStableSemVer2)
                    .ThenByDescending(p => p.IsLatestStable)
                    .ThenByDescending(p => p.IsLatestSemVer2)
                    .ThenByDescending(p => p.IsLatest)
                    .ThenByDescending(p => p.Listed)
                    .ThenByDescending(p => p.Key)
                    .FirstOrDefault());
            return packages;
        }

        public IQueryable<PackageRegistration> FindPackageRegistrationsByOwner(User user)
        {
            return _packageRegistrationRepository.GetAll().Where(p => p.Owners.Any(o => o.Key == user.Key));
        }

        public async Task AddPackageOwnerAsync(PackageRegistration package, User newOwner, bool commitChanges = true)
        {
            package.Owners.Add(newOwner);

            if (commitChanges)
            {
                await _packageRepository.CommitChangesAsync();
            }

            if (_securityPolicyService.IsSubscribed(newOwner, AutomaticallyOverwriteRequiredSignerPolicy.PolicyName))
            {
                await SetRequiredSignerAsync(package, newOwner, commitChanges);
            }
        }

        public async Task RemovePackageOwnerAsync(PackageRegistration package, User user, bool commitChanges = true)
        {
            // To support the delete account scenario, the admin can delete the last owner of a package.
            package.Owners.Remove(user);

            if (commitChanges)
            {
                await _packageRepository.CommitChangesAsync();
            }
        }

        public bool WillPackageBeOrphanedIfOwnerRemoved(PackageRegistration packageRegistration, User ownerToRemove)
        {
            // If the registration has no packages, no packages will be orphaned if the owner is removed.
            if (!packageRegistration.Packages.Any())
            {
                return false;
            }

            var hasStagedVersions = packageRegistration.Packages.Any(package => package.PackageStatusKey == PackageStatus.Staged);
            var hasDeletedVersions = packageRegistration.Packages.Any(package => package.PackageStatusKey == PackageStatus.Deleted);
            if (hasStagedVersions || hasDeletedVersions)
            {
                var deletedOwnerKeys = new List<int> { ownerToRemove.Key };
                foreach (var membership in ownerToRemove.Organizations)
                {
                    var hasOtherMembers = membership.Organization.Members.Any(member => !member.Member.MatchesUser(ownerToRemove));
                    if (!hasOtherMembers)
                    {
                        deletedOwnerKeys.Add(membership.OrganizationKey);
                    }
                }

                var identities = _entitiesContext.StagedPackageIdentities
                    .Include(identity => identity.Package)
                    .Include(identity => identity.CurrentStagedPackage)
                    .Where(identity => identity.Package.PackageRegistrationKey == packageRegistration.Key)
                    .Where(identity => deletedOwnerKeys.Contains(identity.OwnerKey))
                    .ToList();
                var removedPackageKeys = new HashSet<int>(identities.Where(StagingDeletionService.IsUnpublishedPackage).Select(identity => identity.Key));
                if (packageRegistration.Packages.All(package => removedPackageKeys.Contains(package.Key)))
                {
                    return false;
                }
            }

            return WillPackageBeOrphanedIfOwnerRemovedHelper(packageRegistration.Owners, ownerToRemove);
        }

        private bool WillPackageBeOrphanedIfOwnerRemovedHelper(IEnumerable<User> owners, User ownerToRemove)
        {
            // Iterate through each owner, attempting to find a user that is not the owner we are removing.
            foreach (var owner in owners)
            {
                if (owner.MatchesUser(ownerToRemove))
                {
                    continue;
                }

                if (owner is Organization organization)
                {
                    // The package will still be orphaned if it is owned by an orphaned organization.
                    // Iterate through the organization owner's members to determine if it has any members that are not the member we are removing.
                    if (!WillPackageBeOrphanedIfOwnerRemovedHelper(
                        organization.Members.Select(m => m.Member),
                        ownerToRemove))
                    {
                        return false;
                    }
                }
                else
                {
                    // The package will not be orphaned because it is owned by a user that is not the owner we are removing.
                    return false;
                }
            }

            // The package will be orphaned because we did not find an owner that is not the owner we are removing.
            return true;
        }

        public virtual async Task UpdatePackageVerifiedStatusAsync(IReadOnlyCollection<PackageRegistration> packageRegistrationList, bool isVerified, bool commitChanges = true)
        {
            var packageRegistrationIdSet = new HashSet<string>(packageRegistrationList.Select(prl => prl.Id));
            var allPackageRegistrations = _packageRegistrationRepository.GetAll();
            var packageRegistrationsToUpdate = allPackageRegistrations
                .Where(pr => packageRegistrationIdSet.Contains(pr.Id))
                .ToList();

            if (packageRegistrationsToUpdate.Count > 0)
            {
                packageRegistrationsToUpdate
                    .ForEach(pru => pru.IsVerified = isVerified);

                if (commitChanges)
                {
                    await _packageRegistrationRepository.CommitChangesAsync();
                }
            }
        }

        /// <summary>
        /// Asynchronously sets the signer as the required signer on a single package registration owned by the signer.
        /// </summary>
        /// <param name="registration">A package registration.</param>
        /// <param name="signer">A signer or <c>null</c>.</param>
        /// <returns>A task that represents the asynchronous operation.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="registration" /> is <c>null</c>.</exception>
        public async Task SetRequiredSignerAsync(PackageRegistration registration, User signer, bool commitChanges = true)
        {
            if (registration == null)
            {
                throw new ArgumentNullException(nameof(registration));
            }

            var isCommitRequired = false;

            string previousRequiredSigner = null;
            string newRequiredSigner = null;

            if (signer == null)
            {
                var currentRequiredSigner = registration.RequiredSigners.FirstOrDefault();

                if (currentRequiredSigner != null)
                {
                    previousRequiredSigner = currentRequiredSigner.Username;

                    registration.RequiredSigners.Clear();

                    isCommitRequired = true;
                }
            }
            else if (!registration.RequiredSigners.Contains(signer))
            {
                previousRequiredSigner = registration.RequiredSigners.FirstOrDefault()?.Username;

                registration.RequiredSigners.Clear();

                isCommitRequired = true;

                registration.RequiredSigners.Add(signer);

                newRequiredSigner = signer.Username;
            }

            if (isCommitRequired)
            {
                if (commitChanges)
                {
                    await _packageRegistrationRepository.CommitChangesAsync();
                }

                var auditRecord = PackageRegistrationAuditRecord.CreateForSetRequiredSigner(
                    registration,
                    previousRequiredSigner,
                    newRequiredSigner);

                await _auditingService.SaveAuditRecordAsync(auditRecord);

                _telemetryService.TrackRequiredSignerSet(registration.Id);
            }
        }
    }
}
