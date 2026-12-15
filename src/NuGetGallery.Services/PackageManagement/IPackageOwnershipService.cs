// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NuGet.Services.Entities;

namespace NuGetGallery
{
    public interface IPackageOwnershipService : ICorePackageService
    {
        IEnumerable<Package> FindPackagesByOwner(User user, bool includeUnlisted, bool includeVersions = false);

        IQueryable<PackageRegistration> FindPackageRegistrationsByOwner(User user);

        Task AddPackageOwnerAsync(PackageRegistration package, User newOwner, bool commitChanges = true);

        Task RemovePackageOwnerAsync(PackageRegistration package, User user, bool commitChanges = true);

        /// <remarks>
        /// A package is orphaned if it is not owned by a user account or an organization with user account members.
        /// </remarks>
        bool WillPackageBeOrphanedIfOwnerRemoved(PackageRegistration package, User ownerToRemove);

        Task UpdatePackageVerifiedStatusAsync(IReadOnlyCollection<PackageRegistration> package, bool isVerified, bool commitChanges = true);
    }
}
