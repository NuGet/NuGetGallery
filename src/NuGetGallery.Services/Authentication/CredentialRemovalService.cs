// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System;
using System.Threading.Tasks;
using NuGet.Services.Entities;
using NuGetGallery.Auditing;

namespace NuGetGallery.Authentication
{
    public class CredentialRemovalService : ICredentialRemovalService
    {
        protected CredentialRemovalService()
        {
            Auditing = AuditingService.None;
        }

        public CredentialRemovalService(IEntitiesContext entities, IAuditingService auditing)
        {
            Entities = entities ?? throw new ArgumentNullException(nameof(entities));
            Auditing = auditing ?? throw new ArgumentNullException(nameof(auditing));
        }

        public IEntitiesContext Entities { get; private set; }
        public IAuditingService Auditing { get; private set; }

        public virtual async Task RemoveCredential(User user, Credential cred, bool commitChanges = true)
        {
            await Auditing.SaveAuditRecordAsync(new UserAuditRecord(user, AuditedUserAction.RemoveCredential, cred));
            user.Credentials.Remove(cred);
            Entities.Credentials.Remove(cred);

            if (commitChanges)
            {
                await Entities.SaveChangesAsync();
            }
        }
    }
}
