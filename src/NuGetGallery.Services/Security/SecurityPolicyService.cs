// Copyright (c) .NET Foundation. All rights reserved.
// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Web;
using NuGet.Services.Entities;
using NuGetGallery.Auditing;
using NuGetGallery.Configuration;
using NuGetGallery.Diagnostics;

namespace NuGetGallery.Security
{
    /// <summary>
    /// Service that looks up and evaluates security policies for attributed controller actions.
    /// </summary>
    public class SecurityPolicyService : SecurityPolicySubscriptionService, ISecurityPolicyService
    {
        private static Lazy<IEnumerable<UserSecurityPolicyHandler>> _userHandlers
            = new Lazy<IEnumerable<UserSecurityPolicyHandler>>(CreateUserHandlers);
        private static Lazy<IEnumerable<PackageSecurityPolicyHandler>> _packageHandlers
            = new Lazy<IEnumerable<PackageSecurityPolicyHandler>>(CreatePackageHandlers);
        private static readonly ControlRequiredSignerPolicy _controlRequiredSignerPolicy
            = new ControlRequiredSignerPolicy();
        private static readonly AutomaticallyOverwriteRequiredSignerPolicy _automaticallyOverwriteRequiredSignerPolicy
            = new AutomaticallyOverwriteRequiredSignerPolicy();
        private static readonly RequireOrganizationTenantPolicy _organizationTenantPolicy
            = RequireOrganizationTenantPolicy.Create();

        private readonly Lazy<IUserService> _userService;
        private readonly Lazy<IPackageOwnershipManagementService> _packageOwnershipManagementService;
        private readonly ITelemetryService _telemetryService;
        protected IAppConfiguration Configuration { get; set; }

        protected IUserSecurityPolicySubscription DefaultSubscription { get; set; }

        protected IUserSecurityPolicySubscription MicrosoftTeamSubscription { get; set; }

        protected SecurityPolicyService()
        {
        }

        public SecurityPolicyService(
            IEntitiesContext entitiesContext,
            IAuditingService auditing,
            IDiagnosticsService diagnostics,
            IAppConfiguration configuration,
            Lazy<IUserService> userService,
            Lazy<IPackageOwnershipManagementService> packageOwnershipManagementService,
            ITelemetryService telemetryService,
            MicrosoftTeamSubscription microsoftTeamSubscription = null)
            : base(
                entitiesContext,
                auditing,
                GetDiagnosticsSource(diagnostics),
                GetSubscriptions(microsoftTeamSubscription))
        {
            Configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
            DefaultSubscription = new DefaultSubscription();
            MicrosoftTeamSubscription = microsoftTeamSubscription;
            _packageOwnershipManagementService = packageOwnershipManagementService ?? throw new ArgumentNullException(nameof(packageOwnershipManagementService));
            _userService = userService ?? throw new ArgumentNullException(nameof(userService));
            _telemetryService = telemetryService ?? throw new ArgumentNullException(nameof(telemetryService));
        }

        private static IDiagnosticsSource GetDiagnosticsSource(IDiagnosticsService diagnostics)
        {
            if (diagnostics == null)
            {
                throw new ArgumentNullException(nameof(diagnostics));
            }

            return diagnostics.SafeGetSource(nameof(SecurityPolicyService));
        }

        private static IEnumerable<IUserSecurityPolicySubscription> GetSubscriptions(
            MicrosoftTeamSubscription microsoftTeamSubscription)
        {
            return new IUserSecurityPolicySubscription[]
            {
                _controlRequiredSignerPolicy,
                _automaticallyOverwriteRequiredSignerPolicy,
                _organizationTenantPolicy,
                microsoftTeamSubscription
            };
        }

        /// <summary>
        /// Available user security policy handlers.
        /// </summary>
        protected virtual IEnumerable<UserSecurityPolicyHandler> UserHandlers
        {
            get
            {
                return _userHandlers.Value;
            }
        }

        /// <summary>
        /// Available package security policy handlers.
        /// </summary>
        protected virtual IEnumerable<PackageSecurityPolicyHandler> PackageHandlers
        {
            get
            {
                return _packageHandlers.Value;
            }
        }

        /// <summary>
        /// Evaluate user security policies for the specified action.
        /// Note that http context is required here, as previous user security policies have required it
        /// in order to get he current user and request details. This API is not currently used since
        /// previous user policies were removed from the Gallery.
        /// </summary>
        /// <param name="action">Gallery action to evaluate.</param>
        /// <param name="httpContext">Current http context.</param>
        /// <returns></returns>
        public async Task<SecurityPolicyResult> EvaluateUserPoliciesAsync(
            SecurityPolicyAction action,
            User currentUser,
            HttpContextBase httpContext)
        {
            currentUser = currentUser ?? throw new ArgumentNullException(nameof(currentUser));
            httpContext = httpContext ?? throw new ArgumentNullException(nameof(httpContext));

            // Evaluate default policies
            if (Configuration.EnforceDefaultSecurityPolicies)
            {
                var defaultPolicies = DefaultSubscription.Policies;

                var result = await EvaluateUserPoliciesInternalAsync(action, currentUser, httpContext, defaultPolicies, auditSuccess: false);
                if (!result.Success)
                {
                    return result;
                }
            }

            // Evaluate user specific policies
            return await EvaluateUserPoliciesInternalAsync(action, currentUser, httpContext, auditSuccess: true);
        }

        private Task<SecurityPolicyResult> EvaluateUserPoliciesInternalAsync(
            SecurityPolicyAction action,
            User currentUser,
            HttpContextBase httpContext,
            IEnumerable<UserSecurityPolicy> policies = null,
            bool auditSuccess = true)
        {
            policies = policies ?? currentUser.SecurityPolicies;
            return EvaluateInternalAsync(action, policies, currentUser, currentUser, httpContext, auditSuccess);
        }

        /// <summary>
        /// Evaluate package security policies for the specified action.
        /// </summary>
        /// <param name="action">Gallery action to evaluate.</param>
        /// <param name="httpContext">Current http context.</param>
        /// <param name="package">The package to evaluate.</param>
        /// <param name="packageRegistration">The package registration. Will be <code>null</code> if the <paramref name="package"/> has a new package ID.</param>
        /// <returns></returns>
        public Task<SecurityPolicyResult> EvaluatePackagePoliciesAsync(
            SecurityPolicyAction action,
            Package package,
            User currentUser,
            User owner,
            HttpContextBase httpContext)
        {
            currentUser = currentUser ?? throw new ArgumentNullException(nameof(currentUser));
            owner = owner ?? throw new ArgumentNullException(nameof(owner));
            httpContext = httpContext ?? throw new ArgumentNullException(nameof(httpContext));

            return EvaluatePackagePoliciesInternalAsync(action, package, currentUser, owner, httpContext);
        }

        private async Task<SecurityPolicyResult> EvaluatePackagePoliciesInternalAsync(
            SecurityPolicyAction action,
            Package package,
            User sourceAccount,
            User targetAccount,
            HttpContextBase httpContext,
            IEnumerable<UserSecurityPolicy> policies = null,
            bool auditSuccess = true)
        {
            policies = policies ?? targetAccount.SecurityPolicies;

            var relevantHandlers = PackageHandlers.Where(h => h.Action == action).ToList();

            var packagePoliciesResult = SecurityPolicyResult.SuccessResult;
            foreach (var handler in relevantHandlers)
            {
                var foundPolicies = policies.Where(p => p.Name.Equals(handler.Name, StringComparison.OrdinalIgnoreCase)).ToList();

                if (foundPolicies.Any())
                {
                    var context = new PackageSecurityPolicyEvaluationContext(
                        _userService.Value,
                        _packageOwnershipManagementService.Value,
                        _telemetryService,
                        foundPolicies,
                        package,
                        sourceAccount,
                        targetAccount,
                        httpContext);

                    var result = await handler.EvaluateAsync(context);

                    if (auditSuccess || !result.Success)
                    {
                        await Auditing.SaveAuditRecordAsync(new UserSecurityPolicyAuditRecord(
                        context.TargetAccount.Username, GetAuditAction(action), foundPolicies, result.Success, result.ErrorMessage));
                    }

                    if (!result.Success)
                    {
                        Diagnostics.Information(
                        $"Security policy from subscription '{foundPolicies.First().Subscription}' - '{handler.Name}' failed with error '{result.ErrorMessage}'.");

                        return result;
                    }

                    if (result.HasWarnings)
                    {
                        if (packagePoliciesResult == SecurityPolicyResult.SuccessResult)
                        {
                            packagePoliciesResult = result;
                        }
                        else
                        {
                            packagePoliciesResult.AddWarnings(result.WarningMessages);
                        }
                    }
                }
            }

            return packagePoliciesResult;
        }

        /// <summary>
        /// Evaluate organization security policies for the specified action.
        /// Note that the policy source (organization) and policy target (member) accounts are required in
        /// order to look up and evaluate policies against the relevant accounts.
        /// </summary>
        /// <param name="action">Gallery action to evaluate.</param>
        /// <param name="organization">Organization (policy source) account.</param>
        /// <param name="account">Member, current or future, (policy target) account.</param>
        /// <returns></returns>
        public Task<SecurityPolicyResult> EvaluateOrganizationPoliciesAsync(
            SecurityPolicyAction action,
            Organization organization,
            User account)
        {
            return EvaluateInternalAsync(action, organization.SecurityPolicies, organization, account, auditSuccess: true);
        }

        private async Task<SecurityPolicyResult> EvaluateInternalAsync(
            SecurityPolicyAction action,
            IEnumerable<UserSecurityPolicy> policies,
            User sourceAccount,
            User targetAccount,
            HttpContextBase httpContext = null,
            bool auditSuccess = true)
        {
            var relevantHandlers = UserHandlers.Where(h => h.Action == action).ToList();

            foreach (var handler in relevantHandlers)
            {
                var foundPolicies = policies.Where(p => p.Name.Equals(handler.Name, StringComparison.OrdinalIgnoreCase)).ToList();

                if (foundPolicies.Any())
                {
                    var context = new UserSecurityPolicyEvaluationContext(foundPolicies, sourceAccount, targetAccount, httpContext);
                    var result = await handler.EvaluateAsync(context);

                    if (auditSuccess || !result.Success)
                    {
                        await Auditing.SaveAuditRecordAsync(new UserSecurityPolicyAuditRecord(
                        context.TargetAccount.Username, GetAuditAction(action), foundPolicies, result.Success, result.ErrorMessage));
                    }

                    if (!result.Success)
                    {
                        Diagnostics.Information(
                        $"Security policy from subscription '{foundPolicies.First().Subscription}' - '{handler.Name}' failed with error '{result.ErrorMessage}'.");

                        return result;
                    }
                }
            }

            return SecurityPolicyResult.SuccessResult;
        }

        private AuditedSecurityPolicyAction GetAuditAction(SecurityPolicyAction policyAction)
        {
            switch (policyAction)
            {
                case SecurityPolicyAction.PackagePush:
                    return AuditedSecurityPolicyAction.Create;
                case SecurityPolicyAction.PackageVerify:
                    return AuditedSecurityPolicyAction.Verify;
                case SecurityPolicyAction.JoinOrganization:
                    return AuditedSecurityPolicyAction.JoinOrganization;
                default:
                    throw new NotSupportedException($"Policy action '{nameof(policyAction)}' is not supported");
            }
        }

        /// <summary>
        /// Registration of available user security policy handlers.
        /// </summary>
        private static IEnumerable<UserSecurityPolicyHandler> CreateUserHandlers()
        {
            yield return new RequirePackageVerifyScopePolicy();
            yield return new RequireMinProtocolVersionForPushPolicy();
            yield return _organizationTenantPolicy;
            yield return _controlRequiredSignerPolicy;
            yield return _automaticallyOverwriteRequiredSignerPolicy;
        }

        private static IEnumerable<PackageSecurityPolicyHandler> CreatePackageHandlers()
        {
            yield return new RequirePackageMetadataCompliancePolicy();
        }
    }
}