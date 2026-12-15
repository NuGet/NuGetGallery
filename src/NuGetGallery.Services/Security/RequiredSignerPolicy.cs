// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NuGet.Services.Entities;

namespace NuGetGallery.Security
{
    public abstract class RequiredSignerPolicy :
#if NETFRAMEWORK
        UserSecurityPolicyHandler,
#endif
        IUserSecurityPolicySubscription
    {
        public IEnumerable<UserSecurityPolicy> Policies { get; }

        public string SubscriptionName { get; }

        public RequiredSignerPolicy(string policyName, SecurityPolicyAction action)
#if NETFRAMEWORK
            : base(policyName, action)
#endif
        {
            if (string.IsNullOrEmpty(policyName))
            {
                throw new ArgumentNullException(nameof(policyName));
            }

            SubscriptionName = policyName;
            Policies = new[]
            {
                new UserSecurityPolicy(policyName, policyName)
            };
        }

#if NETFRAMEWORK
        public override Task<SecurityPolicyResult> EvaluateAsync(UserSecurityPolicyEvaluationContext context)
        {
            throw new NotImplementedException();  // Not used.
        }
#endif

        public Task OnSubscribeAsync(UserSecurityPolicySubscriptionContext context)
        {
            return Task.CompletedTask;
        }

        public Task OnUnsubscribeAsync(UserSecurityPolicySubscriptionContext context)
        {
            return Task.CompletedTask;
        }
    }
}