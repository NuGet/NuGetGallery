// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NuGet.Services.Entities;

namespace NuGetGallery
{
    public class PackageBatchUpdateService : IPackageBatchUpdateService
    {
        protected readonly IEntitiesContext _entitiesContext;
        protected readonly IIndexingService _indexingService;

        public PackageBatchUpdateService(IEntitiesContext entitiesContext, IIndexingService indexingService)
        {
            _entitiesContext = entitiesContext ?? throw new ArgumentNullException(nameof(entitiesContext));
            _indexingService = indexingService ?? throw new ArgumentNullException(nameof(indexingService));
        }

        public async Task UpdatePackagesAsync(IReadOnlyList<Package> packages, bool updateIndex = true)
        {
            if (packages == null || !packages.Any())
            {
                throw new ArgumentException(nameof(packages));
            }

            // Keys come from database entities; inlining them avoids SQL's parameter count limit.
            var packageKeys = packages.Select(p => p.Key).ToList();
            var query = string.Format(
                UpdateBulkPackagesQueryFormat,
                string.Join(", ", packageKeys.OrderBy(k => k)));

            var result = await _entitiesContext.GetDatabase().ExecuteSqlCommandAsync(query);

            // The trigger on LastEdited causes each row to be counted twice.
            var expectedResult = packageKeys.Count * 2;
            if (result != expectedResult)
            {
                throw new InvalidOperationException(
                    "Updated an unexpected number of packages when performing a bulk update! " +
                    $"Updated {result} packages instead of {expectedResult}.");
            }

            if (updateIndex)
            {
                foreach (var package in packages.GroupBy(p => p.PackageRegistration).Select(g => g.First()))
                {
                    _indexingService.UpdatePackage(package);
                }
            }
        }

        private const string UpdateBulkPackagesQueryFormat = @"
UPDATE [dbo].Packages
SET LastEdited = GETUTCDATE(), LastUpdated = GETUTCDATE()
WHERE [Key] IN ({0})";
    }
}
