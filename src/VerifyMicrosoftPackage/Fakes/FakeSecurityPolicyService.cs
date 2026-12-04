// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NuGet.Services.Entities;
using NuGetGallery.Security;

namespace NuGet.VerifyMicrosoftPackage.Fakes
{
    public class FakeSecurityPolicyService : ISecurityPolicySubscriptionService
    {
        public IEnumerable<IUserSecurityPolicySubscription> Subscriptions => throw new NotImplementedException();

        public bool IsSubscribed(User user, string subscriptionName)
        {
            throw new NotImplementedException();
        }

        public bool IsSubscribed(User user, IUserSecurityPolicySubscription subscription)
        {
            throw new NotImplementedException();
        }

        public Task<bool> SubscribeAsync(User user, string subscriptionName)
        {
            throw new NotImplementedException();
        }

        public Task<bool> SubscribeAsync(User user, IUserSecurityPolicySubscription subscription, bool commitChanges = true)
        {
            throw new NotImplementedException();
        }

        public Task UnsubscribeAsync(User user, string subscriptionName, bool commitChanges = true)
        {
            throw new NotImplementedException();
        }

        public Task UnsubscribeAsync(User user, IUserSecurityPolicySubscription subscription, bool commitChanges = true)
        {
            throw new NotImplementedException();
        }
    }
}
