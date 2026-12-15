// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System.Threading.Tasks;
using NuGet.Services.Entities;

namespace NuGetGallery.Authentication
{
    public interface ICredentialRemovalService
    {
        /// <summary>
        /// Removes a credential from a user and, optionally, commits the changes.
        /// </summary>
        Task RemoveCredential(User user, Credential cred, bool commitChanges = true);
    }
}
