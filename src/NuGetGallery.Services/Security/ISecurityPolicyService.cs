// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System.Threading.Tasks;
using System.Web;
using NuGet.Services.Entities;

namespace NuGetGallery.Security
{
    /// <summary>
    /// Service for managing security policies.
    /// </summary>
    public interface ISecurityPolicyService : ISecurityPolicySubscriptionService
    {
        /// <summary>
        /// Evaluate any security policies that may apply to the current context.
        /// </summary>
        /// <param name="action">Security policy action.</param>
        /// <param name="user">The user for which to evaluate security policies.</param>
        /// <param name="httpContext">Http context.</param>
        /// <returns>A task that represents the asynchronous operation.
        /// The task result (<see cref="Task{TResult}.Result" />) returns a <see cref="SecurityPolicyResult" />
        /// instance.</returns>
        Task<SecurityPolicyResult> EvaluateUserPoliciesAsync(SecurityPolicyAction action, User user, HttpContextBase httpContext);

        /// <summary>
        /// Evaluate any organization security policies for the specified account.
        /// </summary>
        /// <param name="action">Security policy action.</param>
        /// <param name="organization">Organization account.</param>
        /// <param name="account">User account.</param>
        /// <returns>A task that represents the asynchronous operation.
        /// The task result (<see cref="Task{TResult}.Result" />) returns a <see cref="SecurityPolicyResult" />
        /// instance.</returns>
        Task<SecurityPolicyResult> EvaluateOrganizationPoliciesAsync(SecurityPolicyAction action, Organization organization, User account);

        /// <summary>
        /// Evaluate any package security policies that may apply to the current context.
        /// </summary>
        /// <param name="action">Security policy action.</param>
        /// <param name="package">The package to evaluate.</param>
        /// <param name="currentUser">The current user.</param>
        /// <param name="owner">The package owner.</param>
        /// <param name="httpContext">Http context.</param>
        /// <returns>A task that represents the asynchronous operation.
        /// The task result (<see cref="Task{TResult}.Result" />) returns a <see cref="SecurityPolicyResult"/>
        /// instance.</returns>
        Task<SecurityPolicyResult> EvaluatePackagePoliciesAsync(SecurityPolicyAction action, Package package, User currentUser, User owner, HttpContextBase httpContext);
    }
}