// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NuGet.Services.Entities;
using NuGetGallery.Auditing;
using NuGetGallery.Diagnostics;

namespace NuGetGallery.Security
{
    /// <summary>
    /// Manages policy subscriptions without depending on web request evaluation.
    /// </summary>
    public class SecurityPolicySubscriptionService : ISecurityPolicySubscriptionService
    {
        private readonly IEnumerable<IUserSecurityPolicySubscription> _subscriptions;

        protected IEntitiesContext EntitiesContext { get; set; }

        protected IAuditingService Auditing { get; set; }

        protected IDiagnosticsSource Diagnostics { get; set; }

        protected SecurityPolicySubscriptionService()
        {
        }

        public SecurityPolicySubscriptionService(
            IEntitiesContext entitiesContext,
            IAuditingService auditing,
            IDiagnosticsSource diagnostics,
            IEnumerable<IUserSecurityPolicySubscription> subscriptions)
        {
            EntitiesContext = entitiesContext ?? throw new ArgumentNullException(nameof(entitiesContext));
            Auditing = auditing ?? throw new ArgumentNullException(nameof(auditing));
            Diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
            _subscriptions = subscriptions ?? throw new ArgumentNullException(nameof(subscriptions));
        }

        public virtual IEnumerable<IUserSecurityPolicySubscription> Subscriptions => _subscriptions;

        private IUserSecurityPolicySubscription GetSubscription(string subscriptionName)
        {
            return Subscriptions.FirstOrDefault(s => s.SubscriptionName.Equals(subscriptionName, StringComparison.OrdinalIgnoreCase));
        }

        public bool IsSubscribed(User user, string subscriptionName)
        {
            if (string.IsNullOrEmpty(subscriptionName))
            {
                throw new ArgumentException(nameof(subscriptionName));
            }

            var subscription = GetSubscription(subscriptionName);
            if (subscription == null)
            {
                throw new NotSupportedException($"Subscription '{subscriptionName}' not found.");
            }

            return IsSubscribed(user, subscription);
        }

        public bool IsSubscribed(User user, IUserSecurityPolicySubscription subscription)
        {
            if (user == null)
            {
                throw new ArgumentNullException(nameof(user));
            }
            if (subscription == null)
            {
                throw new ArgumentNullException(nameof(subscription));
            }

            var subscribed = FindPolicies(user, subscription);
            var required = subscription.Policies;

            return required.All(rp =>
                    subscribed.Any(sp =>
                        string.Equals(sp.Name, rp.Name, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(sp.Subscription, rp.Subscription, StringComparison.OrdinalIgnoreCase)));
        }

        public Task<bool> SubscribeAsync(User user, string subscriptionName)
        {
            if (string.IsNullOrEmpty(subscriptionName))
            {
                throw new ArgumentException(nameof(subscriptionName));
            }

            var subscription = GetSubscription(subscriptionName);
            if (subscription == null)
            {
                throw new NotSupportedException($"Subscription '{subscriptionName}' not found.");
            }

            return SubscribeAsync(user, subscription);
        }

        public async Task<bool> SubscribeAsync(User user, IUserSecurityPolicySubscription subscription, bool commitChanges = true)
        {
            if (user == null)
            {
                throw new ArgumentNullException(nameof(user));
            }
            if (subscription == null)
            {
                throw new ArgumentNullException(nameof(subscription));
            }

            if (IsSubscribed(user, subscription))
            {
                Diagnostics.Information($"User is already subscribed to '{subscription.SubscriptionName}'.");
                return false;
            }

            foreach (var policy in subscription.Policies)
            {
                user.SecurityPolicies.Add(new UserSecurityPolicy(policy));
            }

            await subscription.OnSubscribeAsync(new UserSecurityPolicySubscriptionContext(this, user));

            await Auditing.SaveAuditRecordAsync(
                new UserAuditRecord(user, AuditedUserAction.SubscribeToPolicies, subscription.Policies));

            if (commitChanges)
            {
                await EntitiesContext.SaveChangesAsync();
            }

            Diagnostics.Information($"User is now subscribed to '{subscription.SubscriptionName}'.");
            return true;
        }

        public Task UnsubscribeAsync(User user, string subscriptionName, bool commitChanges = true)
        {
            if (string.IsNullOrEmpty(subscriptionName))
            {
                throw new ArgumentException(nameof(subscriptionName));
            }

            var subscription = GetSubscription(subscriptionName);
            if (subscription == null)
            {
                throw new NotSupportedException($"Subscription '{subscriptionName}' not found.");
            }

            return UnsubscribeAsync(user, subscription, commitChanges);
        }

        public async Task UnsubscribeAsync(User user, IUserSecurityPolicySubscription subscription, bool commitChanges = true)
        {
            if (user == null)
            {
                throw new ArgumentNullException(nameof(user));
            }
            if (subscription == null)
            {
                throw new ArgumentNullException(nameof(subscription));
            }

            var matches = FindPolicies(user, subscription).ToList();
            if (matches.Any())
            {
                foreach (var policy in matches)
                {
                    user.SecurityPolicies.Remove(policy);
                    EntitiesContext.UserSecurityPolicies.Remove(policy);
                }

                await subscription.OnUnsubscribeAsync(new UserSecurityPolicySubscriptionContext(this, user));

                await Auditing.SaveAuditRecordAsync(
                    new UserAuditRecord(user, AuditedUserAction.UnsubscribeFromPolicies, subscription.Policies));

                if (commitChanges)
                {
                    await EntitiesContext.SaveChangesAsync();
                }

                Diagnostics.Information($"User is now unsubscribed from '{subscription.SubscriptionName}'.");
            }
            else
            {
                Diagnostics.Information($"User is already unsubscribed from '{subscription.SubscriptionName}'.");
            }
        }

        private static IEnumerable<UserSecurityPolicy> FindPolicies(User user, IUserSecurityPolicySubscription subscription)
        {
            return user.SecurityPolicies.Where(
                policy => policy.Subscription.Equals(subscription.SubscriptionName, StringComparison.OrdinalIgnoreCase));
        }
    }
}
