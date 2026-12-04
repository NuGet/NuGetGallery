// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System.Collections.Generic;
using System.Threading.Tasks;
using NuGet.Services.Entities;

namespace NuGetGallery
{
    public interface IPackageBatchUpdateService
    {
        /// <summary>
        /// Marks packages as updated and optionally updates the index once per registration.
        /// </summary>
        Task UpdatePackagesAsync(IReadOnlyList<Package> packages, bool updateIndex = true);
    }
}
