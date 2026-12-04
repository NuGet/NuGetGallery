// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Data.Entity;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NuGet.Frameworks;
using NuGet.Packaging;
using NuGet.Packaging.Core;
using NuGet.Services.Entities;
using NuGet.Versioning;
using NuGetGallery.Auditing;
using NuGetGallery.Helpers;
using NuGetGallery.Packaging;
using NuGetGallery.Security;
using NuGetGallery.Services.Helpers;
using PackageType = NuGet.Services.Entities.PackageType;

namespace NuGetGallery
{
    public class PackageService : CorePackageService, IPackageService
    {
        private const string MarkdownFileExtension = ".md";

        private readonly IAuditingService _auditingService;
        private readonly ITelemetryService _telemetryService;
        private readonly ISecurityPolicySubscriptionService _securityPolicyService;
        private readonly IEntitiesContext _entitiesContext;
        private readonly IContentObjectService _contentObjectService;
        private readonly IFeatureFlagService _featureFlagService;
        private const int packagesDisplayed = 5;

        public PackageService(
            IEntityRepository<PackageRegistration> packageRegistrationRepository,
            IEntityRepository<Package> packageRepository,
            IEntityRepository<Certificate> certificateRepository,
            IAuditingService auditingService,
            ITelemetryService telemetryService,
            ISecurityPolicySubscriptionService securityPolicyService,
            IEntitiesContext entitiesContext,
            IContentObjectService contentObjectService,
            IFeatureFlagService featureFlagService)
            : base(packageRepository, packageRegistrationRepository, certificateRepository)
        {
            _auditingService = auditingService ?? throw new ArgumentNullException(nameof(auditingService));
            _telemetryService = telemetryService ?? throw new ArgumentNullException(nameof(telemetryService));
            _securityPolicyService = securityPolicyService ?? throw new ArgumentNullException(nameof(securityPolicyService));
            _entitiesContext = entitiesContext ?? throw new ArgumentNullException(nameof(entitiesContext));
            _contentObjectService = contentObjectService ?? throw new ArgumentNullException(nameof(contentObjectService));
            _featureFlagService = featureFlagService ?? throw new ArgumentNullException(nameof(featureFlagService));
        }

        /// <summary>
        /// When no exceptions thrown, this method ensures the package metadata is valid.
        /// </summary>
        /// <param name="packageArchiveReader">
        /// The <see cref="PackageArchiveReader"/> instance providing the package metadata.
        /// </param>
        /// <exception cref="InvalidPackageException">
        /// This exception will be thrown when a package metadata property violates a data validation constraint.
        /// </exception>
        public async Task EnsureValid(PackageArchiveReader packageArchiveReader)
        {
            try
            {
                var packageMetadata = PackageMetadata.FromNuspecReader(
                    packageArchiveReader.GetNuspecReader(),
                    strict: true);

                if (packageMetadata.IsSymbolsPackage())
                {
                    throw new InvalidPackageException(ServicesStrings.UploadPackage_SymbolsPackageNotAllowed);
                }

                PackageHelper.ValidateNuGetPackageMetadata(packageMetadata);

                var supportedFrameworks = GetSupportedFrameworks(packageArchiveReader).Select(fn => fn.ToShortNameOrNull()).ToArray();
                if (!supportedFrameworks.AnySafe(sf => sf == null))
                {
                    ValidateSupportedFrameworks(supportedFrameworks);
                }

                // This will throw if the package contains an entry which will extract outside of the target extraction directory
                await packageArchiveReader.ValidatePackageEntriesAsync(CancellationToken.None);
            }
            catch (Exception exception) when (exception is EntityException || exception is PackagingException)
            {
                // Wrap the exception for consistency of this API.
                throw new InvalidPackageException(exception.Message, exception);
            }
        }

        /// <summary>
        /// Validates and creates a <see cref="Package"/> entity from a NuGet package archive.
        /// </summary>
        /// <param name="nugetPackage">A <see cref="PackageArchiveReader"/> instance from which package metadata can be read.</param>
        /// <param name="packageStreamMetadata">The <see cref="PackageStreamMetadata"/> instance providing metadata about the package stream.</param>
        /// <param name="owner">The <see cref="User"/> creating the package.</param>
        /// <param name="commitChanges"><c>True</c> to commit the changes to the data store and notify the indexing service; otherwise <c>false</c>.</param>
        /// <returns>Returns the created <see cref="Package"/> entity.</returns>
        /// <exception cref="InvalidPackageException">
        /// This exception will be thrown when a package metadata property violates a data validation constraint.
        /// </exception>
        public async Task<Package> CreatePackageAsync(PackageArchiveReader nugetPackage, PackageStreamMetadata packageStreamMetadata, User owner, User currentUser, bool isVerified)
        {
            PackageMetadata packageMetadata;
            PackageRegistration packageRegistration;

            try
            {
                packageMetadata = PackageMetadata.FromNuspecReader(
                    nugetPackage.GetNuspecReader(),
                    strict: true);

                PackageHelper.ValidateNuGetPackageMetadata(packageMetadata);

                packageRegistration = CreateOrGetPackageRegistration(owner, packageMetadata, isVerified);
            }
            catch (Exception exception) when (exception is EntityException || exception is PackagingException)
            {
                // Wrap the exception for consistency of this API.
                throw new InvalidPackageException(exception.Message, exception);
            }

            var package = CreatePackageFromNuGetPackage(packageRegistration, nugetPackage, packageMetadata, packageStreamMetadata, currentUser);
            packageRegistration.Packages.Add(package);
            await UpdateIsLatestAsync(packageRegistration, commitChanges: false);

            return package;
        }

        public IQueryable<PackageRegistration> GetAllPackageRegistrations()
        {
            return _packageRegistrationRepository.GetAll();
        }

        public override PackageRegistration FindPackageRegistrationById(string packageId)
        {
            if (packageId == null)
            {
                throw new ArgumentNullException(nameof(packageId));
            }

            return _packageRegistrationRepository.GetAll()
                .Include(pr => pr.Owners)
                .SingleOrDefault(pr => pr.Id == packageId);
        }

        public virtual IReadOnlyCollection<Package> FindPackagesById(
            string id,
            PackageDeprecationFieldsToInclude deprecationFields = PackageDeprecationFieldsToInclude.None)
        {
            return GetPackagesByIdQueryable(id, deprecationFields).ToList();
        }

        public PackageDependents GetPackageDependents(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new ArgumentNullException(nameof(id));
            }

            PackageDependents result = new PackageDependents();

            // We use OPTIMIZE FOR UNKNOWN by default here because there are distinct 2-3 query plans that may be
            // selected via SQL Server parameter sniffing. Because SQL Server caches query plans, this means that the
            // first parameter plus query combination that SQL sees defines which query plan is selected and cached for
            // all subsequent parameter values of the same query. This could result in a non-optimal query plan getting
            // cached depending on what package ID is viewed first. Using OPTIMIZE FOR UNKNOWN causes a predictable
            // query plan to be cached.
            // 
            // For example, the query plan for Newtonsoft.Json is very good for that specific parameter value since
            // there are so many package dependents but the same query plan takes a very long time for packages with few
            // or no dependents. The query plan for "UNKNOWN" (that is a package ID with unknown SQL Server statistic)
            // behaves somewhat poorly for Newtonsoft.Json (2-5 seconds) but very well for the vast majority of
            // packages. Because we have in-memory caching above this layer, OPTIMIZE FOR UNKNOWN is acceptable other
            // unconfigured cases similar to Newtonsoft.Json because the extra cost of the non-optimal query plan is
            // amortized over many, many page views. For the long tail packages, in-memory caching is less effective
            // (low page views) so an optimal query should be selected for this category.
            //
            // For the cases where RECOMPILE is known to perform the best, the package ID can be added to the query hint
            // configuration JSON file from the content object service. This should only be done when the following
            // things are true:
            //
            //   1. The overhead of SQL Server recompile is worth it. We have seen the overhead to be 5-50ms.
            //   2. SQL Server has up to date statistics which will lead to the proper query plan being selected.
            //   3. SQL Server actually picks the proper query plan. We have observed cases where this does not happen
            //      even with up-to-date statistics.
            //
            var useRecompile = _contentObjectService.QueryHintConfiguration.ShouldUseRecompileForPackageDependents(id);
            using (_entitiesContext.WithQueryHint(useRecompile ? "RECOMPILE" : "OPTIMIZE FOR UNKNOWN"))
            {
                result.TopPackages = GetListOfDependents(id);
                result.TotalPackageCount = GetDependentCount(id);
            }

            return result;
        }

        private IReadOnlyCollection<PackageDependent> GetListOfDependents(string id)
        {
            var listPackages = (from pd in _entitiesContext.PackageDependencies
                                join p in _entitiesContext.Packages on pd.PackageKey equals p.Key
                                join pr in _entitiesContext.PackageRegistrations on p.PackageRegistrationKey equals pr.Key
                                where p.IsLatestSemVer2 && pd.Id == id
                                group 1 by new { pr.Id, pr.DownloadCount, pr.IsVerified, p.Description } into ng
                                orderby ng.Key.DownloadCount descending
                                select new PackageDependent { Id = ng.Key.Id, DownloadCount = ng.Key.DownloadCount, IsVerified = ng.Key.IsVerified, Description = ng.Key.Description }
                                ).Take(packagesDisplayed).ToList();

            return listPackages;
        }

        private int GetDependentCount(string id)
        {
            var totalCount = (from pd in _entitiesContext.PackageDependencies
                              join p in _entitiesContext.Packages on pd.PackageKey equals p.Key
                              where pd.Id == id && p.IsLatestSemVer2
                              group 1 by p.PackageRegistrationKey
                              ).Count();

            return totalCount;
        }

        public virtual IReadOnlyCollection<Package> FindPackagesById(
            string id,
            bool includePackageRegistration)
        {
            if (id == null)
            {
                throw new ArgumentNullException(nameof(id));
            }

            var packages = GetPackagesByIdQueryable(
                id,
                includeLicenseReports: false,
                includePackageRegistration: includePackageRegistration,
                includeUser: false,
                includeSymbolPackages: false,
                includeDeprecations: false,
                includeDeprecationRelationships: false,
                includeSupportedFrameworks: false);

            return packages.ToList();
        }

        public IReadOnlyCollection<Package> FindPackagesById(
            string id,
            bool includePackageRegistration,
            bool includeDeprecations,
            bool includeSupportedFrameworks)
        {
            if (id == null)
            {
                throw new ArgumentNullException(nameof(id));
            }

            var deletedStagingPackageKeys = GetDeletedStagingPackages().Select(identity => identity.Key);
            var packages = GetPackagesByIdQueryable(
                id,
                includeLicenseReports: false,
                includePackageRegistration: includePackageRegistration,
                includeUser: false,
                includeSymbolPackages: false,
                includeDeprecations: includeDeprecations,
                includeDeprecationRelationships: false,
                includeSupportedFrameworks: includeSupportedFrameworks)
                .Where(package => !deletedStagingPackageKeys.Contains(package.Key));

            return packages.ToList();
        }

        public bool IsDeletedStagingPackage(string id, string version)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new ArgumentNullException(nameof(id));
            }

            if (string.IsNullOrWhiteSpace(version))
            {
                throw new ArgumentException(nameof(version));
            }

            var normalizedVersion = NuGetVersionFormatter.Normalize(version);
            return GetDeletedStagingPackages().Any(identity => identity.Package.PackageRegistration.Id == id && identity.Package.NormalizedVersion == normalizedVersion);
        }

        private IQueryable<StagedPackageIdentity> GetDeletedStagingPackages()
        {
            return _entitiesContext.StagedPackageIdentities
                .Where(identity => identity.Package.PackageStatusKey == PackageStatus.Deleted)
                .Where(identity => identity.CurrentStagedPackage != null && identity.CurrentStagedPackage.Status == StagedPackageStatus.Deleted);
        }

        public LatestPackageVersionsResult FindLatestVersionsById(
            string id,
            string includeVersion,
            bool includePackageRegistration,
            bool includeDeprecations,
            bool includeSupportedFrameworks,
            int maxCount)
        {
            if (id == null)
            {
                throw new ArgumentNullException(nameof(id));
            }

            if (maxCount < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(maxCount), "Max count must be greater than 0.");
            }

            var deletedStagingPackageKeys = GetDeletedStagingPackages().Select(identity => identity.Key);
            var packages = GetPackagesByIdQueryable(
                id,
                includeLicenseReports: false,
                includePackageRegistration: includePackageRegistration,
                includeUser: false,
                includeSymbolPackages: false,
                includeDeprecations: includeDeprecations,
                includeDeprecationRelationships: false,
                includeSupportedFrameworks: includeSupportedFrameworks)
                .Where(package => !deletedStagingPackageKeys.Contains(package.Key))
                .OrderByDescending(p => p.Key)
                .Take(maxCount + 1)
                .ToList();

            var moreAvailable = packages.Count > maxCount;

            var hasLatestSemVer2 = packages.Any(p => p.IsLatestSemVer2);
            var hasLatestStableSemVer2 = packages.Any(p => p.IsLatestStableSemVer2);
            if (moreAvailable && (!hasLatestSemVer2 || !hasLatestStableSemVer2))
            {
                var latestSemVer2Packages = GetPackagesByIdQueryable(
                    id,
                    includeLicenseReports: false,
                    includePackageRegistration: includePackageRegistration,
                    includeUser: false,
                    includeSymbolPackages: false,
                    includeDeprecations: includeDeprecations,
                    includeDeprecationRelationships: false,
                    includeSupportedFrameworks: includeSupportedFrameworks)
                    .Where(package => !deletedStagingPackageKeys.Contains(package.Key))
                    .Where(p => p.IsLatestSemVer2 || p.IsLatestStableSemVer2)
                    .ToList();

                var latestSemVer2PackageKeys = latestSemVer2Packages.Select(lsp => lsp.Key).ToList();
                packages.RemoveAll(p => latestSemVer2PackageKeys.Contains(p.Key));
                packages.InsertRange(0, latestSemVer2Packages);

                packages = packages.Take(maxCount + 1).ToList();

                _telemetryService.TrackGetLatestSemVer2PackageVersions(id, latestSemVer2Packages);
            }

            moreAvailable = packages.Count > maxCount;
            if (moreAvailable)
            {
                // if we have list longer than requested, trim it, making sure we don't trim includeVersion if it happens to be last
                var removeAt = packages.Count - 1;
                if (!string.IsNullOrWhiteSpace(includeVersion) && string.Equals(packages[removeAt].NormalizedVersion, includeVersion, StringComparison.OrdinalIgnoreCase))
                {
                    --removeAt;
                }
                packages.RemoveAt(removeAt);
            }

            if (!string.IsNullOrWhiteSpace(includeVersion) && !packages.Any(p => string.Equals(p.NormalizedVersion, includeVersion, StringComparison.OrdinalIgnoreCase)))
            {
                var requiredPackage = GetPackagesByIdQueryable(
                    id,
                    includeLicenseReports: false,
                    includePackageRegistration: includePackageRegistration,
                    includeUser: false,
                    includeSymbolPackages: false,
                    includeDeprecations: includeDeprecations,
                    includeDeprecationRelationships: false,
                    includeSupportedFrameworks: includeSupportedFrameworks)
                    .Where(package => !deletedStagingPackageKeys.Contains(package.Key))
                    .Where(p => p.NormalizedVersion == includeVersion) // string comparisons on DB side are case-insensitive due to collation used
                    .SingleOrDefault();

                if (requiredPackage is not null)
                {
                    if (packages.Count >= maxCount)
                    {
                        packages.RemoveAt(packages.Count - 1);
                    }
                    packages.Add(requiredPackage);
                }
            }

            return new LatestPackageVersionsResult { Packages = packages, HasMoreResults = moreAvailable };
        }

        public virtual Package FindPackageByIdAndVersion(
            string id,
            string version,
            int? semVerLevelKey = null,
            bool allowPrerelease = true)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new ArgumentNullException(nameof(id));
            }

            Package package = null;
            if (!string.IsNullOrEmpty(version))
            {
                package = FindPackageByIdAndVersionStrict(id, version);
            }

            // Package version not found: fallback to latest version.
            if (package == null)
            {
                // Optimization: Every time we look at a package we almost always want to see
                // all the other packages with the same ID via the PackageRegistration property.
                // This resulted in a gnarly query.
                // Instead, we can always query for all packages with the ID.
                IEnumerable<Package> packagesQuery = GetPackagesByIdQueryable(id);

                if (string.IsNullOrEmpty(version) && !allowPrerelease)
                {
                    // If there's a specific version given, don't bother filtering by prerelease. 
                    // You could be asking for a prerelease package.
                    packagesQuery = packagesQuery.Where(p => !p.IsPrerelease);
                }

                var packageVersions = packagesQuery.ToList();

                package = FilterLatestPackageHelper(packageVersions, semVerLevelKey, allowPrerelease);
            }

            return package;
        }

        public virtual Package FilterExactPackage(
            IReadOnlyCollection<Package> packages,
            string version)
        {
            var normalizedVersion = NuGetVersionFormatter.Normalize(version);
            return packages.SingleOrDefault(p => string.Equals(
                p.NormalizedVersion,
                normalizedVersion,
                StringComparison.OrdinalIgnoreCase));
        }

        public virtual Package FilterLatestPackage(
            IReadOnlyCollection<Package> packages,
            int? semVerLevelKey = SemVerLevelKey.SemVer2,
            bool allowPrerelease = true)
        {
            return FilterLatestPackageHelper(
                // Filter out prereleases in the list if prereleases are not allowed.
                packages?.Where(p => allowPrerelease || !p.IsPrerelease).ToList(),
                semVerLevelKey,
                allowPrerelease);
        }

        /// <inheritdoc />
        public Package FilterLatestPackageBySuffix(IReadOnlyCollection<Package> packages, string version, bool prerelease)
        {
            IEnumerable<Package> GetSortedFiltered(IEnumerable<Package> localPackages, bool applyPrereleaseFilter = true)
            {
                var semvered = localPackages
                    .Select(package => new {package, semVer= NuGetVersion.Parse(package.NormalizedVersion)})
                    .ToList();

                return semvered
                    .Where(d => d.semVer.IsPrerelease == prerelease || !applyPrereleaseFilter)
                    .OrderByDescending(d => d.semVer)
                    .Select(d => d.package)
                    .ToList();
            }

            Package GetPrereleaseByVersion()
            {
                if (string.IsNullOrEmpty(version))
                {
                    return GetSortedFiltered(packages)
                        .FirstOrDefault();
                }
                else
                {
                    return GetSortedFiltered(packages.Where(package => package.NormalizedVersion.IndexOf(version, StringComparison.InvariantCultureIgnoreCase) >= 0))
                        .FirstOrDefault();
                }
            }

            Package GetLatestPrerelease()
            {
                return GetSortedFiltered(packages)
                    .FirstOrDefault();
            }

            Package GetLatestStable()
            {
                return GetSortedFiltered(packages, false)
                    .FirstOrDefault();
            }

            return GetPrereleaseByVersion() ?? GetLatestPrerelease() ?? GetLatestStable();
        }

        private static Package FilterLatestPackageHelper(
            IReadOnlyCollection<Package> packages,
            int? semVerLevelKey,
            bool allowPrerelease)
        {
            if (packages == null)
            {
                throw new ArgumentNullException(nameof(packages));
            }

            Package package = null;

            // Fallback behavior: collect the latest version.
            // Check SemVer-level and allow-prerelease constraints.
            if (semVerLevelKey == SemVerLevelKey.SemVer2)
            {
                package = packages.FirstOrDefault(p => p.IsLatestStableSemVer2);

                if (package == null && allowPrerelease)
                {
                    package = packages.FirstOrDefault(p => p.IsLatestSemVer2);
                }
            }

            // Fallback behavior: collect the latest version.
            // If SemVer-level is not defined, 
            // or SemVer-level = 2.0.0 and no package was marked as SemVer2-latest,
            // then check for packages marked as non-SemVer2 latest.
            if (semVerLevelKey == SemVerLevelKey.Unknown
                || (semVerLevelKey == SemVerLevelKey.SemVer2 && package == null))
            {
                package = packages.FirstOrDefault(p => p.IsLatestStable);

                if (package == null && allowPrerelease)
                {
                    package = packages.FirstOrDefault(p => p.IsLatest);
                }
            }

            // If we couldn't find a package marked as latest, then return the most recent one.
            // Prereleases were already filtered out if appropriate.
            // Uses normalized package version for semantic ordering.
            if (package == null)
            {
                package = packages
                    .OrderByDescending(p => {
                        _ = NuGetVersion.TryParse(NuGetVersionFormatter.GetNormalizedPackageVersion(p), out var v);
                        return v;
                    })
                        .ThenByDescending(p => p.Key)
                    .FirstOrDefault();
            }

            return package;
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

        public (IReadOnlyCollection<Package> Packages, long TotalDownloadCount, int PackageCount) FindPackagesByProfile(
            User user,
            int page,
            int pageSize)
        {
            if (user == null)
            {
                throw new ArgumentNullException(nameof(user));
            }

            IQueryable<Package> packages = _packageRepository.GetAll()
                .Where(p => p.PackageRegistration.Owners.Any(o => o.Key == user.Key));

            var packageSummary = packages
                .Where(p => p.IsLatestSemVer2)
                .Include(p => p.PackageRegistration)
                .GroupBy(r => 1)
                .Select(g => new
                {
                    PackageCount = g.Sum(x => 1),
                    DownloadCount = g.Sum(x => x.PackageRegistration.DownloadCount)
                })
                .FirstOrDefault();

            var packageCount = packageSummary != null ? packageSummary.PackageCount : 0;
            var downloadCount = packageSummary != null ? packageSummary.DownloadCount : 0;

            if (!_featureFlagService.IsProfileLoadOptimizationV2Enabled())
            {
                packages = packages
                    .Where(p => p.Listed
                        && p.PackageStatusKey == PackageStatus.Available);

                packages = GetLatestVersion(packages);
            }
            else
            {
                packages = packages.Where(p => p.IsLatestSemVer2);
            }

            packages = packages
                .OrderByDescending(p => p.PackageRegistration.DownloadCount)
                .ThenBy(p => p.PackageRegistration.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Include(p => p.PackageRegistration.Owners);

            if (!_featureFlagService.IsProfileLoadOptimizationV2Enabled())
            {
                packages = packages
                    .Include(p => p.PackageRegistration.RequiredSigners);
            }

            return (packages.ToList(), downloadCount, packageCount);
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

        private static IQueryable<Package> GetLatestVersion(IQueryable<Package> packages)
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

        public IEnumerable<Package> FindDependentPackages(Package package)
        {
            // Grab all candidates
            var candidateDependents = (from p in _packageRepository.GetAll()
                                       from d in p.Dependencies
                                       where d.Id == package.PackageRegistration.Id
                                       select d).Include(pk => pk.Package.PackageRegistration).ToList();
            // Now filter by version range.
            var packageVersion = new NuGetVersion(package.Version);
            var dependents = from d in candidateDependents
                             where VersionRange.Parse(d.VersionSpec).Satisfies(packageVersion)
                             select d;

            return dependents.Select(d => d.Package);
        }

        public async Task PublishPackageAsync(string id, string version, bool commitChanges = true)
        {
            var package = FindPackageByIdAndVersionStrict(id, version);

            if (package == null)
            {
                throw new EntityException(ServicesStrings.PackageWithIdAndVersionNotFound, id, version);
            }

            await PublishPackageAsync(package, commitChanges);
        }

        public async Task PublishPackageAsync(Package package, bool commitChanges = true)
        {
            if (package == null)
            {
                throw new ArgumentNullException(nameof(package));
            }

            package.Published = DateTime.UtcNow;
            package.Listed = true;

            await UpdateIsLatestAsync(package.PackageRegistration, commitChanges: false);

            if (commitChanges)
            {
                await _packageRepository.CommitChangesAsync();
            }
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

        private PackageRegistration CreateOrGetPackageRegistration(User owner, PackageMetadata packageMetadata, bool isVerified)
        {
            var packageRegistration = FindPackageRegistrationById(packageMetadata.Id);

            if (packageRegistration == null)
            {

                packageRegistration = new PackageRegistration
                {
                    Id = packageMetadata.Id,
                    IsVerified = isVerified
                };

                packageRegistration.Owners.Add(owner);

                _packageRegistrationRepository.InsertOnCommit(packageRegistration);
            }

            return packageRegistration;
        }

        private Package CreatePackageFromNuGetPackage(PackageRegistration packageRegistration, PackageArchiveReader nugetPackage, PackageMetadata packageMetadata, PackageStreamMetadata packageStreamMetadata, User user)
        {
            var package = packageRegistration.Packages.SingleOrDefault(pv => pv.Version == packageMetadata.Version.OriginalVersion);

            if (package != null)
            {
                throw new PackageAlreadyExistsException(
                    string.Format(ServicesStrings.PackageExistsAndCannotBeModified, packageRegistration.Id, package.Version));
            }

            package = new Package();
            package.PackageRegistration = packageRegistration;

            package = EnrichPackageFromNuGetPackage(package, nugetPackage, packageMetadata, packageStreamMetadata, user);

            return package;
        }

        public virtual Package EnrichPackageFromNuGetPackage(
            Package package,
            PackageArchiveReader packageArchive,
            PackageMetadata packageMetadata,
            PackageStreamMetadata packageStreamMetadata,
            User user)
        {
            package.Id = packageMetadata.Id;

            // Version must always be the exact string from the nuspec, which OriginalVersion will return to us.
            // However, we do also store a normalized copy for looking up later.
            package.Version = packageMetadata.Version.OriginalVersion;
            package.NormalizedVersion = packageMetadata.Version.ToNormalizedString();

            package.Description = packageMetadata.Description;
            package.ReleaseNotes = packageMetadata.ReleaseNotes;
            package.HashAlgorithm = packageStreamMetadata.HashAlgorithm;
            package.Hash = packageStreamMetadata.Hash;
            package.PackageFileSize = packageStreamMetadata.Size;
            package.Language = packageMetadata.Language;
            package.Copyright = packageMetadata.Copyright;
            package.FlattenedAuthors = packageMetadata.Authors.Flatten();
            package.IsPrerelease = packageMetadata.Version.IsPrerelease;
            package.Listed = true;
            package.RequiresLicenseAcceptance = packageMetadata.RequireLicenseAcceptance;
            package.DevelopmentDependency = packageMetadata.DevelopmentDependency;
            package.Summary = packageMetadata.Summary;
            package.Tags = PackageHelper.ParseTags(packageMetadata.Tags);
            package.Title = packageMetadata.Title;
            package.User = user;

            package.IconUrl = packageMetadata.IconUrl.ToEncodedUrlStringOrNull();
            package.LicenseUrl = packageMetadata.LicenseUrl.ToEncodedUrlStringOrNull();
            package.ProjectUrl = packageMetadata.ProjectUrl.ToEncodedUrlStringOrNull();
            package.RepositoryUrl = packageMetadata.RepositoryUrl.ToEncodedUrlStringOrNull();
            package.RepositoryType = packageMetadata.RepositoryType;
            package.MinClientVersion = packageMetadata.MinClientVersion.ToStringOrNull();

#pragma warning disable 618 // TODO: remove Package.Authors completely once production services definitely no longer need it
            foreach (var author in packageMetadata.Authors)
            {
                package.Authors.Add(new PackageAuthor { Name = author });
            }
#pragma warning restore 618
            
            var supportedFrameworkNames = GetSupportedFrameworks(packageArchive)
                .Select(fn => fn.GetShortFolderName())
                .Where(fn => fn != null)
                .ToArray();

            ValidateSupportedFrameworks(supportedFrameworkNames);

            foreach (var supportedFramework in supportedFrameworkNames)
            {
                package.SupportedFrameworks.Add(new PackageFramework { TargetFramework = supportedFramework });
            }

            package.Dependencies = packageMetadata
                .GetDependencyGroups()
                .AsPackageDependencyEnumerable()
                .ToList();

            var uniquePackageTypes = packageMetadata
                .GetPackageTypes()
                .AsPackageTypeEnumerable()
                .Distinct()
                .ToList();

            if (McpHelper.IsMcpServerPackage(packageArchive))
            {
                uniquePackageTypes = EnrichMcpServerMetadata(packageArchive, uniquePackageTypes);
            }

            package.PackageTypes = uniquePackageTypes;

            package.FlattenedDependencies = package.Dependencies.Flatten();

            package.FlattenedPackageTypes = uniquePackageTypes.Flatten();

            // Identify the SemVerLevelKey using the original package version string and package dependencies
            package.SemVerLevelKey = SemVerLevelKey.ForPackage(packageMetadata.Version, package.Dependencies);

            package.EmbeddedLicenseType = GetEmbeddedLicenseType(packageMetadata);
            package.LicenseExpression = GetLicenseExpression(packageMetadata);
            package.HasEmbeddedIcon = !string.IsNullOrWhiteSpace(packageMetadata.IconFile);
            package.HasReadMe = !string.IsNullOrWhiteSpace(packageMetadata.ReadmeFile);
            package.EmbeddedReadmeType = GetEmbeddedReadmeType(packageMetadata);

            return package;
        }

        public virtual Package ReplacePackageMetadataForStagedPackage(
            StagedPackage stagedPackage,
            PackageArchiveReader packageArchive,
            PackageMetadata packageMetadata,
            PackageStreamMetadata packageStreamMetadata,
            User user)
        {
            if (stagedPackage == null)
            {
                throw new ArgumentNullException(nameof(stagedPackage));
            }

            if (stagedPackage.StagedPackageIdentity?.Package == null)
            {
                throw new ArgumentException("The staged package must have a populated staging identity and package reference.", nameof(stagedPackage));
            }

            var package = stagedPackage.StagedPackageIdentity.Package;
            var isActiveStagedPackage =
                package.PackageStatusKey == PackageStatus.Staged &&
                (stagedPackage.Status == StagedPackageStatus.Validating ||
                 stagedPackage.Status == StagedPackageStatus.Ready ||
                 stagedPackage.Status == StagedPackageStatus.FailedValidation ||
                 stagedPackage.Status == StagedPackageStatus.PromotionFailed);
            var isDeletedStagedPackage =
                package.PackageStatusKey == PackageStatus.Deleted &&
                stagedPackage.Status == StagedPackageStatus.Deleted;
            if (!isActiveStagedPackage && !isDeletedStagedPackage)
            {
                throw new ArgumentException("The staged package is not in a state that allows its metadata to be replaced.", nameof(stagedPackage));
            }

            if (packageArchive == null)
            {
                throw new ArgumentNullException(nameof(packageArchive));
            }

            if (packageMetadata == null)
            {
                throw new ArgumentNullException(nameof(packageMetadata));
            }

            if (packageStreamMetadata == null)
            {
                throw new ArgumentNullException(nameof(packageStreamMetadata));
            }

            if (user == null)
            {
                throw new ArgumentNullException(nameof(user));
            }

#pragma warning disable 618
            RemoveAll(package.Authors);
#pragma warning restore 618
            RemoveAll(package.Dependencies);
            RemoveAll(package.PackageTypes);
            RemoveAll(package.SupportedFrameworks);

            return EnrichPackageFromNuGetPackage(package, packageArchive, packageMetadata, packageStreamMetadata, user);
        }

        private void RemoveAll<TEntity>(ICollection<TEntity> entities) where TEntity : class
        {
            foreach (var entity in entities.ToList())
            {
                _entitiesContext.Set<TEntity>().Remove(entity);
            }

            entities.Clear();
        }

        public virtual IEnumerable<NuGetFramework> GetSupportedFrameworks(PackageArchiveReader package)
        {
            if (_featureFlagService.ArePatternSetTfmHeuristicsEnabled())
            {
                return GetSupportedFrameworks(package.NuspecReader, PackageValidationHelper.GetNormalizedEntryPaths(package));
            }

            return package.GetSupportedFrameworks();
        }

        public virtual IEnumerable<NuGetFramework> GetSupportedFrameworks(NuspecReader nuspecReader, IList<string> packageFiles)
        {
            if (nuspecReader != null)
            {
                return AssetFrameworkHelper.GetAssetFrameworks(nuspecReader.GetId(), nuspecReader.GetPackageTypes(), packageFiles);
            }

            return Enumerable.Empty<NuGetFramework>();
        }

        private static EmbeddedLicenseFileType GetEmbeddedLicenseType(PackageMetadata packageMetadata)
        {
            if (LicenseType.File != packageMetadata.LicenseMetadata?.Type)
            {
                return EmbeddedLicenseFileType.Absent;
            }

            return GetEmbeddedLicenseType(packageMetadata.LicenseMetadata.License);
        }

        private string GetLicenseExpression(PackageMetadata packageMetadata)
        {
            if (LicenseType.Expression != packageMetadata.LicenseMetadata?.Type)
            {
                return null;
            }

            return packageMetadata.LicenseMetadata.License;
        }

        private static EmbeddedLicenseFileType GetEmbeddedLicenseType(string licenseFileName)
        {
            const string TextFileExtension = ".txt";

            var extension = Path.GetExtension(licenseFileName);

            if (MarkdownFileExtension.Equals(extension, StringComparison.OrdinalIgnoreCase))
            {
                return EmbeddedLicenseFileType.Markdown;
            }

            if (TextFileExtension.Equals(extension, StringComparison.OrdinalIgnoreCase) || string.Empty == extension)
            {
                return EmbeddedLicenseFileType.PlainText;
            }

            throw new ArgumentException($"Invalid file name: {licenseFileName}");
        }

        private static EmbeddedReadmeFileType GetEmbeddedReadmeType(PackageMetadata packageMetadata)
        {
            if (packageMetadata.ReadmeFile == null)
            {
                return EmbeddedReadmeFileType.Absent;
            }

            var extension = Path.GetExtension(packageMetadata.ReadmeFile);

            if (MarkdownFileExtension.Equals(extension, StringComparison.OrdinalIgnoreCase))
            {
                return EmbeddedReadmeFileType.Markdown;
            }

            throw new ArgumentException($"The file name for the package readme must have the \"md\" file extension: {packageMetadata.ReadmeFile}");
        }

        private static void ValidateSupportedFrameworks(string[] supportedFrameworks)
        {
            // Frameworks within the portable profile are not allowed to have profiles themselves.
            // Ensure portable framework does not contain more than one hyphen.
            var invalidPortableFramework = supportedFrameworks.FirstOrDefault(fx =>
                !string.IsNullOrEmpty(fx)
                && fx.StartsWith("portable-", StringComparison.OrdinalIgnoreCase)
                && fx.Split('-').Length > 2);

            if (invalidPortableFramework != null)
            {
                throw new EntityException(
                    ServicesStrings.InvalidPortableFramework, invalidPortableFramework);
            }
        }

        private static List<PackageType> EnrichMcpServerMetadata(PackageArchiveReader packageArchive, List<PackageType> packageTypes)
        {
            if (!McpHelper.PackageContainsMcpServerMetadata(packageArchive))
            {
                return packageTypes;
            }

            var metadataJson = McpHelper.ReadMcpServerMetadata(packageArchive);
            var mcpPackageType = packageTypes
                .FirstOrDefault(pt => pt.Name.Equals(McpHelper.McpServerPackageTypeName, StringComparison.OrdinalIgnoreCase));

            if (mcpPackageType != null)
            {
                try
                {
                    var parsedMetadata = JToken.Parse(metadataJson);
                    mcpPackageType.CustomData = parsedMetadata.ToString(Formatting.None);
                }
                catch (JsonReaderException)
                {
                    return packageTypes;
                }
            }

            return packageTypes;
        }

        public async Task SetLicenseReportVisibilityAsync(Package package, bool visible, bool commitChanges = true)
        {
            if (package == null)
            {
                throw new ArgumentNullException(nameof(package));
            }
            package.HideLicenseReport = !visible;
            if (commitChanges)
            {
                await _packageRepository.CommitChangesAsync();
            }
        }

        public async Task IncrementDownloadCountAsync(string id, string version, bool commitChanges = true)
        {
            var package = FindPackageByIdAndVersionStrict(id, version);
            if (package != null)
            {
                package.DownloadCount++;
                package.PackageRegistration.DownloadCount++;
                if (commitChanges)
                {
                    await _packageRepository.CommitChangesAsync();
                }
            }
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
        /// Asynchronously sets the signer as the required signer on all package registrations owned by the signer.
        /// </summary>
        /// <param name="signer">A user.</param>
        /// <returns>A task that represents the asynchronous operation.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="signer" /> is <c>null</c>.</exception>
        public async Task SetRequiredSignerAsync(User signer)
        {
            if (signer == null)
            {
                throw new ArgumentNullException(nameof(signer));
            }

            var registrations = FindPackageRegistrationsByOwner(signer);
            var auditRecords = new List<PackageRegistrationAuditRecord>();
            var packageIds = new List<string>();
            var isCommitRequired = false;

            foreach (var registration in registrations)
            {
                string previousRequiredSigner = null;
                string newRequiredSigner = null;

                if (!registration.RequiredSigners.Contains(signer))
                {
                    previousRequiredSigner = registration.RequiredSigners.FirstOrDefault()?.Username;

                    registration.RequiredSigners.Clear();

                    isCommitRequired = true;

                    registration.RequiredSigners.Add(signer);

                    newRequiredSigner = signer.Username;

                    var auditRecord = PackageRegistrationAuditRecord.CreateForSetRequiredSigner(
                        registration,
                        previousRequiredSigner,
                        newRequiredSigner);

                    auditRecords.Add(auditRecord);
                    packageIds.Add(registration.Id);
                }
            }

            if (isCommitRequired)
            {
                await _packageRegistrationRepository.CommitChangesAsync();

                foreach (var auditRecord in auditRecords)
                {
                    await _auditingService.SaveAuditRecordAsync(auditRecord);
                }

                foreach (var packageId in packageIds)
                {
                    _telemetryService.TrackRequiredSignerSet(packageId);
                }
            }
        }

        /// <summary>
        /// Asynchronously sets the signer as the required signer on a single package registration owned by the signer.
        /// </summary>
        /// <param name="registration">A package registration.</param>
        /// <param name="signer">A user.  May be <c>null</c>.</param>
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

        public PackageStatus? GetPackageStatus(string packageId, NuGetVersion packageVersion)
        {
            var normalizedVersion = packageVersion.ToNormalizedString();

            // Note the casting to a nullable enum in the "Select". This is required to
            // return "null" if there are no rows. Otherwise, "FirstOrDefault" would return
            // "PackageStatus.Available" as the default value.
            return _packageRepository
                .GetAll()
                .Where(p => p.PackageRegistration.Id == packageId)
                .Where(p => p.Version == normalizedVersion)
                .Select(p => (PackageStatus?)p.PackageStatusKey)
                .FirstOrDefault();
        }
    }
}
