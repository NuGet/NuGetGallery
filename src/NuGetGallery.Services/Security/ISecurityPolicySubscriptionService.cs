// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System.Collections.Generic;
using System.Threading.Tasks;
using NuGet.Services.Entities;

namespace NuGetGallery.Security
{
    /// <summary>
    /// Manages user security policy subscriptions independently of request policy evaluation.
    /// </summary>
    public interface ISecurityPolicySubscriptionService
    {
        IEnumerable<IUserSecurityPolicySubscription> Subscriptions { get; }

        bool IsSubscribed(User user, string subscriptionName);

        bool IsSubscribed(User user, IUserSecurityPolicySubscription subscription);

        Task<bool> SubscribeAsync(User user, string subscriptionName);

        Task<bool> SubscribeAsync(User user, IUserSecurityPolicySubscription subscription, bool commitChanges = true);

        Task UnsubscribeAsync(User user, string subscriptionName, bool commitChanges = true);

        Task UnsubscribeAsync(User user, IUserSecurityPolicySubscription subscription, bool commitChanges = true);
    }
}
