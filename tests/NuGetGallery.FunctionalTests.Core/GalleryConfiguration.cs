// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using NuGet.Services.Configuration;

namespace NuGetGallery.FunctionalTests
{
    public class GalleryConfiguration
    {
        private static readonly object InitializationLock = new object();
        private static GalleryConfiguration _instance;
        private readonly Lazy<Task> _initializePublishingKeys;
        private readonly string _publishingKeyCacheDirectory;

        public GalleryConfiguration()
            : this(new FunctionalPublishingKeyProvider(),
                Environment.GetEnvironmentVariable("CloudTestWorkerCustomVstestExe") == null
                    ? null
                    : Path.GetDirectoryName(Path.GetFullPath(EnvironmentSettings.ConfigurationFilePath)))
        {
        }

        internal GalleryConfiguration(FunctionalPublishingKeyProvider provider, string publishingKeyCacheDirectory = null)
        {
            if (provider == null) { throw new ArgumentNullException(nameof(provider)); }
            _publishingKeyCacheDirectory = publishingKeyCacheDirectory;
            _initializePublishingKeys = new Lazy<Task>(() => InitializePublishingKeysCoreAsync(provider),
                LazyThreadSafetyMode.ExecutionAndPublication);
        }

        public static GalleryConfiguration Instance
        {
            get
            {
                lock (InitializationLock)
                {
                    return _instance ?? (_instance = Load(EnvironmentSettings.ConfigurationFilePath));
                }
            }
        }

        public string GalleryBaseUrl => "staging".Equals(Slot, StringComparison.OrdinalIgnoreCase) ? StagingBaseUrl : ProductionBaseUrl;

        public string Slot { get; set; }
        public string ProductionBaseUrl { get; set; }
        public string StagingBaseUrl { get; set; }
        public bool DefaultSecurityPoliciesEnforced { get; set; }
        public bool TestPackageLock { get; set; }
        public AccountConfiguration Account { get; set; }
        public OrganizationConfiguration AdminOrganization { get; set; }
        public OrganizationConfiguration CollaboratorOrganization { get; set; }
        public AccountConfiguration OrganizationAdminAccount { get; set; }
        public OrganizationConfiguration StagingQuotaOrganization { get; set; }
        public OrganizationConfiguration StagingRestrictedOrganization { get; set; }
        public string StagingDatabaseConnectionString { get; set; }
        public BrandingConfiguration Branding { get; set; }
        public bool TyposquattingCheckAndBlockUsers { get; set; }
        public bool HasSearchService { get; set; } = true;
        public bool HasStatisticsService { get; set; } = true;
        public bool HasManyVersions { get; set; } = true;

        public AdminApiConfiguration AdminApi { get; set; }
        public TrustedPublishingSettings TrustedPublishing { get; set; }
        public DateTimeOffset? PublishingKeysExpire { get; private set; }

        internal Task InitializePublishingKeysAsync() => _initializePublishingKeys.Value;

        private async Task InitializePublishingKeysCoreAsync(FunctionalPublishingKeyProvider provider)
        {
            if (TrustedPublishing == null &&
                Environment.GetEnvironmentVariable("CloudTestWorkerCustomVstestExe") == null &&
                Uri.TryCreate(GalleryBaseUrl, UriKind.Absolute, out var galleryUri) &&
                galleryUri.Scheme == Uri.UriSchemeHttps && galleryUri.IsLoopback)
            {
                var localKeys = new[]
                {
                    Account?.ApiKey, AdminOrganization?.ApiKey, CollaboratorOrganization?.ApiKey,
                    Account?.ApiKeyPush, Account?.ApiKeyPushVersion, Account?.ApiKeyUnlist
                };
                if (localKeys.Any(key => string.IsNullOrWhiteSpace(key) || key == "API_KEY"))
                {
                    throw new InvalidOperationException("Local functional tests require a non-empty API key for each publishing role.");
                }

                return;
            }

            ClearPublishingKeys();
            if (TrustedPublishing == null)
            {
                throw new InvalidOperationException("Functional tests require trusted-publishing configuration.");
            }

            if (Account == null || AdminOrganization == null || CollaboratorOrganization == null)
            {
                throw new InvalidOperationException("Functional trusted publishing requires account and both organization configurations.");
            }

            var roles = new[]
            {
                (Identity: TrustedPublishing.Account, Assign: (Action<string>)(key => Account.ApiKey = key)),
                (Identity: TrustedPublishing.AdminOrganization, Assign: (Action<string>)(key => AdminOrganization.ApiKey = key)),
                (Identity: TrustedPublishing.CollaboratorOrganization, Assign: (Action<string>)(key => CollaboratorOrganization.ApiKey = key)),
                (Identity: TrustedPublishing.AccountPush, Assign: (Action<string>)(key => Account.ApiKeyPush = key)),
                (Identity: TrustedPublishing.AccountPushVersion, Assign: (Action<string>)(key => Account.ApiKeyPushVersion = key)),
                (Identity: TrustedPublishing.AccountUnlist, Assign: (Action<string>)(key => Account.ApiKeyUnlist = key))
            };

            var configurations = roles.Select(role =>
                FunctionalPublishingKeyProvider.ValidateConfiguration(TrustedPublishing, role.Identity, GalleryBaseUrl)).ToArray();

            if (configurations.Select(configuration => configuration.ManagedIdentityClientId).Distinct().Count() != roles.Length)
            {
                throw new InvalidOperationException("Functional trusted publishing requires distinct managed identity client IDs for all publishing roles.");
            }

            var keys = new List<FunctionalPublishingKeyProvider.PublishingKey>();
            foreach (var configuration in configurations)
            {
                keys.Add(await (_publishingKeyCacheDirectory == null
                    ? provider.AcquireAsync(configuration)
                    : provider.AcquireSharedAsync(configuration, _publishingKeyCacheDirectory)).ConfigureAwait(false));
            }

            if (keys.Select(key => key.ApiKey).Distinct(StringComparer.Ordinal).Count() != roles.Length)
            {
                throw new InvalidOperationException("Gallery must return distinct publishing keys for all functional-test roles.");
            }

            for (var index = 0; index < roles.Length; index++)
            {
                roles[index].Assign(keys[index].ApiKey);
            }

            PublishingKeysExpire = keys.Min(key => key.Expires);
        }

        private void ClearPublishingKeys()
        {
            if (Account != null)
            {
                Account.ApiKey = null;
                Account.ApiKeyPush = null;
                Account.ApiKeyPushVersion = null;
                Account.ApiKeyUnlist = null;
            }

            if (AdminOrganization != null) { AdminOrganization.ApiKey = null; }
            if (CollaboratorOrganization != null) { CollaboratorOrganization.ApiKey = null; }
            PublishingKeysExpire = null;
        }

        public static GalleryConfiguration Initialize(string configurationFilePath)
        {
            lock (InitializationLock)
            {
                var previous = _instance;
                _instance = Load(configurationFilePath);
                return previous;
            }
        }

        public static void Restore(GalleryConfiguration instance)
        {
            lock (InitializationLock)
            {
                _instance = instance;
            }
        }

        private static GalleryConfiguration Load(string configurationFilePath)
        {
            try
            {
                // This test suite hits the gallery which requires TLS 1.2 (at least in some environments).
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

                // Load the configuration without injection. This allows us to read KeyVault configuration.
                var uninjectedBuilder = new ConfigurationBuilder()
                    .AddJsonFile(configurationFilePath, optional: false);
                var uninjectedConfiguration = uninjectedBuilder.Build();

                // Initialize KeyVault integration.
                var secretReaderFactory = new ConfigurationRootSecretReaderFactory(uninjectedConfiguration);
                var secretReader = new EnvVarWrapperSecretReader(secretReaderFactory);
                var secretInjector = secretReaderFactory.CreateSecretInjector(secretReader);

                // Initialize the configuration with KeyVault secrets injected.
                var builder = new ConfigurationBuilder()
                    .SetBasePath(Environment.CurrentDirectory)
                    .AddInjectedJsonFile(configurationFilePath, secretInjector);
                var instance = new GalleryConfiguration();
                builder.Build().Bind(instance);

                return instance;
            }
            catch (ArgumentException ae)
            {
                throw new ArgumentException(
                    $"No configuration file was specified! Set the '{EnvironmentSettings.ConfigurationFilePathVariableName}' environment variable to the path to a JSON configuration file.",
                    ae);
            }
            catch (Exception e)
            {
                throw new ArgumentException(
                    $"Unable to load the JSON configuration file. " +
                    $"Make sure the JSON configuration file exists at the path specified by the '{EnvironmentSettings.ConfigurationFilePathVariableName}' " +
                    $"and that it is a valid JSON file containing all required configuration.",
                    e);
            }
        }

        public class AccountConfiguration : OrganizationConfiguration
        {
            public string Email { get; set; }
            public string Password { get; set; }
            public string ApiKeyPush { get; set; }
            public string ApiKeyPushVersion { get; set; }
            public string ApiKeyUnlist { get; set; }

            public string ApiKeyStagePattern { get; set; }
        }

        public class OrganizationConfiguration
        {
            public string Name { get; set; }
            public string ApiKey { get; set; }

            public string ApiKeyStage { get; set; }
        }

        public class BrandingConfiguration
        {
            public string Message { get; set; }
            public string Url { get; set; }
            public string AboutUrl { get; set; }
            public string PrivacyPolicyUrl { get; set; }
            public string TermsOfUseUrl { get; set; }
            public string TrademarksUrl { get; set; }
        }

        public class AdminApiConfiguration
        {
            public string AllowedTenantId { get; set; }
            public string AllowedClientId { get; set; }
            public string SoftDeletePackageId { get; set; }
            public string SoftDeletePackageVersion { get; set; }
            public string LockUsername { get; set; }
        }
    }
}
