// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using Azure.Identity;

namespace NuGetGallery.FunctionalTests
{
    internal sealed class FunctionalPublishingKeyProvider
    {
        private readonly Func<string, TokenCredential> _createCredential;
        private readonly Func<HttpClient> _createHttpClient;
        private readonly Func<DateTimeOffset> _utcNow;

        internal FunctionalPublishingKeyProvider()
            : this(CreateCredential, CreateHttpClient, () => DateTimeOffset.UtcNow)
        {
        }

        internal FunctionalPublishingKeyProvider(
            Func<string, TokenCredential> createCredential,
            Func<HttpClient> createHttpClient,
            Func<DateTimeOffset> utcNow)
        {
            _createCredential = createCredential ?? throw new ArgumentNullException(nameof(createCredential));
            _createHttpClient = createHttpClient ?? throw new ArgumentNullException(nameof(createHttpClient));
            _utcNow = utcNow ?? throw new ArgumentNullException(nameof(utcNow));
        }

        internal async Task<PublishingKey> AcquireSharedAsync(
            (Uri GalleryUri, Guid Audience, Guid ManagedIdentityClientId, string PolicyUsername) configuration,
            string cacheDirectory)
        {
            var entropy = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Gallery = configuration.GalleryUri.AbsoluteUri,
                configuration.Audience,
                configuration.ManagedIdentityClientId,
                configuration.PolicyUsername
            });
            var cachePath = Path.Combine(cacheDirectory,
                $".publishing-key-{Convert.ToHexString(SHA256.HashData(entropy))}.cache");
            var wait = Stopwatch.StartNew();
            FileStream cache;
            while (true)
            {
                try
                {
                    cache = new FileStream(cachePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    break;
                }
                catch (IOException exception) when ((exception.HResult & 0xFFFF) == 32 || (exception.HResult & 0xFFFF) == 33)
                {
                    if (wait.Elapsed >= TimeSpan.FromMinutes(2))
                    {
                        throw new InvalidOperationException("Timed out waiting for shared publishing-key initialization.");
                    }

                    await Task.Delay(100).ConfigureAwait(false);
                }
            }

            using (cache)
            {
                if (cache.Length != 0)
                {
                    PublishingKey cached;
                    try
                    {
                        using var encrypted = new MemoryStream();
                        await cache.CopyToAsync(encrypted).ConfigureAwait(false);
                        var plaintext = ProtectedData.Unprotect(encrypted.ToArray(), entropy, DataProtectionScope.CurrentUser);
                        cached = JsonSerializer.Deserialize<PublishingKey>(plaintext);
                    }
                    catch (Exception exception) when (exception is CryptographicException || exception is JsonException)
                    {
                        throw new InvalidOperationException("Shared publishing-key initialization failed or was interrupted; not retrying the exchange.");
                    }

                    ValidatePublishingKey(cached, "The shared publishing key is invalid or expired; not repeating the exchange.");

                    return cached;
                }

                cache.WriteByte(0);
                cache.Flush(flushToDisk: true);
                var key = await AcquireAsync(configuration).ConfigureAwait(false);
                var protectedKey = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(key), entropy, DataProtectionScope.CurrentUser);
                cache.Position = 0;
                await cache.WriteAsync(protectedKey).ConfigureAwait(false);
                cache.SetLength(cache.Position);
                cache.Flush(flushToDisk: true);
                return key;
            }
        }

        internal async Task<PublishingKey> AcquireAsync(
            (Uri GalleryUri, Guid Audience, Guid ManagedIdentityClientId, string PolicyUsername) configuration,
            CancellationToken cancellationToken = default)
        {
            AccessToken token;
            try
            {
                var credential = _createCredential(configuration.ManagedIdentityClientId.ToString());
                token = await credential.GetTokenAsync(
                    new TokenRequestContext(new[] { configuration.Audience.ToString() }),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception)
            {
                throw new InvalidOperationException("Cannot acquire an Entra token using the functional-test managed identity. Details omitted.");
            }

            if (string.IsNullOrWhiteSpace(token.Token) || token.ExpiresOn <= _utcNow())
            {
                throw new InvalidOperationException("Managed identity returned an empty or expired access token.");
            }

            using var client = _createHttpClient();
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(configuration.GalleryUri, "api/v2/token"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
            request.Headers.UserAgent.ParseAdd("NuGet-Gallery-FunctionalTests-CloudTest/1.0");
            request.Content = new StringContent(JsonSerializer.Serialize(new
            {
                username = configuration.PolicyUsername,
                tokenType = "ApiKey"
            }), Encoding.UTF8, "application/json");

            string content;
            try
            {
                using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    throw new InvalidOperationException(
                        $"Gallery token exchange failed (HTTP {(int)response.StatusCode}); not retrying. Check the environment policy and possible token replay.");
                }

                content = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
                throw new InvalidOperationException("Gallery token exchange failed; not retrying an ambiguous request. Details omitted.");
            }
            catch (OperationCanceledException)
            {
                throw new InvalidOperationException("Gallery token exchange timed out or was canceled; not retrying an ambiguous request.");
            }

            PublishingKey result;
            try
            {
                result = JsonSerializer.Deserialize<PublishingKey>(content);
            }
            catch (JsonException)
            {
                throw new InvalidOperationException("Gallery returned invalid JSON; response omitted.");
            }

            ValidatePublishingKey(result,
                "Gallery returned an invalid token exchange response. Expected tokenType 'ApiKey' and a non-empty apiKey.",
                "Gallery returned a publishing key with a missing or expired timestamp.");

            return result;
        }

        internal static (Uri GalleryUri, Guid Audience, Guid ManagedIdentityClientId, string PolicyUsername) ValidateConfiguration(
            TrustedPublishingSettings settings,
            TrustedPublishingSettings.PublishingIdentitySettings identity,
            string galleryBaseUrl)
        {
            if (settings == null) { throw new ArgumentNullException(nameof(settings)); }
            if (identity == null) { throw new ArgumentNullException(nameof(identity)); }

            if (!new[] { "Dev", "Int", "Prod" }.Contains(settings.Environment, StringComparer.OrdinalIgnoreCase) ||
                !Guid.TryParse(settings.Audience, out var audience) || audience == Guid.Empty ||
                settings.AllowedGalleryHosts == null || settings.AllowedGalleryHosts.Length == 0 ||
                settings.AllowedGalleryHosts.Any(host => Uri.CheckHostName(host) != UriHostNameType.Dns))
            {
                throw new InvalidOperationException("Functional trusted publishing requires a Dev, Int, or Prod environment, a non-empty Gallery audience GUID, and approved Gallery hosts.");
            }

            if (!Guid.TryParse(identity.ManagedIdentityClientId, out var clientId) || clientId == Guid.Empty ||
                string.IsNullOrWhiteSpace(identity.PolicyUsername))
            {
                throw new InvalidOperationException("Functional trusted publishing requires a non-empty managed identity client ID and policy username.");
            }

            if (!Uri.TryCreate(galleryBaseUrl, UriKind.Absolute, out var galleryUri) ||
                galleryUri.Scheme != Uri.UriSchemeHttps || !galleryUri.IsDefaultPort ||
                !string.IsNullOrEmpty(galleryUri.UserInfo) || !string.IsNullOrEmpty(galleryUri.Query) ||
                !string.IsNullOrEmpty(galleryUri.Fragment) || galleryUri.AbsolutePath != "/" ||
                !settings.AllowedGalleryHosts.Contains(galleryUri.Host, StringComparer.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Functional trusted publishing requires an approved HTTPS Gallery root URL.");
            }

            return (galleryUri, audience, clientId, identity.PolicyUsername);
        }

        private void ValidatePublishingKey(PublishingKey key, string invalidKeyMessage, string invalidExpiryMessage = null)
        {
            if (key == null || key.TokenType != "ApiKey" || string.IsNullOrWhiteSpace(key.ApiKey))
            {
                throw new InvalidOperationException(invalidKeyMessage);
            }

            if (!key.Expires.HasValue || key.Expires.Value <= _utcNow())
            {
                throw new InvalidOperationException(invalidExpiryMessage ?? invalidKeyMessage);
            }
        }

        private static TokenCredential CreateCredential(string clientId)
        {
            var options = new TokenCredentialOptions();
            options.Retry.MaxRetries = 2;
            options.Retry.NetworkTimeout = TimeSpan.FromSeconds(20);
            options.Diagnostics.IsLoggingContentEnabled = false;
            return new ManagedIdentityCredential(clientId, options);
        }

        private static HttpClient CreateHttpClient()
        {
            return new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromSeconds(20)
            };
        }

        internal sealed class PublishingKey
        {
            [JsonPropertyName("tokenType")]
            public string TokenType { get; set; }

            [JsonPropertyName("apiKey")]
            public string ApiKey { get; set; }

            [JsonPropertyName("expires")]
            public DateTimeOffset? Expires { get; set; }
        }
    }
}