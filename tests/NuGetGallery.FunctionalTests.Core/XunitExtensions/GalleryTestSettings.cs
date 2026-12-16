// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace NuGetGallery.FunctionalTests
{
    internal sealed class GalleryTestSettings
    {
        private static readonly ConditionalWeakTable<GalleryConfiguration, GalleryTestSettings> Settings = new ConditionalWeakTable<GalleryConfiguration, GalleryTestSettings>();
        private readonly Lazy<Task> _initializePublishingKeys;
        private readonly string _publishingKeyCacheDirectory;

        internal GalleryTestSettings(GalleryConfiguration configuration, FunctionalPublishingKeyProvider provider, string publishingKeyCacheDirectory = null)
        {
            Configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
            if (provider == null) { throw new ArgumentNullException(nameof(provider)); }
            _publishingKeyCacheDirectory = publishingKeyCacheDirectory;
            _initializePublishingKeys = new Lazy<Task>(() => InitializePublishingKeysCoreAsync(provider),
                LazyThreadSafetyMode.ExecutionAndPublication);
        }

        internal GalleryConfiguration Configuration { get; }

        internal static GalleryTestSettings GetOrCreate(GalleryConfiguration configuration) => Settings.GetValue(configuration,
            currentConfiguration => new GalleryTestSettings(currentConfiguration, new FunctionalPublishingKeyProvider(),
                !EnvironmentSettings.IsCloudTestWorker
                    ? null
                    : Path.GetDirectoryName(Path.GetFullPath(EnvironmentSettings.ConfigurationFilePath))));

        internal Task InitializePublishingKeysAsync() => _initializePublishingKeys.Value;

        internal Task InitializePublishingKeysAsync(bool readOnlyMode)
        {
            if (readOnlyMode)
            {
                ClearPublishingKeys();
                return Task.CompletedTask;
            }

            return InitializePublishingKeysAsync();
        }

        private async Task InitializePublishingKeysCoreAsync(FunctionalPublishingKeyProvider provider)
        {
            var configuration = Configuration;
            var trustedPublishing = configuration.TrustedPublishing;
            if (trustedPublishing == null &&
                !EnvironmentSettings.IsCloudTestWorker &&
                Uri.TryCreate(configuration.GalleryBaseUrl, UriKind.Absolute, out var galleryUri) &&
                galleryUri.Scheme == Uri.UriSchemeHttps && galleryUri.IsLoopback)
            {
                var localKeys = new[]
                {
                    configuration.Account?.ApiKey, configuration.AdminOrganization?.ApiKey, configuration.CollaboratorOrganization?.ApiKey,
                    configuration.Account?.ApiKeyPush, configuration.Account?.ApiKeyPushVersion, configuration.Account?.ApiKeyUnlist
                };
                if (localKeys.Any(key => string.IsNullOrWhiteSpace(key) || key == "API_KEY"))
                {
                    throw new InvalidOperationException("Local functional tests require a non-empty API key for each publishing role.");
                }

                return;
            }

            ClearPublishingKeys();
            if (trustedPublishing == null)
            {
                throw new InvalidOperationException("Functional tests require trusted-publishing configuration.");
            }

            if (configuration.Account == null || configuration.AdminOrganization == null || configuration.CollaboratorOrganization == null)
            {
                throw new InvalidOperationException("Functional trusted publishing requires the Account, AdminOrganization, and CollaboratorOrganization configuration sections.");
            }

            var roles = new[]
            {
                (Identity: trustedPublishing.Account, Assign: (Action<string>)(key => configuration.Account.ApiKey = key)),
                (Identity: trustedPublishing.AdminOrganization, Assign: (Action<string>)(key => configuration.AdminOrganization.ApiKey = key)),
                (Identity: trustedPublishing.CollaboratorOrganization, Assign: (Action<string>)(key => configuration.CollaboratorOrganization.ApiKey = key)),
                (Identity: trustedPublishing.AccountPush, Assign: (Action<string>)(key => configuration.Account.ApiKeyPush = key)),
                (Identity: trustedPublishing.AccountPushVersion, Assign: (Action<string>)(key => configuration.Account.ApiKeyPushVersion = key)),
                (Identity: trustedPublishing.AccountUnlist, Assign: (Action<string>)(key => configuration.Account.ApiKeyUnlist = key))
            };

            var configurations = roles.Select(role =>
                FunctionalPublishingKeyProvider.ValidateConfiguration(trustedPublishing, role.Identity, configuration.GalleryBaseUrl)).ToArray();

            if (configurations.Select(identity => identity.ManagedIdentityClientId).Distinct().Count() != roles.Length)
            {
                throw new InvalidOperationException("Functional trusted publishing requires distinct managed identity client IDs for all publishing roles.");
            }

            var keys = new List<FunctionalPublishingKeyProvider.PublishingKey>();
            foreach (var identity in configurations)
            {
                keys.Add(await (_publishingKeyCacheDirectory == null
                    ? provider.AcquireAsync(identity)
                    : provider.AcquireSharedAsync(identity, _publishingKeyCacheDirectory)).ConfigureAwait(false));
            }

            if (keys.Select(key => key.ApiKey).Distinct(StringComparer.Ordinal).Count() != roles.Length)
            {
                throw new InvalidOperationException("Gallery must return distinct publishing keys for all functional-test roles.");
            }

            for (var index = 0; index < roles.Length; index++)
            {
                roles[index].Assign(keys[index].ApiKey);
            }
        }

        private void ClearPublishingKeys()
        {
            var configuration = Configuration;
            if (configuration.Account != null)
            {
                configuration.Account.ApiKey = null;
                configuration.Account.ApiKeyPush = null;
                configuration.Account.ApiKeyPushVersion = null;
                configuration.Account.ApiKeyUnlist = null;
            }

            if (configuration.AdminOrganization != null) { configuration.AdminOrganization.ApiKey = null; }
            if (configuration.CollaboratorOrganization != null) { configuration.CollaboratorOrganization.ApiKey = null; }
        }
    }
}